using System.Globalization;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Services;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray.ViewModels;

/// <summary>Source of current server host state (separated from UI for unit testing).</summary>
public interface IServerHostStatusSource
{
    ServerHostStatus Status { get; }

    /// <summary>The running server does not use the saved settings yet.</summary>
    bool RestartPending => false;

    event Action<ServerHostStatus>? StatusChanged;
}

/// <summary>Adapter forwarding <see cref="ServerHostController"/> state to the configuration view model.</summary>
public sealed class ServerHostControllerStatusSource : IServerHostStatusSource
{
    private readonly ServerHostController _controller;

    public ServerHostControllerStatusSource(ServerHostController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
    }

    public ServerHostStatus Status => _controller.Status;

    public bool RestartPending => _controller.RestartPending;

    public event Action<ServerHostStatus>? StatusChanged
    {
        add => _controller.StatusChanged += value;
        remove => _controller.StatusChanged -= value;
    }
}

/// <summary>Result of clicking Save.</summary>
public sealed record ConfigurationSaveResult(bool Saved, bool NeedsServerRestart, string? ErrorMessage = null);

/// <summary>
/// Logic for the configuration window without WinForms dependencies:
/// loading and validating settings, generating grouped API keys, discovering IPv4 addresses,
/// polling engine health, and triggering background tool updates.
/// </summary>
public sealed partial class ConfigurationViewModel : IDisposable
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

    // What the settings file holds; null when it could not be read, so saving always counts as a change.
    private ServerSettings? _savedSettings;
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

    /// <summary>API key currently saved in settings (used e.g. for tool update requests).</summary>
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

    public string ServerStatusText { get; private set; } = TrayStrings.Get("Vm_StatusStopped");

    public string SpotDlStatusText { get; private set; } = TrayStrings.Get("Vm_EngineChecking");

    public string SpotifyDirectStatusText { get; private set; } = TrayStrings.Get("Vm_EngineChecking");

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
        ? TrayStrings.Get("Vm_KeyWarning")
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
            _savedSettings = settings;
        }
        catch (InvalidDataException)
        {
            settings = new ServerSettings();
            _savedSettings = null;
            LoadWarning = TrayStrings.Get("Vm_CorruptedConfigWarning");
        }

        SavedApiKey = settings.ApiKey;
        _originalDiscoveryPort = settings.Discovery.Port;
        _portText = settings.Port.ToString(CultureInfo.InvariantCulture);
        _discoveryEnabled = settings.Discovery.Enabled;
        _autostartEnabled = SafeIsAutostartEnabled();

        // Pre-fill a new key when missing (persisted only when the user clicks Save).
        _apiKey = string.IsNullOrWhiteSpace(settings.ApiKey)
            ? _keyGenerator()
            : settings.ApiKey;

        LocalOverrideWarning = string.IsNullOrWhiteSpace(_localOverrideFilePath)
            ? null
            : TrayStrings.Format("Vm_LocalOverrideWarning", _localOverrideFilePath);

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
            : TrayStrings.Get("Vm_PortError");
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
            SpotDlStatusText = TrayStrings.Get("Vm_EngineUnavailableStopped");
            SpotifyDirectStatusText = TrayStrings.Get("Vm_EngineUnavailableStopped");
            NotifyChanged();
            return;
        }

        SpotDlStatusText = TrayStrings.Get("Vm_EngineChecking");
        SpotifyDirectStatusText = TrayStrings.Get("Vm_EngineChecking");
        NotifyChanged();

        try
        {
            var health = await _diagnosticsClient.GetHealthAsync(baseUri, cancellationToken).ConfigureAwait(false);
            SpotDlStatusText = health.SpotDlAvailable
                ? TrayStrings.Get("Vm_EngineReady")
                : TrayStrings.Get("Vm_EngineSpotDlMissing");
            SpotifyDirectStatusText = health.SpotifyDirectAvailable
                ? TrayStrings.Get("Vm_EngineReady")
                : TrayStrings.Get("Vm_EngineSpotifyDirectOptional");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            SpotDlStatusText = TrayStrings.Format("Vm_EngineCheckFailed", ex.Message);
            SpotifyDirectStatusText = TrayStrings.Get("Vm_EngineUnknown");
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
        ToolUpdateStatusText = TrayStrings.Get("Vm_ToolUpdateInProgress");
        NotifyChanged();

        try
        {
            var status = await _diagnosticsClient.StartToolUpdateAsync(baseUri, SavedApiKey, cancellationToken).ConfigureAwait(false);
            while (status.State != ToolUpdateState.Completed)
            {
                ToolUpdateStatusText = TrayStrings.Get(
                    status.WaitingForDownload == true ? "Vm_ToolUpdateWaiting" : "Vm_ToolUpdateInProgress");
                NotifyChanged();
                if (_toolUpdatePollInterval > TimeSpan.Zero)
                {
                    await Task.Delay(_toolUpdatePollInterval, cancellationToken).ConfigureAwait(false);
                }

                status = await _diagnosticsClient.GetToolUpdateStatusAsync(baseUri, SavedApiKey, cancellationToken).ConfigureAwait(false);
            }

            if (status.Succeeded == true)
            {
                ToolUpdateStatusText = TrayStrings.Get("Vm_ToolUpdateSucceeded");
                await RefreshDiagnosticsAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                ToolUpdateStatusText = TrayStrings.Format(
                    "Vm_ToolUpdateFailed",
                    status.ErrorMessage ?? TrayStrings.Get("Vm_ToolUpdateUnknownError"));
            }
        }
        catch (OperationCanceledException)
        {
            ToolUpdateStatusText = TrayStrings.Get("Vm_ToolUpdateCancelled");
            throw;
        }
        catch (Exception ex)
        {
            ToolUpdateStatusText = TrayStrings.Format("Vm_ToolUpdateException", ex.Message);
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
            // A server that does not run is started again by saving, also without a change (e.g. the port is free now).
            var needsRestart = !HasSameServerSettings(_savedSettings, updated)
                || _hostStatus.RestartPending
                || _hostStatus.Status.State != ServerHostState.Running;
            _settingsStore.Save(updated);
            _autostartManager.Set(_autostartEnabled);
            _savedSettings = updated;
            SavedApiKey = updated.ApiKey;
            SaveError = null;
            NotifyChanged();
            return new ConfigurationSaveResult(true, needsRestart);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            SaveError = TrayStrings.Format("Vm_SaveError", ex.Message);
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

    private static bool HasSameServerSettings(ServerSettings? saved, ServerSettings updated) =>
        saved is not null
        && string.Equals(saved.ApiKey, updated.ApiKey, StringComparison.Ordinal)
        && saved.Port == updated.Port
        && saved.Discovery.Enabled == updated.Discovery.Enabled
        && saved.Discovery.Port == updated.Discovery.Port;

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
            ServerHostState.Running => TrayStrings.Get("Vm_StatusRunning") + FormatPortSuffix(status.Addresses),
            ServerHostState.Starting => TrayStrings.Get("Vm_StatusStarting"),
            ServerHostState.MissingApiKey => status.Message ?? TrayStrings.Get("Vm_StatusMissingKey"),
            ServerHostState.Failed => status.Message ?? TrayStrings.Get("Vm_StatusFailed"),
            _ => TrayStrings.Get("Vm_StatusStopped")
        };

        if (status.State != ServerHostState.Running)
        {
            SpotDlStatusText = TrayStrings.Get("Vm_EngineUnavailableStopped");
            SpotifyDirectStatusText = TrayStrings.Get("Vm_EngineUnavailableStopped");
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
