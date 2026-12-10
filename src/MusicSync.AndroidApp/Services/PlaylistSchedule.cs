using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Services;

/// <summary>Settings and state for automatic playlist updates (Q5: enabled by default, once a day).</summary>
public sealed record PlaylistScheduleState(
    bool AutoUpdateEnabled = true,
    DateTimeOffset? LastAutoUpdateUtc = null,
    string LastAutoUpdateSummary = "");

/// <summary>Persists <see cref="PlaylistScheduleState"/> (Preferences on Android).</summary>
public interface IPlaylistScheduleStore
{
    PlaylistScheduleState Load();

    void Save(PlaylistScheduleState state);
}

/// <summary>Schedules or cancels the periodic background job (WorkManager on Android).</summary>
public interface IPlaylistAutoUpdateScheduler
{
    void Apply(bool enabled);
}

/// <summary>Notification for playlist changes after an automatic update.</summary>
public interface IPlaylistChangeNotifier
{
    void NotifyChanges(string title, string text);
}

public enum PlaylistAutoUpdateOutcome
{
    /// <summary>The user disabled automatic updates.</summary>
    Disabled,

    /// <summary>Server URL or API key missing — nothing to connect to; not an error.</summary>
    NotConfigured,

    /// <summary>PC did not respond to /api/health (off or different network) — retry silently later.</summary>
    PcUnavailable,

    /// <summary>Update completed (individual playlists may have failed and are shown on screen).</summary>
    Completed
}

/// <summary>Schedule constants and change summary formatting for notifications.</summary>
public static class PlaylistSchedule
{
    /// <summary>Stable WorkManager unique work name so subsequent app launches do not duplicate the job.</summary>
    public const string UniqueWorkName = "musicsync-playlist-auto-update";

    public static string NotificationTitle => Sync.AutoUpdateNotificationTitle;

    /// <summary>Q5: once a day without requiring Wi-Fi or charging (any network connection suffices).</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    /// <summary>Minimum delay before retrying after an unreachable PC (linear backoff).</summary>
    public static readonly TimeSpan RetryBackoff = TimeSpan.FromMinutes(30);

    /// <summary>How long to wait for /api/health before treating the PC as unreachable.</summary>
    public static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Notification body, e.g. "Road Trip: +3, −1 · Chill: +1, −0"; <c>null</c> when no playlist changed
    /// (in which case no notification is shown). Failed playlists are omitted; their status appears on the main screen.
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
/// Single automatic update pass (triggered by WorkManager): checks toggle and settings,
/// probes PC /api/health, and updates all playlists. PC offline triggers a quiet retry later.
/// Free of Android dependencies — tested on net10.0.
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
                // PC off or phone outside home network: no user-facing error; WorkManager will retry.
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
                // Notification is best-effort; updates have already been saved.
                System.Diagnostics.Debug.WriteLine($"Playlist auto-update: notification: {ex.Message}");
            }
        }

        return PlaylistAutoUpdateOutcome.Completed;
    }
}

/// <summary>
/// "Automatic playlist updates" section on the Settings screen: toggle (immediately saves and
/// schedules/cancels the background job) and timestamp of the last automatic run.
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
                    ? Sync.AutoUpdateEnabledMessage
                    : Sync.AutoUpdateDisabledMessage;
            }
            catch (Exception ex)
            {
                _state = previous;
                StatusMessage = Text.Format(Sync.AutoUpdateSettingFailed, ex.Message);
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(LastAutoUpdateText));
        }
    }

    /// <summary>E.g. "Last automatic update: 05.12.2026 03:12 — Updated 2/2 playlists: …".</summary>
    public string LastAutoUpdateText => _state.LastAutoUpdateUtc is { } at
        ? Text.Format(Sync.AutoUpdateLastRun, at.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)) +
          (string.IsNullOrWhiteSpace(_state.LastAutoUpdateSummary) ? string.Empty : $" — {_state.LastAutoUpdateSummary}")
        : Sync.AutoUpdateNeverRan;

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

    /// <summary>Loads settings each time the screen appears (the timestamp may have updated in background).</summary>
    public void Load()
    {
        try
        {
            _state = _store.Load();
        }
        catch (Exception ex)
        {
            StatusMessage = Text.Format(Sync.AutoUpdateSettingsLoadFailed, ex.Message);
        }

        OnPropertyChanged(nameof(AutoUpdateEnabled));
        OnPropertyChanged(nameof(LastAutoUpdateText));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

#if ANDROID
/// <summary>Schedule state backed by Preferences (also accessible inside processes started by WorkManager).</summary>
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
