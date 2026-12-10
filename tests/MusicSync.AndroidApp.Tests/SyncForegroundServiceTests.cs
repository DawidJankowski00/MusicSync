using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Tests.Localization;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests;

public sealed class SyncForegroundServiceTests : IDisposable
{
    private const string PlaylistUrl = "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-fgs-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeApiClient _client = new();
    private readonly FakeLibrary _library = new();

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void Format_returns_null_when_no_active_jobs()
    {
        Assert.Null(SyncNotificationFormatter.Format([]));

        var finished = new[]
        {
            Snapshot(SyncJobPhase.Completed, total: 3, saved: 3, lastMessage: "Gotowe"),
            Snapshot(SyncJobPhase.Failed, total: 2, failed: 1, lastMessage: "Błąd")
        };

        Assert.Null(SyncNotificationFormatter.Format(finished));
    }

    [Fact]
    public void Format_returns_indeterminate_state_when_total_files_is_zero()
    {
        var state = SyncNotificationFormatter.Format(
            [Snapshot(SyncJobPhase.Processing, total: 0, lastMessage: "Pobieranie listy utworów...")]);

        Assert.NotNull(state);
        Assert.True(state.IsIndeterminate);
        Assert.Equal(0, state.Progress);
        Assert.Equal(0, state.MaxProgress);
        Assert.Equal("Pobieranie listy utworów...", state.Text);
    }

    [Fact]
    public void Format_returns_determinate_progress_for_single_active_job()
    {
        var state = SyncNotificationFormatter.Format(
            [Snapshot(SyncJobPhase.Transferring, total: 4, saved: 1, skipped: 1, failed: 0, lastMessage: "Zapis...")]);

        Assert.NotNull(state);
        Assert.False(state.IsIndeterminate);
        Assert.Equal(2, state.Progress);
        Assert.Equal(4, state.MaxProgress);
        Assert.Contains("2/4", state.Text);
    }

    [Fact]
    public void Format_aggregates_progress_across_multiple_active_jobs()
    {
        var state = SyncNotificationFormatter.Format(
        [
            Snapshot(SyncJobPhase.Processing, total: 3, saved: 1, lastMessage: "A"),
            Snapshot(SyncJobPhase.Transferring, total: 5, saved: 2, skipped: 1, lastMessage: "B"),
            Snapshot(SyncJobPhase.Completed, total: 10, saved: 10, lastMessage: "C")
        ]);

        Assert.NotNull(state);
        Assert.Contains("2 active jobs", state.Title);
        Assert.False(state.IsIndeterminate);
        Assert.Equal(4, state.Progress);
        Assert.Equal(8, state.MaxProgress);
        Assert.Contains("4/8", state.Text);

        using (new UiCultureScope("pl-PL"))
        {
            var plState = SyncNotificationFormatter.Format(
            [
                Snapshot(SyncJobPhase.Processing, total: 3, saved: 1, lastMessage: "A"),
                Snapshot(SyncJobPhase.Transferring, total: 5, saved: 2, skipped: 1, lastMessage: "B")
            ]);
            Assert.NotNull(plState);
            Assert.Contains("2 aktywne zadania", plState.Title);
            Assert.Contains("Pobrano 4/8 utworów", plState.Text);
        }
    }

    [Fact]
    public async Task Orchestrator_starts_updates_and_stops_foreground_service_around_job_lifecycle()
    {
        var spy = new SpyForegroundService();
        var orchestrator = CreateOrchestrator(spy);

        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Road Trip");
        Assert.Single(spy.StartedStates);
        Assert.True(spy.StartedStates[0].IsIndeterminate);
        Assert.Equal(0, spy.StopCalls);

        // Repeated identical state (same status message, total=0) is deduplicated without an extra StartOrUpdate.
        _client.EnqueueStatus(new JobStatusResponse(job.JobId, JobStatus.Running, 0, 0, "Submitted job to PC server.", []));
        await orchestrator.PollOnceAsync();
        Assert.Single(spy.StartedStates);

        _client.EnqueueStatus(new JobStatusResponse(
            job.JobId,
            JobStatus.Completed,
            2,
            2,
            "done",
            [Track("A.mp3", "one"), Track("B.mp3", "two")]));

        await orchestrator.PollOnceAsync();

        Assert.Contains(spy.StartedStates, s => !s.IsIndeterminate && s.MaxProgress == 2 && s.Progress == 0);
        Assert.Contains(spy.StartedStates, s => !s.IsIndeterminate && s.MaxProgress == 2 && s.Progress == 1);
        Assert.Equal(1, spy.StopCalls);
    }

