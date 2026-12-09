using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;

namespace MusicSync.PcTray.Hosting;

/// <summary>Stan serwera widoczny w ikonie w zasobniku.</summary>
public enum ServerHostState
{
    Stopped,
    Starting,
    Running,
    MissingApiKey,
    Failed
}

/// <summary>Bieżący stan serwera: komunikat dla użytkownika i adresy, na których słucha.</summary>
public sealed record ServerHostStatus(ServerHostState State, string? Message = null, IReadOnlyList<string>? Addresses = null)
{
    public static ServerHostStatus Stopped { get; } = new(ServerHostState.Stopped);
}

/// <summary>Jedna uruchomiona kopia serwera (prawdziwy host ASP.NET Core albo atrapa w testach).</summary>
public interface IServerInstance : IAsyncDisposable
{
    IReadOnlyList<string> Addresses { get; }

    Task StartAsync(CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken);
}

/// <summary>Tworzy nową kopię serwera; konfiguracja jest czytana od nowa przy każdym tworzeniu.</summary>
public interface IServerInstanceFactory
{
    IServerInstance Create();
}

/// <summary>
/// Uruchamia, zatrzymuje i restartuje serwer PC w tym samym procesie co ikona w zasobniku.
/// Operacje są wykonywane jedna po drugiej; każda zmiana stanu trafia do <see cref="StatusChanged"/>.
/// Błąd startu (brak klucza, zajęty port, uszkodzony plik konfiguracji) nie kończy programu —
/// staje się stanem z komunikatem dla użytkownika.
/// </summary>
public sealed class ServerHostController : IAsyncDisposable
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

    private readonly IServerInstanceFactory _factory;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IServerInstance? _current;
    private ServerHostStatus _status = ServerHostStatus.Stopped;

    public ServerHostController(IServerInstanceFactory factory, ILogger? logger = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _logger = logger ?? NullLogger.Instance;
    }

    public event Action<ServerHostStatus>? StatusChanged;

    public ServerHostStatus Status => Volatile.Read(ref _status);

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

    /// <summary>Zatrzymuje działający serwer i uruchamia nowy z aktualną konfiguracją (np. po zmianie klucza).</summary>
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
        SetStatus(new ServerHostStatus(ServerHostState.Starting, "Uruchamianie serwera…"));

        IServerInstance? instance = null;
        try
        {
            instance = _factory.Create();
            await instance.StartAsync(cancellationToken).ConfigureAwait(false);
            _current = instance;
            _logger.LogInformation("Serwer MusicSync działa: {Addresses}.", string.Join(", ", instance.Addresses));
            SetStatus(new ServerHostStatus(ServerHostState.Running, "Serwer działa.", instance.Addresses));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (instance is not null)
            {
                await SafeDisposeAsync(instance).ConfigureAwait(false);
            }

            var status = DescribeStartFailure(ex);
            _logger.LogWarning(ex, "Serwer MusicSync nie wystartował: {Message}", status.Message);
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
            _logger.LogWarning(ex, "Zatrzymanie serwera nie zakończyło się czysto.");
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
            _logger.LogDebug(ex, "Zwolnienie hosta serwera zgłosiło błąd.");
        }
    }

    private void SetStatus(ServerHostStatus status)
    {
        Volatile.Write(ref _status, status);
        StatusChanged?.Invoke(status);
    }

    /// <summary>Zamienia wyjątek startu na stan z komunikatem zrozumiałym bez wiedzy technicznej.</summary>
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
                        "Brak klucza dostępu. Otwórz Konfigurację, wygeneruj klucz i wpisz go w telefonie.");
                case AddressInUseException:
                    return new ServerHostStatus(
                        ServerHostState.Failed,
                        "Port serwera jest zajęty przez inny program (albo serwer już działa w innym oknie). " +
                        "Zmień port w Konfiguracji albo zamknij drugi serwer.");
                case InvalidDataException data when data.Message.Contains("configuration", StringComparison.OrdinalIgnoreCase):
                    return new ServerHostStatus(
                        ServerHostState.Failed,
                        "Plik konfiguracji jest uszkodzony. Otwórz Konfigurację i zapisz ustawienia ponownie. (" + data.Message + ")");
            }
        }

        return new ServerHostStatus(ServerHostState.Failed, "Serwer nie wystartował: " + ex.Message);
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
