using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Endpoints.Health;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>Settings for answering network discovery (section <c>Server:Discovery</c>).</summary>
public sealed class DiscoveryOptions
{
    public const string SectionName = "Server:Discovery";

    /// <summary>When <c>false</c>, the server does not open the UDP socket at all.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>UDP port to listen on; <c>0</c> means a random free port (used in tests).</summary>
    public int Port { get; set; } = ServerPaths.DefaultDiscoveryPort;

    /// <summary>At most this many answers per second; other queries are ignored (flood protection).</summary>
    public int MaxRepliesPerSecond { get; set; } = 10;
}

/// <summary>
/// Answers the phone's <c>MUSICSYNC-DISCOVER</c> query (UDP) on the local network with the PC name, the HTTP port
/// and the server version, by unicast to the sender. It needs no API key, but it reveals nothing secret either.
/// Foreign, empty and too large packets are ignored without an answer. A socket error (e.g. a port in use) is only
/// logged — the HTTP server keeps working without network discovery.
/// </summary>
public sealed class DiscoveryResponder : BackgroundService
{
    private readonly DiscoveryOptions _options;
    private readonly Func<int> _httpPort;
    private readonly string _machineName;
    private readonly string _serverVersion;
    private readonly TimeProvider _time;
    private readonly ILogger<DiscoveryResponder> _logger;
    private readonly TaskCompletionSource<int> _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private DateTimeOffset _windowStart = DateTimeOffset.MinValue;
    private int _repliesInWindow;

    public DiscoveryResponder(
        DiscoveryOptions options,
        Func<int> httpPort,
        string machineName,
        string serverVersion,
        TimeProvider time,
        ILogger<DiscoveryResponder> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _httpPort = httpPort ?? throw new ArgumentNullException(nameof(httpPort));
        _machineName = machineName ?? throw new ArgumentNullException(nameof(machineName));
        _serverVersion = serverVersion ?? throw new ArgumentNullException(nameof(serverVersion));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Completes with the UDP port when the socket listens, or <c>0</c> when listening did not start (disabled or failed).</summary>
    public Task<int> Listening => _listening.Task;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Answering network discovery (UDP) is turned off.");
            _listening.TrySetResult(0);
            return;
        }

        UdpClient socket;
        try
        {
            // Exclusive port use: without it Windows lets another process join the same UDP port.
            socket = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = true };
            socket.Client.Bind(new IPEndPoint(IPAddress.Any, _options.Port));
            DisableConnectionResetErrors(socket);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentOutOfRangeException)
        {
            _logger.LogWarning(ex, "Cannot open UDP port {Port} — the phone will not find the server automatically.", _options.Port);
            _listening.TrySetResult(0);
            return;
        }

        using (socket)
        {
            var port = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
            _logger.LogInformation("The server answers network discovery on UDP {Port}.", port);
            _listening.TrySetResult(port);

            while (!stoppingToken.IsCancellationRequested)
            {
                UdpReceiveResult received;
                try
                {
                    received = await socket.ReceiveAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException ex)
                {
                    // E.g. ICMP "port unreachable" after an answer to a phone that has already closed its socket.
                    _logger.LogDebug(ex, "UDP receive error — skipped.");
                    continue;
                }

                await HandleAsync(socket, received, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleAsync(UdpClient socket, UdpReceiveResult received, CancellationToken cancellationToken)
    {
        if (!DiscoveryProtocol.IsValidQuery(received.Buffer) || !TryAcquireReply())
        {
            return;
        }

        var response = new DiscoveryResponse(_machineName, _httpPort(), _serverVersion);
        var payload = DiscoveryProtocol.SerializeResponse(response);
        try
        {
            await socket.SendAsync(payload, received.RemoteEndPoint, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            _logger.LogDebug(ex, "Could not send the answer to {Remote}.", received.RemoteEndPoint);
        }
    }

    private bool TryAcquireReply()
    {
        var limit = Math.Max(1, _options.MaxRepliesPerSecond);
        var now = _time.GetUtcNow();
        if (now - _windowStart >= TimeSpan.FromSeconds(1) || now < _windowStart)
        {
            _windowStart = now;
            _repliesInWindow = 0;
        }

        if (_repliesInWindow >= limit)
        {
            return false;
        }

        _repliesInWindow++;
        return true;
    }

    private static void DisableConnectionResetErrors(UdpClient socket)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // SIO_UDP_CONNRESET: without it Windows breaks ReceiveAsync after every ICMP "port unreachable".
        const int sioUdpConnReset = -1744830452;
        try
        {
            socket.Client.IOControl(sioUdpConnReset, [0, 0, 0, 0], null);
        }
        catch (SocketException)
        {
            // Not supported — the receive loop ignores such errors anyway.
        }
    }
}

public static class DiscoveryServiceCollectionExtensions
{
    /// <summary>Rejestruje <see cref="DiscoveryResponder"/> z opcjami z <c>Server:Discovery</c>.</summary>
    public static IServiceCollection AddDiscoveryResponder(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Options from the final configuration (after appsettings.Local.json and settings added by a test host),
        // not from builder.Configuration at registration time.
        services.AddSingleton(sp =>
            sp.GetRequiredService<IConfiguration>().GetSection(DiscoveryOptions.SectionName).Get<DiscoveryOptions>()
            ?? new DiscoveryOptions());
        services.AddHostedService(sp => new DiscoveryResponder(
            sp.GetRequiredService<DiscoveryOptions>(),
            () => ResolveHttpPort(sp),
            Environment.MachineName,
            ServerVersionInfo.Current,
            TimeProvider.System,
            sp.GetRequiredService<ILogger<DiscoveryResponder>>()));
        return services;
    }

    /// <summary>The HTTP port the server really listens on; when unknown, the one from the configuration.</summary>
    private static int ResolveHttpPort(IServiceProvider services)
    {
        var addresses = services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses;
        if (addresses is not null)
        {
            foreach (var address in addresses)
            {
                if (Uri.TryCreate(address.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost").Replace("+", "localhost").Replace("*", "localhost"), UriKind.Absolute, out var uri)
                    && uri.Port > 0)
                {
                    return uri.Port;
                }
            }
        }

        var configured = services.GetService<Microsoft.Extensions.Options.IOptions<ServerOptions>>()?.Value.Port;
        return configured is > 0 ? configured.Value : ServerPaths.DefaultPort;
    }
}
