using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Tests.Update;
using MusicSync.AndroidApp.ViewModels;
using MusicSync.Shared;
using static MusicSync.AndroidApp.Tests.Update.FakePlaylistServer;

namespace MusicSync.AndroidApp.Tests.Schedule;

/// <summary>
/// Automatyczna aktualizacja playlist (MS-29): przebieg zadania w tle z prawdziwą <see cref="PlaylistUpdateService"/>,
/// udawanym PC i prawdziwym <see cref="JsonLibraryIndexStore"/> w folderze tymczasowym.
/// </summary>
public sealed class PlaylistAutoUpdateTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 3, 0, 0, TimeSpan.Zero);

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-schedule-tests-" + Guid.NewGuid().ToString("N"));
    private readonly HealthSwitchingServer _server = new();
    private readonly RecordingPlaylistFiles _playlistFiles = new();
    private readonly MemoryScheduleStore _schedule = new();
    private readonly RecordingNotifier _notifier = new();
    private readonly JsonLibraryIndexStore _store;
    private readonly PlaylistUpdateService _updates;
    private SettingsValues _settings = new("http://192.168.1.10:5000", " phone-key ");

    public PlaylistAutoUpdateTests()
    {
        _store = new JsonLibraryIndexStore(Path.Combine(_tempDir, "library-index.json"));
        _updates = new PlaylistUpdateService(
            _server,
            _store,
            new RecordingTrackLibrary(),
            _playlistFiles,
            new PlaylistUpdateOptions { TempDirectory = Path.Combine(_tempDir, "tmp") },
            (_, _) => Task.CompletedTask);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private PlaylistAutoUpdateRunner CreateRunner(TimeSpan? healthTimeout = null) =>
        new(new FixedSettings(() => _settings), _server, _updates, _schedule, _notifier, new FixedTime(Now), healthTimeout);

    private async Task<string> AddPlaylistAsync(char c, string name, params PlaylistTrackDto[] tracks)
    {
        var url = Url(c);
        _server.Inner.SetPlaylist(url, name, tracks);
        await _updates.AddPlaylistAsync(url);
        return url;
    }

    [Fact]
    public async Task Changed_playlists_are_updated_and_reported_in_one_notification()
    {
        var road = await AddPlaylistAsync('R', "Road Trip", Track("r1"), Track("r2"));
        var chill = await AddPlaylistAsync('C', "Chill", Track("c1"));
        _server.Inner.SetPlaylist(road, "Road Trip", Track("r2"), Track("r3"), Track("r4"), Track("r5"));
        _server.Inner.SetPlaylist(chill, "Chill", Track("c1"));

        var outcome = await CreateRunner().RunAsync();

        Assert.Equal(PlaylistAutoUpdateOutcome.Completed, outcome);
        var (title, text) = Assert.Single(_notifier.Notifications);
        Assert.Equal(PlaylistSchedule.NotificationTitle, title);
        Assert.Equal("Road Trip: +3, −1", text);
        Assert.Equal(("http://192.168.1.10:5000", "phone-key"), _server.Configured);
        Assert.Equal(Now, _schedule.State.LastAutoUpdateUtc);
        Assert.Contains("Zaktualizowano 2/2", _schedule.State.LastAutoUpdateSummary, StringComparison.Ordinal);
        Assert.Contains("r5", string.Join('|', (await _store.LoadAsync()).FindPlaylistByUrl(road)!.TrackIds), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_changed_means_no_notification_but_the_date_is_recorded()
    {
        await AddPlaylistAsync('R', "Road Trip", Track("r1"));

        var outcome = await CreateRunner().RunAsync();

        Assert.Equal(PlaylistAutoUpdateOutcome.Completed, outcome);
        Assert.Empty(_notifier.Notifications);
        Assert.Equal(Now, _schedule.State.LastAutoUpdateUtc);
    }

    [Fact]
    public async Task PC_that_does_not_answer_health_is_a_quiet_retry_without_touching_playlists()
    {
        await AddPlaylistAsync('R', "Road Trip", Track("r1"));
        var snapshotsBefore = _server.Inner.SnapshotRequests.Count;
        _server.HealthFailure = new HttpRequestException("No route to host");

        var outcome = await CreateRunner().RunAsync();

        Assert.Equal(PlaylistAutoUpdateOutcome.PcUnavailable, outcome);
        Assert.Equal(snapshotsBefore, _server.Inner.SnapshotRequests.Count);
        Assert.Empty(_notifier.Notifications);
        Assert.Null(_schedule.State.LastAutoUpdateUtc);
        Assert.DoesNotContain(_updates.LastResults, r => r.Outcome == PlaylistUpdateOutcome.Failed);
    }

    [Fact]
    public async Task Health_that_hangs_is_cut_off_and_treated_as_PC_unavailable()
    {
        await AddPlaylistAsync('R', "Road Trip", Track("r1"));
        _server.HangHealth = true;

        var run = CreateRunner(TimeSpan.FromMilliseconds(50)).RunAsync();
        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10)));

        // Bez limitu czasu zadanie w tle wisiałoby, aż system je zabije — test ma wtedy paść, a nie wisieć.
        Assert.Same(run, finished);
        Assert.Equal(PlaylistAutoUpdateOutcome.PcUnavailable, await run);
    }

    [Fact]
    public async Task Disabled_switch_does_nothing()
    {
        await AddPlaylistAsync('R', "Road Trip", Track("r1"));
        _schedule.State = _schedule.State with { AutoUpdateEnabled = false };
        var snapshotsBefore = _server.Inner.SnapshotRequests.Count;

        var outcome = await CreateRunner().RunAsync();

        Assert.Equal(PlaylistAutoUpdateOutcome.Disabled, outcome);
        Assert.Equal(0, _server.HealthCalls);
        Assert.Equal(snapshotsBefore, _server.Inner.SnapshotRequests.Count);
    }

    [Theory]
    [InlineData("", "key")]
    [InlineData("http://192.168.1.10:5000", "")]
    [InlineData("nie-adres", "key")]
    public async Task Missing_settings_end_quietly_without_contacting_the_PC(string serverUrl, string apiKey)
    {
        _settings = new SettingsValues(serverUrl, apiKey);

        var outcome = await CreateRunner().RunAsync();

        Assert.Equal(PlaylistAutoUpdateOutcome.NotConfigured, outcome);
        Assert.Equal(0, _server.HealthCalls);
        Assert.Null(_server.Configured);
    }

    [Fact]
    public async Task Cancellation_by_the_system_is_not_reported_as_PC_unavailable()
    {
        _server.HangHealth = true;
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateRunner(TimeSpan.FromSeconds(30)).RunAsync(cts.Token));
    }

    [Fact]
    public async Task Failing_notification_does_not_fail_the_run()
    {
        var road = await AddPlaylistAsync('R', "Road Trip", Track("r1"));
        _server.Inner.SetPlaylist(road, "Road Trip", Track("r1"), Track("r2"));
        _notifier.Fail = true;

        var outcome = await CreateRunner().RunAsync();

        Assert.Equal(PlaylistAutoUpdateOutcome.Completed, outcome);
        Assert.Equal(Now, _schedule.State.LastAutoUpdateUtc);
    }

    [Fact]
    public void DescribeChanges_skips_failed_and_unchanged_playlists()
    {
        PlaylistUpdateResult[] results =
        [
            new("u1", "Road Trip", PlaylistUpdateOutcome.Updated, AddedCount: 3, RemovedCount: 1),
            new("u2", "Chill", PlaylistUpdateOutcome.Unchanged),
            new("u3", "Rock", PlaylistUpdateOutcome.Failed, AddedCount: 2, Error: "PC"),
            new("u4", "Jazz", PlaylistUpdateOutcome.PartiallyUpdated, AddedCount: 0, RemovedCount: 2),
        ];

        Assert.Equal("Road Trip: +3, −1 · Jazz: +0, −2", PlaylistSchedule.DescribeChanges(results));
        Assert.Null(PlaylistSchedule.DescribeChanges([results[1], results[2]]));
    }

    [Fact]
    public void Schedule_follows_the_owner_answer_once_a_day()
    {
        Assert.Equal(TimeSpan.FromDays(1), PlaylistSchedule.Interval);
        Assert.True(new PlaylistScheduleState().AutoUpdateEnabled);
    }

    /// <summary>Udawany PC z przełączanym /api/health; reszta wywołań idzie do <see cref="FakePlaylistServer"/>.</summary>
    private sealed class HealthSwitchingServer : ISyncApiClient
    {
        public FakePlaylistServer Inner { get; } = new();

        public Exception? HealthFailure { get; set; }

        public bool HangHealth { get; set; }

        public int HealthCalls { get; private set; }

        public (string BaseUrl, string ApiKey)? Configured { get; private set; }

        public void Configure(string baseUrl, string apiKey) => Configured = (baseUrl, apiKey);

        public async Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default)
        {
            HealthCalls++;
            if (HangHealth)
            {
                // Długo, ale skończenie — żeby zepsuty limit czasu nie zostawił wiszącego procesu testów.
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                throw new TimeoutException("PC nie odpowiedział");
            }

            if (HealthFailure is { } failure)
            {
                throw failure;
            }

            return await Inner.GetHealthAsync(cancellationToken);
        }

        public Task<PlaylistSnapshotPoll> GetPlaylistSnapshotAsync(string playlistUrl, CancellationToken cancellationToken = default) =>
            Inner.GetPlaylistSnapshotAsync(playlistUrl, cancellationToken);

        public Task<Guid> CreateJobAsync(CreateJobRequest request, CancellationToken cancellationToken = default) =>
            Inner.CreateJobAsync(request, cancellationToken);

        public Task<JobStatusResponse> GetJobStatusAsync(Guid jobId, CancellationToken cancellationToken = default) =>
            Inner.GetJobStatusAsync(jobId, cancellationToken);

        public Task DeleteJobAsync(Guid jobId, CancellationToken cancellationToken = default) =>
            Inner.DeleteJobAsync(jobId, cancellationToken);

        public Task<string> UpdateToolsAsync(CancellationToken cancellationToken = default) =>
            Inner.UpdateToolsAsync(cancellationToken);

        public Task<string> DownloadFileAsync(Guid jobId, string fileName, Stream destination, string? expectedSha256 = null,
            IProgress<long>? bytesDownloadedProgress = null, CancellationToken cancellationToken = default) =>
            Inner.DownloadFileAsync(jobId, fileName, destination, expectedSha256, bytesDownloadedProgress, cancellationToken);
    }

    private sealed class FixedSettings(Func<SettingsValues> values) : ISettingsStore
    {
        public Task<SettingsValues> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(values());

        public Task SaveAsync(SettingsValues values, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

/// <summary>Stan harmonogramu w pamięci (na telefonie: Preferences).</summary>
internal sealed class MemoryScheduleStore : IPlaylistScheduleStore
{
    public PlaylistScheduleState State { get; set; } = new();

    public int Saves { get; private set; }

    public bool FailSave { get; set; }

    public PlaylistScheduleState Load() => State;

    public void Save(PlaylistScheduleState state)
    {
        if (FailSave)
        {
            throw new IOException("Preferences niedostępne");
        }

        Saves++;
        State = state;
    }
}

internal sealed class RecordingNotifier : IPlaylistChangeNotifier
{
    public List<(string Title, string Text)> Notifications { get; } = [];

    public bool Fail { get; set; }

    public void NotifyChanges(string title, string text)
    {
        if (Fail)
        {
            throw new InvalidOperationException("Brak uprawnienia POST_NOTIFICATIONS");
        }

        Notifications.Add((title, text));
    }
}
