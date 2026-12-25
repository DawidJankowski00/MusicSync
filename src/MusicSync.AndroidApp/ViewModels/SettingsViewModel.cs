using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MusicSync.AndroidApp.Services;
using MusicSync.Shared;
using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.ViewModels;

/// <summary>
/// View model of the Settings screen: PC server address, X-Api-Key access key, connection test (health with
/// the list of available engines) and remote tools update on the PC. No MAUI references, so it is unit tested
/// with a fake client and a fake settings store.
/// </summary>
public sealed class SettingsViewModel : INotifyPropertyChanged
{
    private readonly ISettingsStore _store;
    private readonly ISyncApiClient _client;
    private readonly ISyncApiClient _updateClient;
    private readonly TimeSpan _toolUpdatePollInterval;
    private readonly int _maxToolUpdatePolls;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly IServerDiscovery? _discovery;

    private string _discoveryMessage = string.Empty;
    private string _serverUrl = string.Empty;
    private string _apiKey = string.Empty;
    private string _statusMessage = string.Empty;
    private string _healthDetails = string.Empty;
    private bool _isBusy;
    private bool _isLoaded;

    /// <param name="store">Settings store (address in Preferences, key in SecureStorage).</param>
    /// <param name="client">Client for the connection test (short timeout).</param>
    /// <param name="updateClient">
    /// Client that starts the tools update and polls its status in the background. When omitted, <paramref name="client"/> is used.
    /// </param>
    /// <param name="toolUpdatePollInterval">Interval between <c>GET /api/tools/update/status</c> polls.</param>
    /// <param name="maxToolUpdatePolls">Maximum number of polls before the view hands control back to the user.</param>
    /// <param name="delayAsync">Delay abstraction for deterministic unit tests.</param>
    /// <param name="discovery">Server discovery on the network; when omitted, the search button does nothing.</param>
    public SettingsViewModel(
        ISettingsStore store,
        ISyncApiClient client,
        ISyncApiClient? updateClient = null,
        TimeSpan? toolUpdatePollInterval = null,
        int maxToolUpdatePolls = 5,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        IServerDiscovery? discovery = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _updateClient = updateClient ?? client;
        _toolUpdatePollInterval = toolUpdatePollInterval is { } interval && interval >= TimeSpan.Zero
            ? interval
            : TimeSpan.FromSeconds(2);
        _maxToolUpdatePolls = Math.Max(1, maxToolUpdatePolls);
        _delayAsync = delayAsync ?? Task.Delay;
        _discovery = discovery;
    }

    /// <summary>Key field hint: where to find the key after choosing a found computer.</summary>
    public static string ApiKeyHint => Settings.ApiKeyPlaceholder;

    public static string NothingFoundMessage => Settings.DiscoveryNothingFound;

    /// <summary>Servers found by the last search; a tap fills in the address.</summary>
    public ObservableCollection<DiscoveredServer> DiscoveredServers { get; } = new();

    /// <summary>Search result: how many computers were found, or a hint why there are none.</summary>
    public string DiscoveryMessage
    {
        get => _discoveryMessage;
        private set => SetProperty(ref _discoveryMessage, value);
    }

    /// <summary>The view moves the focus to the key field (after a found computer is chosen).</summary>
    public event EventHandler? ApiKeyFocusRequested;

