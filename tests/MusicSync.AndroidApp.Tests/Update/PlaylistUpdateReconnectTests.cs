using System.Net;
using MusicSync.AndroidApp.Resources.Strings;
using MusicSync.AndroidApp.Services;
using static MusicSync.AndroidApp.Tests.Update.FakePlaylistServer;

namespace MusicSync.AndroidApp.Tests.Update;

/// <summary>Playlist updates when the connection to the PC is lost while waiting for it.</summary>
public sealed class PlaylistUpdateReconnectTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-reconnect-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakePlaylistServer _server = new();
    private readonly RecordingForeground _foreground = new();
    private readonly List<TimeSpan> _delays = [];
    private readonly SteppingTime _time = new();
    private readonly PlaylistUpdateService _service;
    private TimeSpan _requestDuration = TimeSpan.Zero;

    public PlaylistUpdateReconnectTests()
    {
        _service = new PlaylistUpdateService(
            _server,
            new JsonLibraryIndexStore(Path.Combine(_tempDir, "library-index.json")),
            new RecordingTrackLibrary(),
            new RecordingPlaylistFiles(),
            new PlaylistUpdateOptions { TempDirectory = _tempDir, JobPollInterval = TimeSpan.FromMilliseconds(1) },
            (delay, _) =>
            {
                _delays.Add(delay);
                _time.Elapsed += _requestDuration;
                return Task.CompletedTask;
            },
            _foreground,
            _time);
        _server.SetPlaylist(Url('A'), "Road Trip", Track("a1"), Track("a2"));
    }

    public static TheoryData<SyncApiErrorKind, HttpStatusCode?> TemporaryErrors => new()
    {
        { SyncApiErrorKind.NetworkError, null },
        { SyncApiErrorKind.ServerError, HttpStatusCode.InternalServerError },
        { SyncApiErrorKind.ServerError, HttpStatusCode.ServiceUnavailable }
    };

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(TemporaryErrors))]
    public async Task Connection_lost_while_waiting_for_the_job_does_not_fail_the_playlist(SyncApiErrorKind kind, HttpStatusCode? status)
    {
        Repeat(_server.StatusFaults, 3, kind, status);

        var result = await _service.AddPlaylistAsync(Url('A'));

        Assert.Equal((PlaylistUpdateOutcome.Updated, 2), (result.Outcome, result.DownloadedCount));
        Assert.Single(_server.CreatedJobs);
        Assert.Single(_server.DeletedJobs);
        Assert.Equal([1, 2, 4], _delays.Where(d => d >= TimeSpan.FromSeconds(1)).Select(d => (int)d.TotalSeconds));
        Assert.Contains(_foreground.Calls, call => call.Contains(Sync.ReconnectingToPc, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(TemporaryErrors))]
    public async Task Connection_lost_while_reading_the_playlist_does_not_fail_it(SyncApiErrorKind kind, HttpStatusCode? status)
    {
        Repeat(_server.SnapshotFaults, 2, kind, status);

        var result = await _service.AddPlaylistAsync(Url('A'));

        Assert.Equal(PlaylistUpdateOutcome.Updated, result.Outcome);
        Assert.Equal(3, _server.SnapshotRequests.Count);
    }

    [Theory]
    [InlineData(SyncApiErrorKind.Unauthorized, HttpStatusCode.Unauthorized, 1)]
    [InlineData(SyncApiErrorKind.InvalidResponse, HttpStatusCode.OK, 1)]
    [InlineData(SyncApiErrorKind.NotFound, HttpStatusCode.NotFound, 0)] // nothing left on the PC to delete
    public async Task Permanent_job_error_ends_at_once_and_deletes_the_job(SyncApiErrorKind kind, HttpStatusCode status, int deleted)
    {
        Repeat(_server.StatusFaults, 1, kind, status);

        var result = await _service.AddPlaylistAsync(Url('A'));

        Assert.Equal((PlaylistUpdateOutcome.Failed, "fault " + kind), (result.Outcome, result.Error));
        Assert.Equal(1, _server.StatusRequests);
        Assert.Empty(_delays);
        Assert.Equal(deleted, _server.DeletedJobs.Count);
    }

    [Theory]
    [InlineData(SyncApiErrorKind.Unauthorized, HttpStatusCode.Unauthorized)]
    [InlineData(SyncApiErrorKind.ServerError, HttpStatusCode.BadGateway)] // the PC says why spotDL failed
    public async Task Permanent_snapshot_error_ends_at_once(SyncApiErrorKind kind, HttpStatusCode status)
    {
        Repeat(_server.SnapshotFaults, 1, kind, status);

        var result = await _service.AddPlaylistAsync(Url('A'));

        Assert.Equal(PlaylistUpdateOutcome.Failed, result.Outcome);
        Assert.Single(_server.SnapshotRequests);
        Assert.Empty(_delays);
    }

    [Fact]
    public async Task Connection_lost_for_too_long_fails_the_playlist_and_tries_to_delete_the_job()
    {
        Repeat(_server.StatusFaults, 1000, SyncApiErrorKind.NetworkError, null);

        var result = await _service.AddPlaylistAsync(Url('A'));

        Assert.Equal(PlaylistUpdateOutcome.Failed, result.Outcome);
        Assert.InRange(_delays.Sum(d => d.TotalSeconds), 240, 300); // ReconnectTimeout: 5 minutes
        Assert.Single(_server.DeletedJobs);
    }

    [Fact]
    public async Task Time_spent_in_slow_failing_requests_counts_as_connection_loss()
    {
        _requestDuration = TimeSpan.FromMinutes(2); // HttpClient timeout of a request to an unreachable PC
        Repeat(_server.StatusFaults, 1000, SyncApiErrorKind.NetworkError, null);

        var result = await _service.AddPlaylistAsync(Url('A'));

        Assert.Equal(PlaylistUpdateOutcome.Failed, result.Outcome);
        Assert.Equal(4, _server.StatusRequests); // after 0, 2, 4 and 6 minutes
    }

    [Fact]
    public async Task With_the_PC_off_each_playlist_fails_soon()
    {
        _server.SetPlaylist(Url('B'), "Chill", Track("b1"));
        await _service.AddPlaylistAsync(Url('A'));
        await _service.AddPlaylistAsync(Url('B'));
        _delays.Clear();
        Repeat(_server.SnapshotFaults, 1000, SyncApiErrorKind.NetworkError, null);

        var results = await _service.UpdateAllAsync();

        Assert.All(results, r => Assert.Equal(PlaylistUpdateOutcome.Failed, r.Outcome));
        Assert.Equal(2, results.Count);
        Assert.True(_delays.Sum(d => d.TotalSeconds) <= 20, "at most 10 s per playlist");
    }

    [Fact]
    public async Task Creating_a_job_is_not_repeated_when_the_answer_was_lost()
    {
        _server.CreateFaults.Enqueue(Fault(SyncApiErrorKind.NetworkError));

        var result = await _service.AddPlaylistAsync(Url('A'));

        Assert.Equal(PlaylistUpdateOutcome.Failed, result.Outcome);
        Assert.Single(_server.CreatedJobs); // the one request the PC may have accepted
        Assert.Empty(_delays);
    }

    private sealed class SteppingTime : TimeProvider
    {
        public TimeSpan Elapsed { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Elapsed.Ticks;
    }

    private static void Repeat(Queue<Exception> faults, int times, SyncApiErrorKind kind, HttpStatusCode? status)
    {
        for (var i = 0; i < times; i++)
        {
            faults.Enqueue(Fault(kind, status));
        }
    }
}
