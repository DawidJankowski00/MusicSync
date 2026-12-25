using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Tests.Localization;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests;

/// <summary>A job ends when the PC rejects the key, is polled less often without a connection, and can be cancelled.</summary>
public sealed class SyncOrchestratorCancelTests : IDisposable
{
    private const string AlbumUrl = "https://open.spotify.com/album/6XrnWzz8pX8GdbAyceGoQC";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-cancel-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakePc _pc = new();
    private readonly CountingLibrary _library = new();
    private readonly RecordingForeground _foreground = new();

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("en-US", "The PC server does not accept the access key.")]
    [InlineData("pl-PL", "Serwer PC nie przyjmuje klucza dostępu.")]
    public async Task A_rejected_key_ends_the_job_after_one_poll(string culture, string expected)
    {
        using var language = new UiCultureScope(culture);
        _pc.OnStatus = _ => throw new SyncApiException(SyncApiErrorKind.Unauthorized, "401");
        var orchestrator = Create();
        await orchestrator.StartJobAsync(AlbumUrl, DownloadEngine.SpotDl, null);

        await orchestrator.EnsurePolling().WaitAsync(Timeout);

        var job = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Failed, job.Phase);
        Assert.StartsWith(expected, job.LastMessage, StringComparison.Ordinal);
        Assert.Equal(1, _pc.StatusCalls);
        Assert.False(orchestrator.HasActiveJobs);
        Assert.False(_foreground.Active);
    }

    [Fact]
    public async Task Pauses_grow_while_the_pc_is_silent_and_go_back_to_normal_after_an_answer()
    {
        // Seven failures, one answer, one failure, then the end.
        _pc.OnStatus = call => call switch
        {
            <= 7 or 9 => throw new SyncApiException(SyncApiErrorKind.NetworkError, "offline"),
            8 => _pc.Status(JobStatus.Running),
            _ => _pc.Status(JobStatus.Failed)
        };
        var delays = new List<double>();
        var orchestrator = Create((delay, _) =>
        {
            delays.Add(delay.TotalSeconds);
            return Task.CompletedTask;
        });
        await orchestrator.StartJobAsync(AlbumUrl, DownloadEngine.SpotDl, null);

        await orchestrator.EnsurePolling().WaitAsync(Timeout);

        Assert.Equal([5, 10, 20, 40, 60, 60, 60, 2.5, 5], delays);
    }

    [Fact]
    public async Task A_long_pause_ends_when_the_screen_asks_for_polling_again()
    {
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pc.OnStatus = call => call == 1 ? throw new SyncApiException(SyncApiErrorKind.NetworkError, "offline") : _pc.Status(JobStatus.Failed);
        var orchestrator = Create((_, token) =>
        {
            paused.TrySetResult();
            return Task.Delay(System.Threading.Timeout.Infinite, token);
        });
        await orchestrator.StartJobAsync(AlbumUrl, DownloadEngine.SpotDl, null);
        var loop = orchestrator.EnsurePolling();
        await paused.Task.WaitAsync(Timeout);

        _ = orchestrator.EnsurePolling();

        await loop.WaitAsync(Timeout);
        Assert.Equal(2, _pc.StatusCalls);
    }

    [Fact]
    public async Task Cancelling_a_waiting_job_deletes_it_on_the_pc_and_releases_the_notification()
    {
        var orchestrator = Create();
        var job = await orchestrator.StartJobAsync(AlbumUrl, DownloadEngine.SpotDl, null);
        await orchestrator.PollOnceAsync();
        Assert.True(_foreground.Active);

        await orchestrator.CancelJobAsync(job.JobId).WaitAsync(Timeout);
        await orchestrator.PollOnceAsync();

        var ended = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Cancelled, ended.Phase);
        Assert.Equal("Cancelled. Tracks already saved stay on the phone.", ended.LastMessage);
        Assert.Equal([job.JobId], _pc.Deleted);
        Assert.Equal(1, _pc.StatusCalls);
        Assert.False(orchestrator.HasActiveJobs);
        Assert.False(_foreground.Active);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelling_with_the_pc_off_ends_the_job_on_the_phone_and_says_so(bool deleteHangs)
    {
        _pc.OnStatus = _ => throw new SyncApiException(SyncApiErrorKind.NetworkError, "offline");
        _pc.OnDelete = async token =>
        {
            if (deleteHangs)
            {
                await Task.Delay(System.Threading.Timeout.Infinite, token);
            }

            throw new SyncApiException(SyncApiErrorKind.NetworkError, "offline");
        };
        var orchestrator = Create();
        var job = await orchestrator.StartJobAsync(AlbumUrl, DownloadEngine.SpotDl, null);
        await orchestrator.PollOnceAsync();

        var cancel = orchestrator.CancelJobAsync(job.JobId);
        Assert.False(orchestrator.HasActiveJobs);
        await cancel.WaitAsync(Timeout);

        var ended = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Cancelled, ended.Phase);
        Assert.Contains("The PC could not be told", ended.LastMessage, StringComparison.Ordinal);
        Assert.False(_foreground.Active);
    }

    [Fact]
    public async Task Cancelling_during_a_transfer_stops_it_and_keeps_the_other_job_running()
    {
        var transferring = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pc.OnStatus = _ => _pc.Status(JobStatus.Completed, "A - 1.mp3", "B - 2.mp3");
        _pc.OnDownload = async token =>
        {
            transferring.TrySetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, token);
        };
        var orchestrator = Create();
        var job = await orchestrator.StartJobAsync(AlbumUrl, DownloadEngine.SpotDl, null);
        var loop = orchestrator.EnsurePolling();
        await transferring.Task.WaitAsync(Timeout);

        await orchestrator.CancelJobAsync(job.JobId).WaitAsync(Timeout);
        await loop.WaitAsync(Timeout);

        Assert.Equal(SyncJobPhase.Cancelled, Assert.Single(orchestrator.Jobs).Phase);
        Assert.Equal(1, _pc.Downloads);
        Assert.Equal(0, _library.Saved);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempDir));

        // The loop is free for the next job.
        _pc.OnDownload = _ => Task.CompletedTask;
        await orchestrator.StartJobAsync(AlbumUrl, DownloadEngine.SpotDl, null);
        await orchestrator.EnsurePolling().WaitAsync(Timeout);
        Assert.Equal(SyncJobPhase.Completed, orchestrator.Jobs[0].Phase);
        Assert.Equal(2, _library.Saved);
    }

    [Fact]
    public async Task An_answer_that_arrives_after_the_cancel_does_not_bring_the_job_back()
    {
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pc.BeforeStatus = () =>
        {
            asked.TrySetResult();
            return answer.Task;
        };
        var orchestrator = Create();
        var job = await orchestrator.StartJobAsync(AlbumUrl, DownloadEngine.SpotDl, null);
        var poll = orchestrator.PollOnceAsync();
        await asked.Task.WaitAsync(Timeout);

        await orchestrator.CancelJobAsync(job.JobId);
        answer.SetResult();
        await poll.WaitAsync(Timeout);

        var ended = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Cancelled, ended.Phase);
        Assert.Equal("Cancelled. Tracks already saved stay on the phone.", ended.LastMessage);
        Assert.False(_foreground.Active);
    }

    [Fact]
    public async Task Cancelling_a_finished_job_changes_nothing()
    {
        _pc.OnStatus = _ => _pc.Status(JobStatus.Failed);
        var orchestrator = Create();
        var job = await orchestrator.StartJobAsync(AlbumUrl, DownloadEngine.SpotDl, null);
        await orchestrator.PollOnceAsync();
        var before = Assert.Single(orchestrator.Jobs);
        var deleted = _pc.Deleted.Count;

        await orchestrator.CancelJobAsync(job.JobId);

        Assert.Equal(before, Assert.Single(orchestrator.Jobs));
        Assert.Equal(deleted, _pc.Deleted.Count);
    }

    private SyncOrchestrator Create(Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        new(
            _pc,
            _library,
            new SyncOrchestratorOptions { TempDirectory = _tempDir, CancelTimeout = TimeSpan.FromMilliseconds(200) },
            delay ?? ((_, _) => Task.CompletedTask),
            _foreground);

    private sealed class RecordingForeground : ISyncForegroundService
    {
        public bool Active { get; private set; }

        public void StartOrUpdate(SyncNotificationState state) => Active = true;

        public void Stop() => Active = false;
    }

    private sealed class CountingLibrary : ITrackLibrary
    {
        public int Saved { get; private set; }

        public Task<bool> ContainsAsync(string? folderName, string fileName, long sizeBytes, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> SaveAsync(Stream content, string? folderName, string fileName, string mimeType, CancellationToken cancellationToken = default)
        {
            Saved++;
            return Task.FromResult(true);
        }
    }

    private sealed class FakePc : ISyncApiClient
    {
        private Guid _asked;

        public Func<Task>? BeforeStatus { get; set; }
        public Func<int, JobStatusResponse>? OnStatus { get; set; }
        public Func<CancellationToken, Task>? OnDelete { get; set; }
        public Func<CancellationToken, Task>? OnDownload { get; set; }
        public int StatusCalls { get; private set; }
        public int Downloads { get; private set; }
        public List<Guid> Deleted { get; } = [];

        public JobStatusResponse Status(JobStatus status, params string[] files) =>
            new(_asked, status, files.Length, files.Length, "message", [.. files.Select(name => new TrackFileDto(name, 1, "sha"))]);

        public void Configure(string baseUrl, string apiKey)
        {
        }

        public Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Guid> CreateJobAsync(CreateJobRequest request, CancellationToken cancellationToken = default) => Task.FromResult(Guid.NewGuid());

        public async Task<JobStatusResponse> GetJobStatusAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            await (BeforeStatus?.Invoke() ?? Task.CompletedTask);
            _asked = jobId;
            StatusCalls++;
            return OnStatus?.Invoke(StatusCalls) ?? Status(JobStatus.Running);
        }

        public Task DeleteJobAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            Deleted.Add(jobId);
            return OnDelete?.Invoke(cancellationToken) ?? Task.CompletedTask;
        }

        public Task<string> UpdateToolsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task<string> DownloadFileAsync(
            Guid jobId,
            string fileName,
            Stream destination,
            string? expectedSha256 = null,
            IProgress<long>? bytesDownloadedProgress = null,
            CancellationToken cancellationToken = default)
        {
            Downloads++;
            await (OnDownload?.Invoke(cancellationToken) ?? Task.CompletedTask);
            return "sha";
        }
    }
}
