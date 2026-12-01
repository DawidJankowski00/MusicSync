using System.ComponentModel;
using System.Runtime.CompilerServices;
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

    private string _serverUrl = string.Empty;
    private string _apiKey = string.Empty;
    private string _statusMessage = string.Empty;
    private string _healthDetails = string.Empty;
    private bool _isBusy;
    private bool _isLoaded;

    public SettingsViewModel(ISettingsStore store, ISyncApiClient client)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _client = client ?? throw new ArgumentNullException(nameof(client));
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
    /// Wczytuje zapisane ustawienia. Kolejne wywołania (np. powrót na ekran) nie nadpisują tego,
    /// co użytkownik właśnie wpisał.
    /// </summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (_isLoaded)
        {
            return;
        }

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
        }
        catch (Exception ex)
        {
            StatusMessage = $"Nie udało się wczytać ustawień: {ex.Message}";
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
    /// Zleca serwerowi PC aktualizację narzędzi (yt-dlp i spotDL) przez <c>POST /api/tools/update</c>.
    /// Endpoint wymaga klucza, dlatego pusty klucz jest odrzucany przed wysłaniem żądania.
    /// </summary>
    public async Task UpdateToolsAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        if (!TryNormalizeUrl(out var normalized))
        {
            return;
        }

        var apiKey = ApiKey.Trim();
        if (apiKey.Length == 0)
        {
            StatusMessage = "Podaj klucz X-Api-Key, żeby zaktualizować narzędzia na PC.";
            return;
        }

        ServerUrl = normalized;
        IsBusy = true;
        StatusMessage = "Zlecam aktualizację narzędzi na serwerze PC...";
        try
        {
            _client.Configure(normalized, apiKey);
            var report = await _client.UpdateToolsAsync(cancellationToken);
            StatusMessage = string.IsNullOrWhiteSpace(report)
                ? "Serwer PC zaktualizował narzędzia."
                : $"Serwer PC: {report}";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Przerwano aktualizację narzędzi.";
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
