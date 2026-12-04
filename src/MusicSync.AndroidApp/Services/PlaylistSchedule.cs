using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Services;

/// <summary>Ustawienia i stan automatycznej aktualizacji playlist (Q5: domyślnie włączona, raz dziennie).</summary>
public sealed record PlaylistScheduleState(
    bool AutoUpdateEnabled = true,
    DateTimeOffset? LastAutoUpdateUtc = null,
    string LastAutoUpdateSummary = "");

/// <summary>Zapis <see cref="PlaylistScheduleState"/> (na Androidzie: Preferences).</summary>
public interface IPlaylistScheduleStore
{
    PlaylistScheduleState Load();

    void Save(PlaylistScheduleState state);
}

/// <summary>Planuje albo odwołuje okresowe zadanie w tle (na Androidzie: WorkManager).</summary>
public interface IPlaylistAutoUpdateScheduler
{
    void Apply(bool enabled);
}

/// <summary>Powiadomienie o zmianach w playlistach po automatycznej aktualizacji.</summary>
public interface IPlaylistChangeNotifier
{
    void NotifyChanges(string title, string text);
}

public enum PlaylistAutoUpdateOutcome
{
    /// <summary>Użytkownik wyłączył automatyczną aktualizację.</summary>
    Disabled,

    /// <summary>Brak adresu PC albo klucza — nie ma z kim się łączyć; bez błędu.</summary>
    NotConfigured,

    /// <summary>PC nie odpowiada na /api/health (wyłączony, inna sieć) — cicha próba później.</summary>
    PcUnavailable,

    /// <summary>Aktualizacja przeszła (pojedyncze playlisty mogły się nie udać — widać je na ekranie).</summary>
    Completed
}

/// <summary>Stałe harmonogramu i opis zmian do powiadomienia.</summary>
public static class PlaylistSchedule
{
    /// <summary>Nazwa unikalnego zadania WorkManager (stała, żeby kolejne starty aplikacji nie dublowały zadania).</summary>
    public const string UniqueWorkName = "musicsync-playlist-auto-update";

    public const string NotificationTitle = "MusicSync — playlisty zaktualizowane";

    /// <summary>Q5: raz dziennie, bez warunku Wi-Fi ani ładowania (wymagana jest tylko jakakolwiek sieć).</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    /// <summary>Po niedostępnym PC kolejna próba najwcześniej po tym czasie (liniowo rosnąco).</summary>
    public static readonly TimeSpan RetryBackoff = TimeSpan.FromMinutes(30);

    /// <summary>Jak długo czekać na /api/health, zanim uznamy PC za wyłączony.</summary>
    public static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Tekst powiadomienia, np. „Road Trip: +3, −1 · Chill: +1, −0”; <c>null</c>, gdy żadna playlista się nie zmieniła
    /// (wtedy powiadomienia nie ma). Playlisty z błędem pomijamy — ich stan widać na ekranie głównym.
    /// </summary>
    public static string? DescribeChanges(IReadOnlyList<PlaylistUpdateResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var changed = results
            .Where(r => r.Outcome != PlaylistUpdateOutcome.Failed && (r.AddedCount > 0 || r.RemovedCount > 0))
            .Select(r => $"{r.Name}: +{r.AddedCount}, −{r.RemovedCount}")
            .ToList();
        return changed.Count == 0 ? null : string.Join(" · ", changed);
    }
}

/// <summary>
/// Jeden przebieg automatycznej aktualizacji (wywoływany przez zadanie WorkManager): sprawdza włącznik i ustawienia,
/// pyta PC o /api/health i dopiero wtedy aktualizuje wszystkie playlisty. PC wyłączony = cicha próba później.
/// Bez referencji do Androida — testowane w net10.0.
/// </summary>
public sealed class PlaylistAutoUpdateRunner
{
    private readonly ISettingsStore _settings;
    private readonly ISyncApiClient _client;
    private readonly PlaylistUpdateService _updates;
    private readonly IPlaylistScheduleStore _schedule;
    private readonly IPlaylistChangeNotifier _notifier;
    private readonly TimeProvider _time;
    private readonly TimeSpan _healthTimeout;

    public PlaylistAutoUpdateRunner(
        ISettingsStore settings,
        ISyncApiClient client,
        PlaylistUpdateService updates,
        IPlaylistScheduleStore schedule,
        IPlaylistChangeNotifier notifier,
        TimeProvider? timeProvider = null,
        TimeSpan? healthTimeout = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _updates = updates ?? throw new ArgumentNullException(nameof(updates));
        _schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _time = timeProvider ?? TimeProvider.System;
        _healthTimeout = healthTimeout ?? PlaylistSchedule.HealthTimeout;
    }

    public async Task<PlaylistAutoUpdateOutcome> RunAsync(CancellationToken cancellationToken = default)
    {
        var state = _schedule.Load();
        if (!state.AutoUpdateEnabled)
        {
            return PlaylistAutoUpdateOutcome.Disabled;
        }

        var values = await _settings.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!SettingsUrlValidator.TryNormalizeServerUrl(values.ServerUrl, out var serverUrl, out _) ||
            string.IsNullOrWhiteSpace(values.ApiKey))
        {
            return PlaylistAutoUpdateOutcome.NotConfigured;
        }

