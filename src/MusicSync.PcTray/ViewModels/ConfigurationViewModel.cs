using System.Globalization;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Services;
using MusicSync.PcTray.Hosting;

namespace MusicSync.PcTray.ViewModels;

/// <summary>Źródło bieżącego stanu hosta serwera (oddzielone od UI na potrzeby testów).</summary>
public interface IServerHostStatusSource
{
    ServerHostStatus Status { get; }

    event Action<ServerHostStatus>? StatusChanged;
}

/// <summary>Adapter przekazujący stan z <see cref="ServerHostController"/> do modelu widoku okna konfiguracji.</summary>
public sealed class ServerHostControllerStatusSource : IServerHostStatusSource
{
    private readonly ServerHostController _controller;

    public ServerHostControllerStatusSource(ServerHostController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
    }

    public ServerHostStatus Status => _controller.Status;

    public event Action<ServerHostStatus>? StatusChanged
    {
        add => _controller.StatusChanged += value;
        remove => _controller.StatusChanged -= value;
    }
}

/// <summary>Wynik kliknięcia „Zapisz”.</summary>
public sealed record ConfigurationSaveResult(bool Saved, bool NeedsServerRestart, string? ErrorMessage = null);

/// <summary>
/// Cała logika okna „MusicSync — konfiguracja” bez zależności od WinForms:
/// wczytywanie i walidacja ustawień, generowanie grupowanego klucza, odkrywanie adresów IPv4,
/// odczyt stanu silników oraz zlecenie aktualizacji narzędzi.
/// </summary>
public sealed class ConfigurationViewModel : IDisposable
{
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(1500);

    private readonly ServerSettingsStore _settingsStore;
    private readonly AutostartManager _autostartManager;
    private readonly IServerHostStatusSource _hostStatus;
    private readonly INetworkInterfaceProvider _networkInterfaces;
    private readonly IServerDiagnosticsClient _diagnosticsClient;
    private readonly Func<string> _keyGenerator;
    private readonly string? _localOverrideFilePath;
    private readonly TimeSpan _toolUpdatePollInterval;

    private string _apiKey = string.Empty;
    private string _portText = ServerPaths.DefaultPort.ToString(CultureInfo.InvariantCulture);
    private bool _autostartEnabled;
    private bool _discoveryEnabled = true;
    private int _originalDiscoveryPort = ServerPaths.DefaultDiscoveryPort;
    private ServerHostStatus _currentHostStatus = ServerHostStatus.Stopped;
    private bool _disposed;

    public ConfigurationViewModel(
        ServerSettingsStore settingsStore,
        AutostartManager autostartManager,
        IServerHostStatusSource hostStatus,
        INetworkInterfaceProvider networkInterfaces,
        IServerDiagnosticsClient diagnosticsClient,
        Func<string>? keyGenerator = null,
        string? localOverrideFilePath = null,
        TimeSpan? toolUpdatePollInterval = null)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _autostartManager = autostartManager ?? throw new ArgumentNullException(nameof(autostartManager));
        _hostStatus = hostStatus ?? throw new ArgumentNullException(nameof(hostStatus));
        _networkInterfaces = networkInterfaces ?? throw new ArgumentNullException(nameof(networkInterfaces));
        _diagnosticsClient = diagnosticsClient ?? throw new ArgumentNullException(nameof(diagnosticsClient));
        _keyGenerator = keyGenerator ?? GroupedApiKey.Generate;
        _localOverrideFilePath = localOverrideFilePath;
        _toolUpdatePollInterval = toolUpdatePollInterval ?? DefaultPollInterval;

