using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MusicSync.AndroidApp.Services;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.ViewModels;

/// <summary>
/// View-model ekranu ustawień: adres serwera PC, klucz X-Api-Key, test połączenia (health z listą
/// dostępnych silników) i zdalna aktualizacja narzędzi na PC. Bez referencji do MAUI, więc testuje
/// się go jednostkowo z fałszywym klientem i fałszywym magazynem ustawień.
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

    /// <param name="store">Magazyn ustawień (adres w Preferences, klucz w SecureStorage).</param>
    /// <param name="client">Klient do testu połączenia (krótki limit czasu).</param>
    /// <param name="updateClient">
    /// Klient do zlecania aktualizacji narzędzi i odpytywania jej statusu w tle. Gdy pominięty, używany jest <paramref name="client"/>.
    /// </param>
    /// <param name="toolUpdatePollInterval">Odstęp między kolejnymi odpytaniami <c>GET /api/tools/update/status</c>.</param>
    /// <param name="maxToolUpdatePolls">Maksymalna liczba odpytań zanim widok odda sterowanie użytkownikowi.</param>
    /// <param name="delayAsync">Abstrakcja opóźnienia dla deterministycznych testów jednostkowych.</param>
    /// <param name="discovery">Wyszukiwanie serwerów w sieci; gdy pominięte, przycisk wyszukiwania nic nie robi.</param>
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

    /// <summary>Podpowiedź pola klucza: skąd go wziąć po wybraniu znalezionego komputera.</summary>
    public const string ApiKeyHint = "Klucz z okna MusicSync na komputerze";

    public const string NothingFoundMessage =
        "Nie znaleziono komputera z MusicSync. Sprawdź, czy telefon i komputer są w tej samej sieci Wi-Fi, " +
        "komputer jest włączony i działa na nim MusicSync Server, a zapora Windows przepuszcza MusicSync (UDP 5223).";

    /// <summary>Serwery znalezione ostatnim wyszukiwaniem; dotknięcie wpisuje adres.</summary>
    public ObservableCollection<DiscoveredServer> DiscoveredServers { get; } = new();

    /// <summary>Wynik wyszukiwania: liczba znalezionych komputerów albo podpowiedź, czemu nic nie ma.</summary>
    public string DiscoveryMessage
    {
        get => _discoveryMessage;
        private set => SetProperty(ref _discoveryMessage, value);
    }

    /// <summary>Widok ustawia fokus na polu klucza (po wybraniu znalezionego komputera).</summary>
    public event EventHandler? ApiKeyFocusRequested;

    /// <summary>Wyszukuje serwery MusicSync w sieci lokalnej (UDP 5223) i pokazuje je na liście.</summary>
    public async Task FindServersAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || _discovery is null)
        {
            return;
        }

        IsBusy = true;
        DiscoveredServers.Clear();
        DiscoveryMessage = "Szukam komputera z MusicSync w sieci Wi-Fi...";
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
                1 => "Znaleziono komputer. Dotknij go, żeby wpisać adres.",
                _ => $"Znaleziono komputery: {servers.Count}. Dotknij właściwego, żeby wpisać adres."
            };
        }
        catch (OperationCanceledException)
        {
            DiscoveryMessage = "Przerwano wyszukiwanie.";
        }
        catch (Exception ex)
        {
            DiscoveryMessage = $"Nie udało się wyszukać komputera (czy Wi-Fi jest włączone?): {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Wpisuje adres wybranego komputera i prosi widok o fokus na polu klucza. Nie zapisuje ustawień:
    /// użytkownik dopisuje klucz i dotyka Zapisz.
    /// </summary>
    public void SelectDiscoveredServer(DiscoveredServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        ServerUrl = server.ServerUrl;
        HealthDetails = string.Empty;
        StatusMessage = $"Wpisano adres komputera {server.MachineName}. Wpisz klucz z okna MusicSync na komputerze i dotknij Zapisz.";
        ApiKeyFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Waliduje zeskanowany kod QR (<c>musicsync://pair?url=…&amp;key=…</c>), wpisuje adres i klucz
    /// (nie nadpisując obecnych wartości przy błędnym kodzie) i od razu uruchamia test połączenia.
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

        ServerUrl = payload.ServerUrl;
        ApiKey = payload.ApiKey;
        await TestConnectionAsync(cancellationToken);
        return true;
    }

    /// <summary>Wyświetla czytelny komunikat błędu skanowania QR (np. brak uprawnienia aparatu).</summary>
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

    /// <summary>Ostatni komunikat: wynik zapisu, testu połączenia albo aktualizacji narzędzi.</summary>
    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>Wersja serwera i dostępność silników zwrócone przez <c>GET /api/health</c>.</summary>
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
    /// Wczytuje zapisane ustawienia przy pierwszym otwarciu ekranu, a przy każdym wejściu sprawdza
    /// bieżący stan aktualizacji narzędzi na PC (jeśli serwer i klucz są ustawione), nie nadpisując
    /// pól edytowanych przez użytkownika.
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
                    ? "Skonfiguruj adres serwera PC, żeby połączyć się z komputerem."
                    : string.Empty;
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "Przerwano wczytywanie ustawień.";
                return;
            }
            catch (Exception ex)
            {
                StatusMessage = $"Nie udało się wczytać ustawień: {ex.Message}";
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
    /// Zapisuje adres i klucz po walidacji adresu. Zwraca <c>false</c>, gdy dane są niepoprawne
    /// albo zapis się nie udał — wtedy <see cref="StatusMessage"/> mówi dlaczego.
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
            StatusMessage = "Podaj klucz X-Api-Key z appsettings.Local.json serwera PC.";
            return false;
        }

        ServerUrl = normalized;
        IsBusy = true;
        try
        {
            await _store.SaveAsync(new SettingsValues(normalized, apiKey), cancellationToken);
            ApiKey = apiKey;
            StatusMessage = "Zapisano ustawienia.";
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Przerwano zapisywanie ustawień.";
            return false;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Nie udało się zapisać ustawień: {ex.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Sprawdza połączenie z serwerem PC przez <c>GET /api/health</c> i pokazuje wersję serwera
    /// oraz dostępność silników. Health nie wymaga klucza, więc test działa też bez zapisanego klucza.
    /// </summary>
    public async Task TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        if (!TryNormalizeUrl(out var normalized))
        {
            return;
        }

        ServerUrl = normalized;
        IsBusy = true;
        StatusMessage = "Sprawdzam połączenie z serwerem PC...";
        HealthDetails = string.Empty;
        try
        {
            _client.Configure(normalized, ApiKey.Trim());
            var health = await _client.GetHealthAsync(cancellationToken);
            HealthDetails = FormatHealth(health);
            StatusMessage = "Połączenie z serwerem PC działa.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Przerwano sprawdzanie połączenia.";
        }
        catch (SyncApiException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Nieoczekiwany błąd: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Zleca serwerowi PC aktualizację narzędzi w tle (<c>POST /api/tools/update</c>) i jeśli
    /// odpowiedź ma stan <c>running</c>, okresowo odpytuje <c>GET /api/tools/update/status</c>.
    /// Przerwanie połączenia nie zatrzymuje aktualizacji na PC.
    /// </summary>
    public async Task UpdateToolsAsync(CancellationToken cancellationToken = default)
    {
        if (!TryBeginToolsOperation("Podaj klucz X-Api-Key, żeby zaktualizować narzędzia na PC.", out var normalized, out var apiKey))
        {
            return;
        }

        ServerUrl = normalized;
        IsBusy = true;
        StatusMessage = "Zlecanie aktualizacji narzędzi na PC...";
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
                StatusMessage = "Aktualizacja narzędzi w toku na PC...";
                await PollToolUpdateStatusAsync(cancellationToken);
                return;
            }

            StatusMessage = FormatParsedStatusOrReport(initialStatus, initial);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = pollingStarted
                ? "Przerwano podgląd statusu — aktualizacja narzędzi nadal działa na PC."
                : "Przerwano aktualizację narzędzi.";
        }
        catch (SyncApiException ex) when (pollingStarted && ex.Kind == SyncApiErrorKind.NetworkError)
        {
            StatusMessage = "Utracono połączenie podczas sprawdzania statusu — aktualizacja narzędzi nadal działa na PC.";
        }
        catch (SyncApiException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Nieoczekiwany błąd: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Jednorazowo pobiera bieżący status aktualizacji narzędzi z <c>GET /api/tools/update/status</c>.
    /// </summary>
    public async Task RefreshToolUpdateStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!TryBeginToolsOperation("Podaj klucz X-Api-Key, żeby sprawdzić status aktualizacji na PC.", out var normalized, out var apiKey))
        {
            return;
        }

        ServerUrl = normalized;
        IsBusy = true;
        StatusMessage = "Sprawdzam status aktualizacji narzędzi na PC...";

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
            StatusMessage = "Przerwano sprawdzanie statusu aktualizacji narzędzi.";
        }
        catch (SyncApiException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Nieoczekiwany błąd: {ex.Message}";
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
                StatusMessage = "Brak aktywnej aktualizacji narzędzi na PC.";
                return;
            }
        }

        StatusMessage = "Aktualizacja narzędzi nadal trwa na PC. Wróć do Ustawień za chwilę, żeby zobaczyć wynik.";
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
                StatusMessage = "Aktualizacja narzędzi w toku na PC...";
            }
            else if (string.Equals(status.State, "completed", StringComparison.OrdinalIgnoreCase))
            {
                StatusMessage = FormatToolUpdateStatus(status);
            }
        }
        catch
        {
            // Błąd sieci, anulowanie lub odrzucony klucz podczas otwierania Ustawień nie mogą blokować edycji konfiguracji.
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
            $"Serwer w wersji {health.ServerVersion}.",
            $"spotDL: {(health.SpotDlAvailable ? "dostępny" : "niedostępny")}.",
            $"Spotify Direct: {(health.SpotifyDirectAvailable ? "dostępny" : "niedostępny")}.");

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
            return "Brak aktywnej aktualizacji narzędzi na PC.";
        }

        if (string.Equals(status.State, "running", StringComparison.OrdinalIgnoreCase))
        {
            return "Aktualizacja narzędzi w toku na PC...";
        }

        if (string.Equals(status.State, "completed", StringComparison.OrdinalIgnoreCase))
        {
            return FormatToolUpdateStatus(status);
        }

        return FormatToolUpdateReport(rawPayload);
    }

    private static string FormatToolUpdateStatus(ToolUpdateStatusPayload status) =>
        FormatToolUpdateResult(status.Succeeded, status.YtDlp, status.SpotDl, status.ErrorMessage);

    /// <summary>
    /// Zamienia raport JSON z <c>POST /api/tools/update</c> na krótki komunikat dla telefonu.
    /// Surowy JSON (z całym wyjściem pip/yt-dlp) nie jest pokazywany — użytkownik ma wiedzieć,
    /// czy aktualizacja się udała, a jeśli nie, które narzędzie zawiodło i dlaczego.
    /// </summary>
    private static string FormatToolUpdateReport(string? report)
    {
        if (string.IsNullOrWhiteSpace(report) || string.Equals(report, "OK", StringComparison.Ordinal))
        {
            return "Serwer PC zaktualizował narzędzia.";
        }

        ToolUpdateStatusPayload? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<ToolUpdateStatusPayload>(report, MusicSyncJson.Options);
        }
        catch (JsonException)
        {
            return "Serwer PC odpowiedział, ale nie udało się odczytać wyniku aktualizacji.";
        }

        if (parsed is null)
        {
            return "Serwer PC odpowiedział, ale nie udało się odczytać wyniku aktualizacji.";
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
            return "Narzędzia na PC zaktualizowane (yt-dlp i spotDL).";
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
            return $"Aktualizacja nie powiodła się — {string.Join("; ", failures)}.";
        }

        return string.IsNullOrWhiteSpace(fallbackError)
            ? "Aktualizacja narzędzi nie powiodła się."
            : $"Aktualizacja nie powiodła się — {DescribeFailure(fallbackError)}.";
    }

    private static string DescribeFailure(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return "nieznany błąd";
        }

        var trimmed = errorMessage.Trim();
        return trimmed.Length <= 300 ? trimmed : trimmed[..300] + "…";
    }

    /// <summary>
    /// Wspólny kształt odpowiedzi <c>GET /api/tools/update/status</c> oraz starszego raportu
    /// <c>ToolUpdateReport</c>. Zbędne pola (<c>output</c>, <c>exitCode</c>) są ignorowane;
    /// konstruktor bezparametrowy pozwala na bezpieczną deserializację częściowych payloadów przy
    /// włączonym <c>RespectRequiredConstructorParameters</c>.
    /// </summary>
    private sealed class ToolUpdateStatusPayload
    {
        public string? State { get; init; }
        public bool? Succeeded { get; init; }
        public ToolCommandResultItem? YtDlp { get; init; }
        public ToolCommandResultItem? SpotDl { get; init; }
        public string? ErrorMessage { get; init; }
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