        _client.Configure(serverUrl, values.ApiKey.Trim());
        using (var healthCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            healthCts.CancelAfter(_healthTimeout);
            try
            {
                await _client.GetHealthAsync(healthCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // PC wyłączony albo telefon poza siecią domową: bez komunikatu dla użytkownika, WorkManager ponowi.
                System.Diagnostics.Debug.WriteLine($"Playlist auto-update: PC unavailable: {ex.Message}");
                return PlaylistAutoUpdateOutcome.PcUnavailable;
            }
        }

        var results = await _updates.UpdateAllAsync(cancellationToken).ConfigureAwait(false);
        var summary = results.Count > 0 ? PlaylistUpdateService.Summarize(results) : _updates.StatusMessage;
        _schedule.Save(_schedule.Load() with
        {
            LastAutoUpdateUtc = _time.GetUtcNow(),
            LastAutoUpdateSummary = summary
        });

        if (PlaylistSchedule.DescribeChanges(results) is { } changes)
        {
            try
            {
                _notifier.NotifyChanges(PlaylistSchedule.NotificationTitle, changes);
            }
            catch (Exception ex)
            {
                // Powiadomienie jest dodatkiem; zmiany są już zapisane.
                System.Diagnostics.Debug.WriteLine($"Playlist auto-update: notification: {ex.Message}");
            }
        }

        return PlaylistAutoUpdateOutcome.Completed;
    }
}

/// <summary>
/// Sekcja „Automatyczna aktualizacja playlist” na ekranie Ustawień: włącznik (zapis i zaplanowanie/odwołanie
/// zadania od razu) i data ostatniej automatycznej aktualizacji.
/// </summary>
public sealed class PlaylistScheduleSettingsViewModel : INotifyPropertyChanged
{
    private readonly IPlaylistScheduleStore _store;
    private readonly IPlaylistAutoUpdateScheduler _scheduler;
    private PlaylistScheduleState _state = new();
    private string _statusMessage = string.Empty;

    public PlaylistScheduleSettingsViewModel(IPlaylistScheduleStore store, IPlaylistAutoUpdateScheduler scheduler)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool AutoUpdateEnabled
    {
        get => _state.AutoUpdateEnabled;
        set
        {
            if (value == _state.AutoUpdateEnabled)
            {
                return;
            }

            var previous = _state;
            try
            {
                _state = _store.Load() with { AutoUpdateEnabled = value };
                _store.Save(_state);
                _scheduler.Apply(value);
                StatusMessage = value
                    ? "Playlisty będą aktualizowane automatycznie raz dziennie."
                    : "Automatyczna aktualizacja wyłączona. Zostaje przycisk „Aktualizuj playlisty”.";
            }
            catch (Exception ex)
            {
                _state = previous;
                StatusMessage = $"Nie udało się zmienić ustawienia: {ex.Message}";
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(LastAutoUpdateText));
        }
    }

    /// <summary>Np. „Ostatnio: 05.12.2026 03:12 — Zaktualizowano 2/2 playlist: …”.</summary>
    public string LastAutoUpdateText => _state.LastAutoUpdateUtc is { } at
        ? $"Ostatnia automatyczna aktualizacja: {at.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)}" +
          (string.IsNullOrWhiteSpace(_state.LastAutoUpdateSummary) ? string.Empty : $" — {_state.LastAutoUpdateSummary}")
        : "Automatyczna aktualizacja jeszcze się nie odbyła.";

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (_statusMessage != value)
            {
                _statusMessage = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Odczyt przy każdym pokazaniu ekranu (data mogła się zmienić w tle).</summary>
    public void Load()
    {
        try
        {
            _state = _store.Load();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Nie udało się wczytać ustawień aktualizacji: {ex.Message}";
        }

        OnPropertyChanged(nameof(AutoUpdateEnabled));
        OnPropertyChanged(nameof(LastAutoUpdateText));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

#if ANDROID
/// <summary>Stan harmonogramu w Preferences (dostępne także w procesie uruchomionym przez WorkManager).</summary>
public sealed class PreferencesPlaylistScheduleStore : IPlaylistScheduleStore
{
    private const string EnabledKey = "musicsync.playlists.auto_update";
    private const string LastRunKey = "musicsync.playlists.auto_update_last_utc";
    private const string LastSummaryKey = "musicsync.playlists.auto_update_last_summary";

    public PlaylistScheduleState Load()
    {
        var lastRaw = Preferences.Default.Get(LastRunKey, string.Empty);
        DateTimeOffset? last = DateTimeOffset.TryParse(lastRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
        return new PlaylistScheduleState(
            Preferences.Default.Get(EnabledKey, true),
            last,
            Preferences.Default.Get(LastSummaryKey, string.Empty));
    }

    public void Save(PlaylistScheduleState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Preferences.Default.Set(EnabledKey, state.AutoUpdateEnabled);
        Preferences.Default.Set(LastRunKey, state.LastAutoUpdateUtc?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty);
        Preferences.Default.Set(LastSummaryKey, state.LastAutoUpdateSummary ?? string.Empty);
    }
}
#endif