    [Fact]
    public async Task Orchestrator_keeps_foreground_service_alive_until_last_concurrent_job_finishes()
    {
        var spy = new SpyForegroundService();
        var orchestrator = CreateOrchestrator(spy);

        var job1Id = Guid.NewGuid();
        var job2Id = Guid.NewGuid();
        _client.NextJobId = job1Id;
        await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "A");
        _client.NextJobId = job2Id;
        await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "B");

        _client.EnqueueStatus(new JobStatusResponse(job1Id, JobStatus.Completed, 1, 1, "done-1", [Track("A.mp3", "a")]));
        _client.EnqueueStatus(new JobStatusResponse(job2Id, JobStatus.Running, 2, 1, "running-2", []));

        await orchestrator.PollOnceAsync();
        Assert.Equal(0, spy.StopCalls);

        _client.EnqueueStatus(new JobStatusResponse(job2Id, JobStatus.Completed, 2, 2, "done-2", [Track("B.mp3", "b"), Track("C.mp3", "c")]));
        await orchestrator.PollOnceAsync();
        Assert.Equal(1, spy.StopCalls);
    }

    [Fact]
    public async Task Orchestrator_continues_syncing_even_if_foreground_service_throws()
    {
        var failingSpy = new SpyForegroundService { ThrowOnCalls = true };
        var orchestrator = CreateOrchestrator(failingSpy);

        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Safe");
        _client.EnqueueStatus(new JobStatusResponse(
            job.JobId,
            JobStatus.Completed,
            1,
            1,
            "done",
            [Track("Only.mp3", "audio")]));

        await orchestrator.PollOnceAsync();

        var snapshot = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Completed, snapshot.Phase);
        Assert.Equal(1, snapshot.SavedFiles);
        Assert.Single(_library.Saved);
        Assert.True(failingSpy.StartCalls >= 1);
        Assert.Equal(1, failingSpy.StopCalls);
    }

    private SyncOrchestrator CreateOrchestrator(ISyncForegroundService foregroundService) =>
        new(_client, _library, new SyncOrchestratorOptions { TempDirectory = _tempDir }, foregroundService: foregroundService);

    private static SyncJobSnapshot Snapshot(
        SyncJobPhase phase,
        int total = 0,
        int ready = 0,
        int saved = 0,
        int skipped = 0,
        int failed = 0,
        string lastMessage = "") =>
        new(
            Guid.NewGuid(),
            PlaylistUrl,
            DownloadEngine.SpotDl,
            "Folder",
            phase,
            JobStatus.Running,
            total,
            ready,
            saved,
            skipped,
            failed,
            lastMessage);

    private TrackFileDto Track(string name, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        _client.FileContents[name] = (bytes, sha);
        return new TrackFileDto(name, bytes.LongLength, sha);
    }

    private sealed class SpyForegroundService : ISyncForegroundService
    {
        public bool ThrowOnCalls { get; init; }
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public List<SyncNotificationState> StartedStates { get; } = [];

        public void StartOrUpdate(SyncNotificationState state)
        {
            StartCalls++;
            StartedStates.Add(state);
            if (ThrowOnCalls)
            {
                throw new InvalidOperationException("Simulated OEM foreground restriction.");
            }
        }

        public void Stop()
        {
            StopCalls++;
            if (ThrowOnCalls)
            {
                throw new InvalidOperationException("Simulated stop failure.");
            }
        }
    }

    private sealed class FakeApiClient : ISyncApiClient
    {
        public Guid NextJobId { get; set; } = Guid.NewGuid();
        private readonly ConcurrentDictionary<Guid, ConcurrentQueue<JobStatusResponse>> _statuses = new();
        public Dictionary<string, (byte[] Bytes, string Sha256)> FileContents { get; } = [];

        public void EnqueueStatus(JobStatusResponse status) =>
            _statuses.GetOrAdd(status.JobId, _ => new ConcurrentQueue<JobStatusResponse>()).Enqueue(status);

        public void Configure(string baseUrl, string apiKey)
        {
        }

        public Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new HealthResponse("1.0.0", true, false));

        public Task<Guid> CreateJobAsync(CreateJobRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(NextJobId);

        public Task<JobStatusResponse> GetJobStatusAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            if (_statuses.TryGetValue(jobId, out var queue) && queue.TryDequeue(out var status))
            {
                return Task.FromResult(status);
            }

            return Task.FromResult(new JobStatusResponse(jobId, JobStatus.Running, 0, 0, "running", []));
        }

        public Task DeleteJobAsync(Guid jobId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<string> UpdateToolsAsync(CancellationToken cancellationToken = default) => Task.FromResult("OK");

        public async Task<string> DownloadFileAsync(
            Guid jobId,
            string fileName,
            Stream destination,
            string? expectedSha256 = null,
            IProgress<long>? bytesDownloadedProgress = null,
            CancellationToken cancellationToken = default)
        {
            var (bytes, sha) = FileContents[fileName];
            await destination.WriteAsync(bytes, cancellationToken);
            return sha;
        }
    }

    private sealed class FakeLibrary : ITrackLibrary
    {
        public List<string> Saved { get; } = [];

        public Task<bool> ContainsAsync(string? folderName, string fileName, long sizeBytes, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> SaveAsync(Stream content, string? folderName, string fileName, string mimeType, CancellationToken cancellationToken = default)
        {
            Saved.Add(fileName);
            return Task.FromResult(true);
        }
    }
}
