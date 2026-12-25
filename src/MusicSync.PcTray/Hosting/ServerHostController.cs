using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray.Hosting;

/// <summary>Server state reflected by the tray icon.</summary>
public enum ServerHostState
{
    Stopped,
    Starting,
    Running,
    MissingApiKey,
    Failed
}

/// <summary>Current server state: user message and bound listening addresses.</summary>
public sealed record ServerHostStatus(ServerHostState State, string? Message = null, IReadOnlyList<string>? Addresses = null)
{
    public static ServerHostStatus Stopped { get; } = new(ServerHostState.Stopped);
}

/// <summary>Single running server instance (real ASP.NET Core host or test fake).</summary>
public interface IServerInstance : IAsyncDisposable
{
    IReadOnlyList<string> Addresses { get; }

    /// <summary>Download jobs that are running or waiting; stopping the server loses them.</summary>
    int ActiveJobCount => 0;

    Task StartAsync(CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken);
}

/// <summary>Creates a new server instance; configuration is reloaded on every creation.</summary>
public interface IServerInstanceFactory
{
    IServerInstance Create();
}

/// <summary>
/// Starts, stops, and restarts the PC server in the same process as the tray icon.
/// Operations are serialized; every state change raises <see cref="StatusChanged"/>.
/// Startup errors (missing key, port in use, corrupted config) do not terminate the app —
/// they transition to a status with a user-friendly message.
/// </summary>
public sealed class ServerHostController : IAsyncDisposable
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

    private readonly IServerInstanceFactory _factory;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile IServerInstance? _current;
    private ServerHostStatus _status = ServerHostStatus.Stopped;

    public ServerHostController(IServerInstanceFactory factory, ILogger? logger = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _logger = logger ?? NullLogger.Instance;
    }

    public event Action<ServerHostStatus>? StatusChanged;

    public ServerHostStatus Status => Volatile.Read(ref _status);

    /// <summary>Download jobs of the running server that are running or waiting.</summary>
    public int ActiveJobCount
    {
        get
        {
            try
            {
                return _current?.ActiveJobCount ?? 0;
            }
            catch (ObjectDisposedException)
            {
                // The server is just being stopped.
                return 0;
            }
        }
    }

    /// <summary>Saved settings are not in use yet, because the user put the restart off.</summary>
    public bool RestartPending { get; private set; }

    public void PostponeRestart() => RestartPending = true;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_current is not null)
            {
                return;
            }

            await StartCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stops the running server and starts a new instance with updated configuration (e.g. after key change).</summary>
    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
            await StartCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
            SetStatus(ServerHostStatus.Stopped);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        RestartPending = false;
        SetStatus(new ServerHostStatus(ServerHostState.Starting, TrayStrings.Get("Host_Starting")));

        IServerInstance? instance = null;
        try
        {
            instance = _factory.Create();
            await instance.StartAsync(cancellationToken).ConfigureAwait(false);
            _current = instance;
            _logger.LogInformation("MusicSync server running on: {Addresses}.", string.Join(", ", instance.Addresses));
            SetStatus(new ServerHostStatus(ServerHostState.Running, TrayStrings.Get("Host_Running"), instance.Addresses));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (instance is not null)
            {
                await SafeDisposeAsync(instance).ConfigureAwait(false);
            }

            var status = DescribeStartFailure(ex);
            _logger.LogWarning(ex, "MusicSync server failed to start: {Message}", status.Message);
            SetStatus(status);
        }
    }

    private async Task StopCoreAsync()
    {
        var instance = _current;
        _current = null;
        if (instance is null)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(StopTimeout);
            await instance.StopAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Server did not stop cleanly.");
        }
        finally
        {
            await SafeDisposeAsync(instance).ConfigureAwait(false);
        }
    }

    private async Task SafeDisposeAsync(IServerInstance instance)
    {
        try
        {
            await instance.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Disposing server host reported an error.");
        }
    }

    private void SetStatus(ServerHostStatus status)
    {
        Volatile.Write(ref _status, status);
        StatusChanged?.Invoke(status);
    }

    /// <summary>Maps a startup exception into a non-technical user-facing state message.</summary>
    internal static ServerHostStatus DescribeStartFailure(Exception ex)
    {
        foreach (var inner in Unwrap(ex))
        {
            switch (inner)
            {
                case OptionsValidationException validation
                    when validation.Failures.Any(f => f.Contains(ServerOptions.MissingApiKeyMessage, StringComparison.Ordinal)):
                    return new ServerHostStatus(
                        ServerHostState.MissingApiKey,
                        TrayStrings.Get("Host_MissingApiKey"));
                case AddressInUseException:
                    return new ServerHostStatus(
                        ServerHostState.Failed,
                        TrayStrings.Get("Host_PortInUse"));
                case InvalidDataException data when data.Message.Contains("configuration", StringComparison.OrdinalIgnoreCase):
                    return new ServerHostStatus(
                        ServerHostState.Failed,
                        TrayStrings.Format("Host_BrokenConfig", data.Message));
            }
        }

        return new ServerHostStatus(ServerHostState.Failed, TrayStrings.Format("Host_FailedGeneric", ex.Message));
    }

    private static IEnumerable<Exception> Unwrap(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            yield return current;
            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions.SelectMany(Unwrap))
                {
                    yield return inner;
                }
            }
        }
    }
}
