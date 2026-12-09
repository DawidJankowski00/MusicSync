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

/// <summary>Ustawienia odpowiadania na wyszukiwanie w sieci (sekcja <c>Server:Discovery</c>).</summary>
public sealed class DiscoveryOptions
{
    public const string SectionName = "Server:Discovery";

    /// <summary>Gdy <c>false</c>, serwer w ogóle nie otwiera gniazda UDP.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Port UDP nasłuchu; <c>0</c> oznacza losowy wolny port (używane w testach).</summary>
    public int Port { get; set; } = ServerPaths.DefaultDiscoveryPort;

    /// <summary>Najwyżej tyle odpowiedzi na sekundę; reszta zapytań jest ignorowana (ochrona przed zalewem).</summary>
    public int MaxRepliesPerSecond { get; set; } = 10;
}

/// <summary>
/// Odpowiada telefonowi w sieci lokalnej na zapytanie <c>MUSICSYNC-DISCOVER</c> (UDP): nazwą PC, portem HTTP
/// i wersją serwera, unicastem do nadawcy. Nie wymaga klucza API, ale też niczego sekretnego nie ujawnia.
/// Obce, puste i zbyt duże pakiety są ignorowane bez odpowiedzi. Błąd gniazda (np. zajęty port) jest tylko
/// logowany — serwer HTTP działa dalej bez wyszukiwania w sieci.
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

    /// <summary>Kończy się portem UDP, gdy gniazdo nasłuchuje, albo <c>0</c>, gdy nasłuch nie ruszył (wyłączony lub błąd).</summary>
    public Task<int> Listening => _listening.Task;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Odpowiadanie na wyszukiwanie w sieci (UDP) jest wyłączone.");
            _listening.TrySetResult(0);
            return;
        }

        UdpClient socket;
        try
        {
            // Wyłączność portu: bez tego Windows pozwala drugiemu procesowi dołączyć do tego samego portu UDP.
            socket = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = true };
            socket.Client.Bind(new IPEndPoint(IPAddress.Any, _options.Port));
            DisableConnectionResetErrors(socket);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentOutOfRangeException)
        {
            _logger.LogWarning(ex, "Nie można otworzyć portu UDP {Port} — telefon nie znajdzie serwera automatycznie.", _options.Port);
            _listening.TrySetResult(0);
            return;
        }

        using (socket)
        {
            var port = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
            _logger.LogInformation("Serwer odpowiada na wyszukiwanie w sieci na UDP {Port}.", port);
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
                    // Np. ICMP „port unreachable” po odpowiedzi do telefonu, który już zamknął gniazdo.
                    _logger.LogDebug(ex, "Błąd odbioru UDP — pomijam.");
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
            _logger.LogDebug(ex, "Nie udało się wysłać odpowiedzi do {Remote}.", received.RemoteEndPoint);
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

        // SIO_UDP_CONNRESET: bez tego Windows przerywa ReceiveAsync po każdym ICMP „port unreachable”.
        const int sioUdpConnReset = -1744830452;
        try
        {
            socket.Client.IOControl(sioUdpConnReset, [0, 0, 0, 0], null);
        }
        catch (SocketException)
        {
            // Nieobsługiwane — pętla odbioru i tak ignoruje takie błędy.
        }
    }
}

public static class DiscoveryServiceCollectionExtensions
{
    /// <summary>Rejestruje <see cref="DiscoveryResponder"/> z opcjami z <c>Server:Discovery</c>.</summary>
    public static IServiceCollection AddDiscoveryResponder(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Opcje z końcowej konfiguracji (po appsettings.Local.json i ustawieniach dodanych przez host testów),
        // a nie z builder.Configuration w chwili rejestracji.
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

    /// <summary>Port HTTP, na którym serwer faktycznie nasłuchuje; w razie braku — z konfiguracji.</summary>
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