        _hostStatus.StatusChanged += OnHostStatusChanged;
    }

    public event Action? StateChanged;

    public string ApiKey
    {
        get => _apiKey;
        set
        {
            if (string.Equals(_apiKey, value, StringComparison.Ordinal))
            {
                return;
            }

            _apiKey = value ?? string.Empty;
            Validate();
            NotifyChanged();
        }
    }

    /// <summary>Klucz zapisany aktualnie w pliku ustawień (używany m.in. do żądań aktualizacji narzędzi).</summary>
    public string SavedApiKey { get; private set; } = string.Empty;

    public string PortText
    {
        get => _portText;
        set
        {
            if (string.Equals(_portText, value, StringComparison.Ordinal))
            {
                return;
            }

            _portText = value ?? string.Empty;
            Validate();
            RefreshAddressesCore();
            NotifyChanged();
        }
    }

    public bool AutostartEnabled
    {
        get => _autostartEnabled;
        set
        {
            if (_autostartEnabled == value)
            {
                return;
            }

            _autostartEnabled = value;
            NotifyChanged();
        }
    }

    public bool DiscoveryEnabled
    {
        get => _discoveryEnabled;
        set
        {
            if (_discoveryEnabled == value)
            {
                return;
            }

            _discoveryEnabled = value;
            NotifyChanged();
        }
    }

    public IReadOnlyList<ServerAddressOption> Addresses { get; private set; } = [];

    public ServerHostState ServerState => _currentHostStatus.State;

    public string ServerStatusText { get; private set; } = "Serwer jest zatrzymany.";

    public string SpotDlStatusText { get; private set; } = "Sprawdzanie…";

    public string SpotifyDirectStatusText { get; private set; } = "Sprawdzanie…";

    public string ToolUpdateStatusText { get; private set; } = string.Empty;

    public bool IsUpdatingTools { get; private set; }

    public bool CanUpdateTools => !IsUpdatingTools
        && ServerState == ServerHostState.Running
        && !string.IsNullOrWhiteSpace(SavedApiKey)
        && LocalServerDiagnosticsClient.TryBuildLoopbackBaseUri(_currentHostStatus.Addresses) is not null;

    public string? ApiKeyError { get; private set; }

    public string? PortError { get; private set; }

    public bool HasValidationErrors => ApiKeyError is not null || PortError is not null;

    public bool CanSave => !HasValidationErrors;

    public bool ShowKeyChangedWarning =>
        !string.IsNullOrWhiteSpace(SavedApiKey)
        && !string.IsNullOrWhiteSpace(ApiKey)
        && !string.Equals(ApiKey.Trim(), SavedApiKey, StringComparison.Ordinal);

    public string KeyWarningText => ShowKeyChangedWarning
        ? "Uwaga: po zmianie klucza musisz wpisać go ponownie w aplikacji na telefonie."
        : string.Empty;

    public string? LocalOverrideWarning { get; private set; }

    public string? LoadWarning { get; private set; }

    public string? SaveError { get; private set; }

    public void Load()
    {
        LoadWarning = null;
        SaveError = null;

        ServerSettings settings;
        try
        {
            settings = _settingsStore.Load();
        }
        catch (InvalidDataException)
        {
            settings = new ServerSettings();
            LoadWarning = "Istniejący plik konfiguracji był uszkodzony. Po kliknięciu „Zapisz” zostanie nadpisany nowymi ustawieniami.";
        }

        SavedApiKey = settings.ApiKey;
        _originalDiscoveryPort = settings.Discovery.Port;
        _portText = settings.Port.ToString(CultureInfo.InvariantCulture);
        _discoveryEnabled = settings.Discovery.Enabled;
        _autostartEnabled = SafeIsAutostartEnabled();

        // Gdy klucza jeszcze nie ma, od razu proponujemy nowy (zapis następuje dopiero po kliknięciu „Zapisz”).
        _apiKey = string.IsNullOrWhiteSpace(settings.ApiKey)
            ? _keyGenerator()
            : settings.ApiKey;

        LocalOverrideWarning = string.IsNullOrWhiteSpace(_localOverrideFilePath)
            ? null
            : $"Uwaga: plik „{_localOverrideFilePath}” obok programu nadpisuje ustawienia użytkownika.";

        Validate();
        RefreshAddressesCore();
        ApplyHostStatus(_hostStatus.Status);
        NotifyChanged();
    }

    public bool Validate()
    {
        ApiKeyError = GroupedApiKey.Validate(_apiKey);
        PortError = TryParsePort(_portText, out _)
            ? null
            : "Port musi być liczbą całkowitą z zakresu od 1 do 65535.";
        return !HasValidationErrors;
    }

    public void GenerateNewKey()
    {
        _apiKey = _keyGenerator();
        SaveError = null;
        Validate();
        NotifyChanged();
    }

    public void RefreshAddresses()
    {
        RefreshAddressesCore();
        NotifyChanged();
    }

    public async Task RefreshDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        var baseUri = LocalServerDiagnosticsClient.TryBuildLoopbackBaseUri(_currentHostStatus.Addresses);
        if (_currentHostStatus.State != ServerHostState.Running || baseUri is null)
        {
            SpotDlStatusText = "niedostępny (serwer nie działa)";
            SpotifyDirectStatusText = "niedostępny (serwer nie działa)";
            NotifyChanged();
            return;
        }

        SpotDlStatusText = "Sprawdzanie…";
        SpotifyDirectStatusText = "Sprawdzanie…";
        NotifyChanged();

        try
        {
            var health = await _diagnosticsClient.GetHealthAsync(baseUri, cancellationToken).ConfigureAwait(false);
            SpotDlStatusText = health.SpotDlAvailable
                ? "gotowy"
                : "niedostępny (pobieranie w tle lub brak w PATH)";
            SpotifyDirectStatusText = health.SpotifyDirectAvailable
                ? "gotowy"
                : "nieskonfigurowany (opcjonalny)";
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            SpotDlStatusText = $"nie udało się sprawdzić ({ex.Message})";
            SpotifyDirectStatusText = "nieznany";
        }

        NotifyChanged();
    }

    public async Task UpdateToolsAsync(CancellationToken cancellationToken = default)
    {
        var baseUri = LocalServerDiagnosticsClient.TryBuildLoopbackBaseUri(_currentHostStatus.Addresses);
        if (!CanUpdateTools || baseUri is null)
        {
            return;
        }

        IsUpdatingTools = true;
        ToolUpdateStatusText = "Trwa aktualizacja yt-dlp i spotDL w tle…";
        NotifyChanged();

        try
        {
            var status = await _diagnosticsClient.StartToolUpdateAsync(baseUri, SavedApiKey, cancellationToken).ConfigureAwait(false);
            while (status.State != ToolUpdateState.Completed)
            {
                if (_toolUpdatePollInterval > TimeSpan.Zero)
                {
                    await Task.Delay(_toolUpdatePollInterval, cancellationToken).ConfigureAwait(false);
                }

                status = await _diagnosticsClient.GetToolUpdateStatusAsync(baseUri, SavedApiKey, cancellationToken).ConfigureAwait(false);
            }

            if (status.Succeeded == true)
            {
                ToolUpdateStatusText = "Narzędzia zostały zaktualizowane.";
                await RefreshDiagnosticsAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                ToolUpdateStatusText = "Aktualizacja nie powiodła się: " + (status.ErrorMessage ?? "nieznany błąd.");
            }
        }
        catch (OperationCanceledException)
        {
            ToolUpdateStatusText = "Przerwano podgląd aktualizacji.";
            throw;
        }
        catch (Exception ex)
        {
            ToolUpdateStatusText = "Nie udało się zaktualizować narzędzi: " + ex.Message;
        }
        finally
        {
            IsUpdatingTools = false;
            NotifyChanged();
        }
    }

    public ConfigurationSaveResult Save()
    {
        SaveError = null;
        if (!Validate() || !TryParsePort(_portText, out var parsedPort))
        {
            SaveError = ApiKeyError ?? PortError;
            NotifyChanged();
            return new ConfigurationSaveResult(false, NeedsServerRestart: false, SaveError);
        }

        var updated = new ServerSettings(
            _apiKey.Trim(),
            parsedPort,
            new ServerDiscoverySettings(_discoveryEnabled, _originalDiscoveryPort));

        try
        {
            _settingsStore.Save(updated);
            _autostartManager.Set(_autostartEnabled);
            SavedApiKey = updated.ApiKey;
            SaveError = null;
            NotifyChanged();
            return new ConfigurationSaveResult(true, NeedsServerRestart: true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            SaveError = "Nie udało się zapisać ustawień: " + ex.Message;
            NotifyChanged();
            return new ConfigurationSaveResult(false, NeedsServerRestart: false, SaveError);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _hostStatus.StatusChanged -= OnHostStatusChanged;
    }

    private void OnHostStatusChanged(ServerHostStatus status)
    {
        ApplyHostStatus(status);
        NotifyChanged();
    }

    private void ApplyHostStatus(ServerHostStatus status)
    {
        _currentHostStatus = status;
        ServerStatusText = status.State switch
        {
            ServerHostState.Running => "Serwer działa" + FormatPortSuffix(status.Addresses),
            ServerHostState.Starting => "Uruchamianie serwera…",
            ServerHostState.MissingApiKey => status.Message ?? "Brak klucza dostępu.",
            ServerHostState.Failed => status.Message ?? "Serwer nie działa.",
            _ => "Serwer jest zatrzymany."
        };

        if (status.State != ServerHostState.Running)
        {
            SpotDlStatusText = "niedostępny (serwer nie działa)";
            SpotifyDirectStatusText = "niedostępny (serwer nie działa)";
        }
    }

    private void RefreshAddressesCore()
    {
        var port = TryParsePort(_portText, out var parsed) ? parsed : ServerPaths.DefaultPort;
        Addresses = NetworkAddressDiscovery.Discover(_networkInterfaces, port);
    }

    private bool SafeIsAutostartEnabled()
    {
        try
        {
            return _autostartManager.IsEnabled;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TryParsePort(string? text, out int port) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out port)
        && port is >= 1 and <= 65535;

    private static string FormatPortSuffix(IReadOnlyList<string>? addresses)
    {
        var uri = LocalServerDiagnosticsClient.TryBuildLoopbackBaseUri(addresses);
        return uri is not null ? $" (port {uri.Port})" : string.Empty;
    }

    private void NotifyChanged() => StateChanged?.Invoke();
}
