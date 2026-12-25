using MusicSync.AndroidApp.Services;
using static MusicSync.AndroidApp.Tests.Update.FakePlaylistServer;

namespace MusicSync.AndroidApp.Tests.Update;

/// <summary>An update stopped in the middle (Android's time limit) continues the same job on the PC at the next run.</summary>
public sealed class PlaylistJobContinuationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-continue-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakePlaylistServer _server = new();
    private readonly RecordingTrackLibrary _library = new();
    private readonly RecordingPlaylistFiles _playlistFiles = new();

    public PlaylistJobContinuationTests()
    {
        Directory.CreateDirectory(_tempDir);
        _server.SetPlaylist(Url('A'), "Road Trip", Track("a1"), Track("a2"), Track("a3"));
    }

    private string IndexPath => Path.Combine(_tempDir, "library-index.json");

    private string JobsPath => Path.Combine(_tempDir, "playlist-jobs.json");

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    [Fact]
    public async Task An_update_stopped_while_the_job_runs_continues_it_after_an_app_restart()
    {
        await StopWhileTheJobRunsAsync();
        Assert.Empty(_server.DeletedJobs);

        // A new service with new stores, like after an app restart.
        var result = await CreateService().AddPlaylistAsync(Url('A'));

        Assert.Equal((PlaylistUpdateOutcome.Updated, 3), (result.Outcome, result.DownloadedCount));
        Assert.Single(_server.CreatedJobs);
        Assert.Single(_server.DeletedJobs);
        Assert.Equal(3, (await LoadIndexAsync()).Tracks.Count);
        Assert.Null(new PlaylistJobStore(JobsPath).Find(Url('A')));
    }

    [Fact]
    public async Task An_update_stopped_during_the_transfers_keeps_the_saved_tracks_and_takes_only_the_rest()
    {
        using var stop = new CancellationTokenSource();
        _library.AfterSave = () =>
        {
            if (_library.Files.Count == 2)
            {
                stop.Cancel();
            }
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateService().AddPlaylistAsync(Url('A'), stop.Token));
        Assert.Equal([Id("a1"), Id("a2")], (await LoadIndexAsync()).Tracks.Keys.Order());
        _library.AfterSave = null;

        var result = await CreateService().AddPlaylistAsync(Url('A'));

        Assert.Equal(1, result.DownloadedCount);
        Assert.Equal(3, _server.Downloads.Count);
        Assert.Single(_server.CreatedJobs);
        Assert.Equal(3, (await LoadIndexAsync()).Tracks.Count);
    }

    [Fact]
    public async Task A_job_the_pc_no_longer_knows_is_ordered_again()
    {
        await StopWhileTheJobRunsAsync();
        _server.StatusFaults.Enqueue(Fault(SyncApiErrorKind.NotFound, System.Net.HttpStatusCode.NotFound));

        var result = await CreateService().AddPlaylistAsync(Url('A'));

        Assert.Equal((PlaylistUpdateOutcome.Updated, 3), (result.Outcome, result.DownloadedCount));
        Assert.Equal(2, _server.CreatedJobs.Count);
        Assert.Null(new PlaylistJobStore(JobsPath).Find(Url('A')));
    }

    [Fact]
    public async Task Tracks_added_to_the_playlist_since_then_are_ordered_in_a_second_job()
    {
        await StopWhileTheJobRunsAsync();
        _server.SetPlaylist(Url('A'), "Road Trip", Track("a1"), Track("a3"), Track("a4"));

        var result = await CreateService().AddPlaylistAsync(Url('A'));

        Assert.Equal(3, result.DownloadedCount);
        Assert.Equal([Id("a4")], _server.CreatedJobs[^1].TrackIds!);
        Assert.Equal(2, _server.CreatedJobs.Count);
        Assert.DoesNotContain("Artist a2 - Song a2.mp3", _library.Files.Keys);
    }

    [Fact]
    public async Task A_job_whose_tracks_are_no_longer_wanted_is_deleted_without_waiting_for_it()
    {
        await StopWhileTheJobRunsAsync();
        _server.SetPlaylist(Url('A'), "Road Trip", Track("b1"));
        var statusRequests = _server.StatusRequests;

        await CreateService().AddPlaylistAsync(Url('A'));

        // Two polls belong to the new job.
        Assert.Equal(statusRequests + 2, _server.StatusRequests);
        Assert.Equal(2, _server.DeletedJobs.Count);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task After_a_long_connection_loss_the_job_is_continued_only_if_the_pc_still_has_it(bool deleteFails, int expectedJobs)
    {
        for (var i = 0; i < 30; i++)
        {
            _server.StatusFaults.Enqueue(Fault(SyncApiErrorKind.NetworkError));
        }

        _server.DeleteFault = deleteFails ? Fault(SyncApiErrorKind.NetworkError) : null;
        Assert.Equal(PlaylistUpdateOutcome.Failed, (await CreateService().AddPlaylistAsync(Url('A'))).Outcome);
        _server.StatusFaults.Clear();
        _server.DeleteFault = null;

        var result = await CreateService().AddPlaylistAsync(Url('A'));

        Assert.Equal(3, result.DownloadedCount);
        Assert.Equal(expectedJobs, _server.CreatedJobs.Count);
    }

    [Fact]
    public async Task A_damaged_file_of_jobs_only_means_a_new_job()
    {
        await StopWhileTheJobRunsAsync();
        await File.WriteAllTextAsync(JobsPath, "{ damaged");

        var result = await CreateService().AddPlaylistAsync(Url('A'));

        Assert.Equal(3, result.DownloadedCount);
        Assert.Equal(2, _server.CreatedJobs.Count);
    }

    [Fact]
    public void Old_jobs_are_forgotten()
    {
        var store = new PlaylistJobStore(JobsPath);
        var old = new PendingPlaylistJob(Guid.NewGuid(), [Id("a1")], DateTimeOffset.UtcNow - PlaylistJobStore.MaxAge - TimeSpan.FromHours(1));
        var recent = old with { JobId = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow };
        store.Set(Url('A'), old);
        store.Set(Url('B'), recent);

        var loaded = new PlaylistJobStore(JobsPath);

        Assert.Null(loaded.Find(Url('A')));
        Assert.Equal(recent.JobId, loaded.Find(Url('B'))!.JobId);
        Assert.DoesNotContain(old.JobId.ToString(), File.ReadAllText(JobsPath), StringComparison.Ordinal);
    }

    /// <summary>Cancels the update while it waits for the job, like WorkManager when the time is up.</summary>
    private async Task StopWhileTheJobRunsAsync()
    {
        using var stop = new CancellationTokenSource();
        var service = CreateService((_, token) =>
        {
            if (_server.CreatedJobs.Count > 0)
            {
                stop.Cancel();
            }

            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.AddPlaylistAsync(Url('A'), stop.Token));
        Assert.Single(_server.CreatedJobs);
        Assert.Empty(_library.Files);
    }

    private PlaylistUpdateService CreateService(Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        new(
            _server,
            new JsonLibraryIndexStore(IndexPath),
            _library,
            _playlistFiles,
            new PlaylistUpdateOptions { TempDirectory = Path.Combine(_tempDir, "temp") },
            delay ?? ((_, _) => Task.CompletedTask),
            jobStore: new PlaylistJobStore(JobsPath));

    private Task<LibraryIndex> LoadIndexAsync() => new JsonLibraryIndexStore(IndexPath).LoadAsync();
}