    /// <summary>Looks for MusicSync servers on the local network (UDP 5223) and lists them.</summary>
    public async Task FindServersAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || _discovery is null)
        {
            return;
        }

        IsBusy = true;
        DiscoveredServers.Clear();
        DiscoveryMessage = Settings.DiscoverySearching;
        try
        {
            var servers = await _discovery.FindAsync(cancellationToken);
            foreach (var server in servers)
            {
                DiscoveredServers.Add(server);
            }

            DiscoveryMessage = servers.Count switch
            {
                0 => NothingFoundMessage,
                1 => Settings.DiscoveryFoundOne,
                _ => Text.Format(Settings.DiscoveryFoundMany, servers.Count)
            };
        }
        catch (OperationCanceledException)
        {
            DiscoveryMessage = Settings.DiscoveryCancelled;
        }
        catch (Exception ex)
        {
            DiscoveryMessage = Text.Format(Settings.DiscoveryFailed, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Fills in the address of the chosen computer and asks the view to focus the key field. Does not save:
    /// the user adds the key and taps Save.
    /// </summary>
    public void SelectDiscoveredServer(DiscoveredServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        ServerUrl = server.ServerUrl;
        HealthDetails = string.Empty;
        StatusMessage = Text.Format(Settings.DiscoveredServerSelected, server.MachineName);
        ApiKeyFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Validates a scanned QR code (<c>musicsync://pair?url=…&amp;key=…</c>), fills in the address and key
    /// (keeping the current values when the code is wrong), runs the connection test and saves them when the server
    /// accepts the key. Returns <c>true</c> when they were saved. After a rejected key the previous values come back;
    /// when the server does not answer, the scanned ones stay in the fields, so the user can still save them.
    /// </summary>
    public async Task<bool> ApplyPairingCodeAsync(string? rawQrPayload, CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return false;
        }

        if (!PairingCodeParser.TryParse(rawQrPayload, out var payload, out var error) || payload is null)
        {
            HealthDetails = string.Empty;
            StatusMessage = error ?? PairingCodeParser.WrongCodeError;
            return false;
        }

        var (previousUrl, previousKey) = (ServerUrl, ApiKey);
        ServerUrl = payload.ServerUrl;
        ApiKey = payload.ApiKey;
        switch (await CheckConnectionAsync(cancellationToken))
        {
            case ConnectionCheck.KeyAccepted:
                if (!await SaveAsync(cancellationToken))
                {
                    return false;
                }

                StatusMessage = Settings.PairingSaved;
                return true;

            case ConnectionCheck.KeyRejected:
                ServerUrl = previousUrl;
                ApiKey = previousKey;
                HealthDetails = string.Empty;
                StatusMessage = Settings.PairingKeyRejected;
                return false;

            default:
                StatusMessage = Text.Format(Settings.PairingNotSaved, StatusMessage);
                return false;
        }
    }

    /// <summary>Shows a readable QR scan error (for example, no camera permission).</summary>
    public void ReportQrScanError(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        HealthDetails = string.Empty;
        StatusMessage = message;
    }

    public string ServerUrl
    {
        get => _serverUrl;
        set => SetProperty(ref _serverUrl, value ?? string.Empty);
    }

    public string ApiKey
    {
        get => _apiKey;
        set => SetProperty(ref _apiKey, value ?? string.Empty);
    }

    /// <summary>Last message: the result of saving, the connection test or the tools update.</summary>
    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>Server version and engine availability returned by <c>GET /api/health</c>.</summary>
    public string HealthDetails
    {
        get => _healthDetails;
        private set => SetProperty(ref _healthDetails, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsNotBusy));
            }
        }
    }

    public bool IsNotBusy => !IsBusy;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Loads the saved settings the first time the screen opens, and on every visit checks the current
    /// tools update state on the PC (when the server and key are set), without overwriting fields the user
    /// is editing.
    /// </summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!_isLoaded)
        {
            try
            {
                var values = await _store.LoadAsync(cancellationToken);
                ServerUrl = values.ServerUrl;
                ApiKey = values.ApiKey;
                _isLoaded = true;
                StatusMessage = string.IsNullOrWhiteSpace(values.ServerUrl)
                    ? Settings.NotConfigured
                    : string.Empty;
            }
            catch (OperationCanceledException)
            {
                StatusMessage = Settings.LoadCancelled;
                return;
            }
            catch (Exception ex)
            {
                StatusMessage = Text.Format(Settings.LoadFailed, ex.Message);
                return;
            }
        }

        if (!IsBusy
            && SettingsUrlValidator.TryNormalizeServerUrl(ServerUrl, out var normalized, out _)
            && !string.IsNullOrWhiteSpace(ApiKey))
        {
            await RefreshToolUpdateStatusQuietlyAsync(normalized, ApiKey.Trim(), cancellationToken);
        }
    }

    /// <summary>
    /// Saves the address and key after validating the address. Returns <c>false</c> when the data is invalid
    /// or saving failed; <see cref="StatusMessage"/> then says why.
    /// </summary>
    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return false;
        }

        if (!TryNormalizeUrl(out var normalized))
        {
            return false;
        }

        var apiKey = ApiKey.Trim();
        if (apiKey.Length == 0)
        {
            StatusMessage = Settings.ApiKeyMissing;
            return false;
        }

        ServerUrl = normalized;
        IsBusy = true;
        try
        {
            await _store.SaveAsync(new SettingsValues(normalized, apiKey), cancellationToken);
            ApiKey = apiKey;
            StatusMessage = Settings.Saved;
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Settings.SaveCancelled;
            return false;
        }
        catch (Exception ex)
        {
            StatusMessage = Text.Format(Settings.SaveFailed, ex.Message);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Checks the connection to the PC server with <c>GET /api/health</c>, shows the server version and engine
    /// availability, and then checks the access key. Health needs no key, so alone it would also pass with a wrong one.
    /// </summary>
    public Task TestConnectionAsync(CancellationToken cancellationToken = default) => CheckConnectionAsync(cancellationToken);

    private enum ConnectionCheck
    {
        /// <summary>Not checked (busy, wrong address), no answer or another error; <see cref="StatusMessage"/> says why.</summary>
        Failed,
        KeyMissing,
        KeyRejected,
        KeyAccepted
    }

    private async Task<ConnectionCheck> CheckConnectionAsync(CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return ConnectionCheck.Failed;
        }

        if (!TryNormalizeUrl(out var normalized))
        {
            return ConnectionCheck.Failed;
        }

        ServerUrl = normalized;
        IsBusy = true;
        StatusMessage = Settings.ConnectionChecking;
        HealthDetails = string.Empty;
        try
        {
            var apiKey = ApiKey.Trim();
            _client.Configure(normalized, apiKey);
            var health = await _client.GetHealthAsync(cancellationToken);
            HealthDetails = FormatHealth(health);
            if (apiKey.Length == 0)
            {
                StatusMessage = Settings.ConnectionKeyMissing;
                return ConnectionCheck.KeyMissing;
            }

            // Any request that needs the key; this one only reads.
            await _client.GetToolsUpdateStatusAsync(cancellationToken);
            StatusMessage = Settings.ConnectionOk;
            return ConnectionCheck.KeyAccepted;
        }
        catch (SyncApiException ex) when (ex.Kind == SyncApiErrorKind.Unauthorized)
        {
            StatusMessage = Settings.ConnectionKeyRejected;
            return ConnectionCheck.KeyRejected;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Settings.ConnectionCheckCancelled;
        }
        catch (SyncApiException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            StatusMessage = Text.Format(Settings.UnexpectedError, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }

        return ConnectionCheck.Failed;
    }

    /// <summary>
    /// Asks the PC server to update the tools in the background (<c>POST /api/tools/update</c>) and, when the
    /// answer is <c>running</c>, polls <c>GET /api/tools/update/status</c>. A lost connection does not stop
    /// the update on the PC.
    /// </summary>
    public async Task UpdateToolsAsync(CancellationToken cancellationToken = default)
    {
        if (!TryBeginToolsOperation(Settings.ApiKeyMissingForToolsUpdate, out var normalized, out var apiKey))
        {
            return;
        }

        ServerUrl = normalized;
        IsBusy = true;
        StatusMessage = Settings.ToolsUpdateRequesting;
        var pollingStarted = false;

        try
        {
            _updateClient.Configure(normalized, apiKey);
            var initial = await _updateClient.UpdateToolsAsync(cancellationToken);

            if (!TryDeserializeToolStatus(initial, out var initialStatus))
            {
                StatusMessage = FormatToolUpdateReport(initial);
                return;
            }

            if (string.Equals(initialStatus?.State, "running", StringComparison.OrdinalIgnoreCase))
            {
                pollingStarted = true;
                StatusMessage = DescribeRunning(initialStatus);
                await PollToolUpdateStatusAsync(cancellationToken);
                return;
            }

            StatusMessage = FormatParsedStatusOrReport(initialStatus, initial);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = pollingStarted
                ? Settings.ToolsUpdateWatchCancelled
                : Settings.ToolsUpdateCancelled;
        }
        catch (SyncApiException ex) when (pollingStarted && ex.Kind == SyncApiErrorKind.NetworkError)
        {
            StatusMessage = Settings.ToolsUpdateConnectionLost;
        }
        catch (SyncApiException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            StatusMessage = Text.Format(Settings.UnexpectedError, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Reads the current tools update status once from <c>GET /api/tools/update/status</c>.
    /// </summary>
    public async Task RefreshToolUpdateStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!TryBeginToolsOperation(Settings.ApiKeyMissingForToolsStatus, out var normalized, out var apiKey))
        {
            return;
        }

        ServerUrl = normalized;
        IsBusy = true;
        StatusMessage = Settings.ToolsStatusChecking;

        try
        {
            _updateClient.Configure(normalized, apiKey);
            var json = await _updateClient.GetToolsUpdateStatusAsync(cancellationToken);
            if (TryDeserializeToolStatus(json, out var status))
            {
                StatusMessage = FormatParsedStatusOrReport(status, json);
            }
            else
            {
                StatusMessage = FormatToolUpdateReport(json);
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Settings.ToolsStatusCheckCancelled;
        }
        catch (SyncApiException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            StatusMessage = Text.Format(Settings.UnexpectedError, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool TryBeginToolsOperation(string missingKeyMessage, out string normalized, out string apiKey)
    {
        normalized = string.Empty;
        apiKey = string.Empty;

        if (IsBusy)
        {
            return false;
        }

        if (!TryNormalizeUrl(out normalized))
        {
            return false;
        }

        apiKey = ApiKey.Trim();
        if (apiKey.Length == 0)
        {
            StatusMessage = missingKeyMessage;
            return false;
        }

        return true;
    }

    private async Task PollToolUpdateStatusAsync(CancellationToken cancellationToken)
    {
        var waiting = false;
        for (var poll = 0; poll < _maxToolUpdatePolls; poll++)
        {
            await _delayAsync(_toolUpdatePollInterval, cancellationToken);
            var statusJson = await _updateClient.GetToolsUpdateStatusAsync(cancellationToken);

            if (!TryDeserializeToolStatus(statusJson, out var status) || status is null)
            {
                StatusMessage = FormatToolUpdateReport(statusJson);
                return;
            }

            if (string.Equals(status.State, "completed", StringComparison.OrdinalIgnoreCase))
            {
                StatusMessage = FormatToolUpdateStatus(status);
                return;
            }

            if (string.Equals(status.State, "idle", StringComparison.OrdinalIgnoreCase))
            {
                StatusMessage = Settings.ToolsUpdateIdle;
                return;
            }

            waiting = status.WaitingForDownload == true;
            StatusMessage = DescribeRunning(status);
        }

        if (!waiting)
        {
            StatusMessage = Settings.ToolsUpdateStillRunning;
        }
    }

    private async Task RefreshToolUpdateStatusQuietlyAsync(
        string serverUrl,
        string apiKey,
        CancellationToken cancellationToken)
    {
        try
        {
            _updateClient.Configure(serverUrl, apiKey);
            var json = await _updateClient.GetToolsUpdateStatusAsync(cancellationToken);
            if (!TryDeserializeToolStatus(json, out var status) || status is null)
            {
                return;
            }

            if (string.Equals(status.State, "running", StringComparison.OrdinalIgnoreCase))
            {
                StatusMessage = DescribeRunning(status);
            }
            else if (string.Equals(status.State, "completed", StringComparison.OrdinalIgnoreCase))
            {
                StatusMessage = FormatToolUpdateStatus(status);
            }
        }
        catch
        {
            // A network error, cancellation or rejected key while Settings opens must not block editing the configuration.
        }
    }

    private bool TryNormalizeUrl(out string normalized)
    {
        if (SettingsUrlValidator.TryNormalizeServerUrl(ServerUrl, out normalized, out var error))
        {
            return true;
        }

        StatusMessage = error;
        HealthDetails = string.Empty;
        return false;
    }

    private static string FormatHealth(HealthResponse health) =>
        string.Join(
            Environment.NewLine,
            Text.Format(Settings.HealthServerVersion, health.ServerVersion),
            $"spotDL: {Availability(health.SpotDlAvailable)}.",
            $"Spotify Direct: {Availability(health.SpotifyDirectAvailable)}.");

    private static string Availability(bool available) =>
        available ? Settings.HealthEngineAvailable : Settings.HealthEngineUnavailable;

    private static bool TryDeserializeToolStatus(string? payload, out ToolUpdateStatusPayload? status)
    {
        status = null;
        if (string.IsNullOrWhiteSpace(payload) || string.Equals(payload, "OK", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<ToolUpdateStatusPayload>(payload, MusicSyncJson.Options);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.State))
            {
                return false;
            }

            status = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string FormatParsedStatusOrReport(ToolUpdateStatusPayload? status, string rawPayload)
    {
        if (status is null)
        {
            return FormatToolUpdateReport(rawPayload);
        }

        if (string.Equals(status.State, "idle", StringComparison.OrdinalIgnoreCase))
        {
            return Settings.ToolsUpdateIdle;
        }

        if (string.Equals(status.State, "running", StringComparison.OrdinalIgnoreCase))
        {
            return DescribeRunning(status);
        }

        if (string.Equals(status.State, "completed", StringComparison.OrdinalIgnoreCase))
        {
            return FormatToolUpdateStatus(status);
        }

        return FormatToolUpdateReport(rawPayload);
    }

    private static string FormatToolUpdateStatus(ToolUpdateStatusPayload status) =>
        // Nothing failed: the server only says where its tools come from and how to update them.
        status.ManagedOutside == true && !string.IsNullOrWhiteSpace(status.ErrorMessage)
            ? status.ErrorMessage.Trim()
            : FormatToolUpdateResult(status.Succeeded, status.YtDlp, status.SpotDl, status.ErrorMessage);

    private static string DescribeRunning(ToolUpdateStatusPayload? status) =>
        status?.WaitingForDownload == true ? Settings.ToolsUpdateWaiting : Settings.ToolsUpdateRunning;

    /// <summary>
    /// Turns the JSON report of <c>POST /api/tools/update</c> into a short message for the phone. The raw JSON
    /// (with the whole pip/yt-dlp output) is not shown: the user needs to know whether the update worked and,
    /// if not, which tool failed and why.
    /// </summary>
    private static string FormatToolUpdateReport(string? report)
    {
        if (string.IsNullOrWhiteSpace(report) || string.Equals(report, "OK", StringComparison.Ordinal))
        {
            return Settings.ToolsUpdatedByServer;
        }

        ToolUpdateStatusPayload? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<ToolUpdateStatusPayload>(report, MusicSyncJson.Options);
        }
        catch (JsonException)
        {
            return Settings.ToolsUpdateReportUnreadable;
        }

        if (parsed is null)
        {
            return Settings.ToolsUpdateReportUnreadable;
        }

        var effectiveSucceeded = parsed.Succeeded ?? (parsed.YtDlp is { Succeeded: true } && parsed.SpotDl is { Succeeded: true });
        return FormatToolUpdateResult(effectiveSucceeded, parsed.YtDlp, parsed.SpotDl, parsed.ErrorMessage);
    }

    private static string FormatToolUpdateResult(
        bool? explicitSucceeded,
        ToolCommandResultItem? ytDlpItem,
        ToolCommandResultItem? spotDlItem,
        string? fallbackError)
    {
        var toolsSucceeded = ytDlpItem is { Succeeded: true } && spotDlItem is { Succeeded: true };
        if (explicitSucceeded == true || (explicitSucceeded is null && toolsSucceeded))
        {
            return Settings.ToolsUpdatedBoth;
        }

        var failures = new List<string>();
        if (ytDlpItem is { Succeeded: false })
        {
            failures.Add($"yt-dlp: {DescribeFailure(ytDlpItem.ErrorMessage)}");
        }

        if (spotDlItem is { Succeeded: false })
        {
            failures.Add($"spotDL: {DescribeFailure(spotDlItem.ErrorMessage)}");
        }

        if (failures.Count > 0)
        {
            return Text.Format(Settings.ToolsUpdateFailedWith, string.Join("; ", failures));
        }

        return string.IsNullOrWhiteSpace(fallbackError)
            ? Settings.ToolsUpdateFailed
            : Text.Format(Settings.ToolsUpdateFailedWith, DescribeFailure(fallbackError));
    }

    private static string DescribeFailure(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return Settings.UnknownError;
        }

        var trimmed = errorMessage.Trim();
        return trimmed.Length <= 300 ? trimmed : trimmed[..300] + "…";
    }

    /// <summary>
    /// Common shape of the <c>GET /api/tools/update/status</c> answer and of the older <c>ToolUpdateReport</c>.
    /// Unused fields (<c>output</c>, <c>exitCode</c>) are ignored; the parameterless constructor lets partial
    /// payloads deserialize safely with <c>RespectRequiredConstructorParameters</c> on.
    /// </summary>
    private sealed class ToolUpdateStatusPayload
    {
        public string? State { get; init; }
        public bool? Succeeded { get; init; }
        public ToolCommandResultItem? YtDlp { get; init; }
        public ToolCommandResultItem? SpotDl { get; init; }
        public string? ErrorMessage { get; init; }
        public bool? WaitingForDownload { get; init; }
        public bool? ManagedOutside { get; init; }
    }

    private sealed class ToolCommandResultItem
    {
        public bool Succeeded { get; init; }
        public string? ErrorMessage { get; init; }
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
