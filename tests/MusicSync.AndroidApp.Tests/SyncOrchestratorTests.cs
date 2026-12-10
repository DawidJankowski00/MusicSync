using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Tests.Localization;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests;

public sealed class SyncOrchestratorTests : IDisposable
{
    private const string PlaylistUrl = "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-orchestrator-tests-" + Guid.NewGuid().ToString("N"));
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
    public async Task StartJob_creates_an_mp3_job_on_the_server_and_lists_it_as_processing()
    {
        var orchestrator = CreateOrchestrator();

        var job = await orchestrator.StartJobAsync($"  {PlaylistUrl} ", DownloadEngine.SpotifyDirect, "  Road Trip ");

        var request = Assert.Single(_client.CreatedJobs);
        Assert.Equal(new CreateJobRequest(PlaylistUrl, DownloadEngine.SpotifyDirect, "mp3", "Road Trip"), request);
        Assert.Equal(_client.NextJobId, job.JobId);
        Assert.Equal(SyncJobPhase.Processing, job.Phase);
        Assert.True(orchestrator.HasActiveJobs);
        Assert.Equal(job, Assert.Single(orchestrator.Jobs));
    }

    [Fact]
    public async Task Empty_folder_name_is_sent_as_null()
    {
        var orchestrator = CreateOrchestrator();

        await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "   ");

        Assert.Null(Assert.Single(_client.CreatedJobs).FolderName);
    }

    [Fact]
    public async Task Running_job_reports_server_progress_and_downloads_nothing_even_if_files_are_listed()
    {
        var orchestrator = CreateOrchestrator();
        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Mix");
        _client.Statuses.Enqueue(Status(job.JobId, JobStatus.Running, total: 3, ready: 1, "Downloaded \"A - 1\"", File("A - 1.mp3", "one")));

        await orchestrator.PollOnceAsync();

        var snapshot = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Processing, snapshot.Phase);
        Assert.Equal(JobStatus.Running, snapshot.ServerStatus);
        Assert.Equal(3, snapshot.TotalFiles);
        Assert.Equal(1, snapshot.ReadyFiles);
        Assert.Equal("Downloaded \"A - 1\"", snapshot.LastMessage);
        Assert.Equal(1.0 / 6, snapshot.Progress, precision: 6);
        Assert.Empty(_client.Downloads);
        Assert.Empty(_library.Saved);
    }

    [Fact]
    public async Task Completed_job_downloads_every_file_into_the_library_folder_and_finishes()
    {
        var orchestrator = CreateOrchestrator();
        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Road Trip");
        _client.Statuses.Enqueue(Status(
            job.JobId,
            JobStatus.Completed,
            total: 3,
            ready: 3,
            "done",
            File("Axemo - Touch Me.mp3", "track-1"),
            File("PUMPSOUND - ROSES.mp3", "track-2"),
            File("pinkinthecup - Call Me Baby.mp3", "track-3")));

        await orchestrator.PollOnceAsync();

        Assert.Equal(["Axemo - Touch Me.mp3", "PUMPSOUND - ROSES.mp3", "pinkinthecup - Call Me Baby.mp3"], _client.Downloads.Select(d => d.FileName));
        Assert.All(_client.Downloads, d => Assert.Equal(_client.FileContents[d.FileName].Sha256, d.ExpectedSha256));
        Assert.Equal(3, _library.Saved.Count);
        Assert.All(_library.Saved, s =>
        {
            Assert.Equal("Road Trip", s.Folder);
            Assert.Equal("audio/mpeg", s.MimeType);
            Assert.Equal(_client.FileContents[s.FileName].Bytes, s.Bytes);
        });

        var snapshot = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Completed, snapshot.Phase);
        Assert.Equal(3, snapshot.SavedFiles);
        Assert.Equal(0, snapshot.SkippedFiles);
        Assert.Equal(0, snapshot.FailedFiles);
        Assert.Equal("Saved 3, already present 0 (of 3).", snapshot.LastMessage);
        Assert.Equal(1.0, snapshot.Progress);
        Assert.False(orchestrator.HasActiveJobs);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempDir));
    }

    [Fact]
    public async Task Track_already_in_the_library_is_not_downloaded_again()
    {
        var orchestrator = CreateOrchestrator();
        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Mix");
        var existing = File("A - Old.mp3", "already-on-phone");
        _library.Existing.Add(("Mix", existing.FileName, existing.SizeBytes));
        _client.Statuses.Enqueue(Status(job.JobId, JobStatus.Completed, 2, 2, "done", existing, File("B - New.mp3", "new-track")));

        await orchestrator.PollOnceAsync();

        Assert.Equal(["B - New.mp3"], _client.Downloads.Select(d => d.FileName));
        Assert.Equal(["B - New.mp3"], _library.Saved.Select(s => s.FileName));
        var snapshot = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Completed, snapshot.Phase);
        Assert.Equal(1, snapshot.SavedFiles);
        Assert.Equal(1, snapshot.SkippedFiles);
        Assert.Equal("Saved 1, already present 1 (of 2).", snapshot.LastMessage);
    }

    [Fact]
    public async Task Library_reporting_a_duplicate_on_save_counts_as_skipped()
    {
        var orchestrator = CreateOrchestrator();
        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, null);
        _library.RejectOnSave.Add("A - 1.mp3");
        _client.Statuses.Enqueue(Status(job.JobId, JobStatus.Completed, 1, 1, "done", File("A - 1.mp3", "x")));

        await orchestrator.PollOnceAsync();

        var snapshot = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Completed, snapshot.Phase);
        Assert.Equal(0, snapshot.SavedFiles);
        Assert.Equal(1, snapshot.SkippedFiles);
    }

    [Fact]
    public async Task One_failed_download_does_not_stop_the_rest_and_leaves_no_temp_files()
    {
        var orchestrator = CreateOrchestrator();
        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Mix");
        _client.FailDownloads["B - Broken.mp3"] = new SyncApiException(SyncApiErrorKind.ChecksumMismatch, "SHA-256 się nie zgadza.");
        _client.Statuses.Enqueue(Status(
            job.JobId, JobStatus.Completed, 3, 3, "done",
            File("A - 1.mp3", "one"), File("B - Broken.mp3", "two"), File("C - 3.mp3", "three")));

        await orchestrator.PollOnceAsync();

        Assert.Equal(["A - 1.mp3", "C - 3.mp3"], _library.Saved.Select(s => s.FileName));
        var snapshot = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Failed, snapshot.Phase);
        Assert.Equal(2, snapshot.SavedFiles);
        Assert.Equal(1, snapshot.FailedFiles);
        Assert.Equal(
            "Saved 2, already present 0, errors 1 (of 3). Error: B - Broken.mp3: could not download after 5 attempts (SHA-256 się nie zgadza.).",
            snapshot.LastMessage);
        Assert.False(orchestrator.HasActiveJobs);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempDir));
    }

    [Fact]
    public async Task Partially_completed_job_saves_what_is_ready_and_ends_as_failed_with_the_server_reason()
    {
        var orchestrator = CreateOrchestrator();
        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Mix");
        _client.Statuses.Enqueue(Status(job.JobId, JobStatus.PartiallyCompleted, 3, 2, "1 utwór niedostępny", File("A - 1.mp3", "one"), File("B - 2.mp3", "two")));

        await orchestrator.PollOnceAsync();

        Assert.Equal(2, _library.Saved.Count);
        var snapshot = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Failed, snapshot.Phase);
        Assert.Equal("Saved 2, already present 0 (of 2). PC server did not download all tracks: 1 utwór niedostępny", snapshot.LastMessage);
    }

    [Fact]
    public async Task Failed_job_without_files_ends_with_the_server_message()
    {
        var orchestrator = CreateOrchestrator();
        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Mix");
        _client.Statuses.Enqueue(Status(job.JobId, JobStatus.Failed, 0, 0, "Nie znaleziono programu 'spotdl'."));

        await orchestrator.PollOnceAsync();

        var snapshot = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Failed, snapshot.Phase);
        Assert.Equal("PC server did not prepare any file: Nie znaleziono programu 'spotdl'.", snapshot.LastMessage);
        Assert.False(orchestrator.HasActiveJobs);
    }

    [Fact]
    public async Task Network_error_keeps_the_job_active_and_the_next_poll_continues()
    {
        var orchestrator = CreateOrchestrator();
        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Mix");
        _client.StatusErrors.Enqueue(new SyncApiException(SyncApiErrorKind.NetworkError, "Connection refused"));
        _client.Statuses.Enqueue(Status(job.JobId, JobStatus.Completed, 1, 1, "done", File("A - 1.mp3", "one")));

        await orchestrator.PollOnceAsync();

        var afterError = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Processing, afterError.Phase);
        Assert.Contains("Connection refused", afterError.LastMessage, StringComparison.Ordinal);
        Assert.True(orchestrator.HasActiveJobs);

        await orchestrator.PollOnceAsync();

        Assert.Equal(SyncJobPhase.Completed, Assert.Single(orchestrator.Jobs).Phase);
    }

    [Fact]
    public async Task Job_unknown_to_the_server_stops_being_polled()
    {
        var orchestrator = CreateOrchestrator();
        await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Mix");
        _client.StatusErrors.Enqueue(new SyncApiException(SyncApiErrorKind.NotFound, "404"));

        await orchestrator.PollOnceAsync();
        await orchestrator.PollOnceAsync();

        Assert.Equal(1, _client.StatusCalls);
        var snapshot = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Failed, snapshot.Phase);
        Assert.Contains("no longer recognizes this job", snapshot.LastMessage, StringComparison.Ordinal);

        using (new UiCultureScope("pl-PL"))
        {
            var plOrchestrator = CreateOrchestrator();
            await plOrchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Mix");
            _client.StatusErrors.Enqueue(new SyncApiException(SyncApiErrorKind.NotFound, "404"));
            await plOrchestrator.PollOnceAsync();
            Assert.Contains("nie zna już tego zadania", Assert.Single(plOrchestrator.Jobs).LastMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Polling_loop_waits_between_two_and_three_seconds_and_stops_when_nothing_is_active()
    {
        var delays = new ConcurrentQueue<TimeSpan>();
        var orchestrator = CreateOrchestrator((delay, _) =>
        {
            delays.Enqueue(delay);
            return Task.CompletedTask;
        });
        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Mix");
        _client.Statuses.Enqueue(Status(job.JobId, JobStatus.Queued, 0, 0, "queued"));
        _client.Statuses.Enqueue(Status(job.JobId, JobStatus.Running, 2, 1, "running"));
        _client.Statuses.Enqueue(Status(job.JobId, JobStatus.Completed, 2, 2, "done", File("A - 1.mp3", "one"), File("B - 2.mp3", "two")));

        await orchestrator.EnsurePolling().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(3, _client.StatusCalls);
        Assert.Equal(2, delays.Count);
        Assert.All(delays, d => Assert.InRange(d, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3)));
        Assert.False(orchestrator.HasActiveJobs);
        Assert.Equal(2, _library.Saved.Count);
    }

    [Fact]
    public async Task Job_started_after_the_loop_finished_is_polled_by_a_new_loop()
    {
        var orchestrator = CreateOrchestrator((_, _) => Task.CompletedTask);
        var first = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "One");
        _client.Statuses.Enqueue(Status(first.JobId, JobStatus.Completed, 1, 1, "done", File("A - 1.mp3", "one")));
        await orchestrator.EnsurePolling().WaitAsync(TimeSpan.FromSeconds(10));

        _client.NextJobId = Guid.NewGuid();
        var second = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Two");
        _client.Statuses.Enqueue(Status(second.JobId, JobStatus.Completed, 1, 1, "done", File("B - 2.mp3", "two")));
        await orchestrator.EnsurePolling().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.All(orchestrator.Jobs, j => Assert.Equal(SyncJobPhase.Completed, j.Phase));
        Assert.Equal(["One", "Two"], _library.Saved.Select(s => s.Folder));
    }

    [Fact]
    public async Task EnsurePolling_called_twice_runs_a_single_loop()
    {
        var release = new TaskCompletionSource();
        var orchestrator = CreateOrchestrator((_, _) => release.Task);
        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Mix");
        _client.Statuses.Enqueue(Status(job.JobId, JobStatus.Running, 1, 0, "running"));
        _client.Statuses.Enqueue(Status(job.JobId, JobStatus.Completed, 1, 1, "done", File("A - 1.mp3", "one")));

        var loop1 = orchestrator.EnsurePolling();
        var loop2 = orchestrator.EnsurePolling();
        release.SetResult();
        await Task.WhenAll(loop1, loop2).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Same(loop1, loop2);
        Assert.Equal(2, _client.StatusCalls);
    }

    [Fact]
    public async Task Changed_is_raised_for_progress_updates()
    {
        var orchestrator = CreateOrchestrator();
        var changes = 0;
        orchestrator.Changed += (_, _) => Interlocked.Increment(ref changes);

        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Mix");
        _client.Statuses.Enqueue(Status(job.JobId, JobStatus.Completed, 1, 1, "done", File("A - 1.mp3", "one")));
        await orchestrator.PollOnceAsync();

        Assert.True(changes >= 4, $"changes: {changes}");
    }

    // Bez prawdziwego czekania: odstępy ponowień pobierania (1 s, 2 s, …) nie spowalniają testów.
    private SyncOrchestrator CreateOrchestrator(Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        new(_client, _library, new SyncOrchestratorOptions { TempDirectory = _tempDir }, delay ?? ((_, _) => Task.CompletedTask));

    private TrackFileDto File(string name, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        _client.FileContents[name] = (bytes, sha);
        return new TrackFileDto(name, bytes.LongLength, sha);
    }

    private static JobStatusResponse Status(Guid id, JobStatus status, int total, int ready, string message, params TrackFileDto[] files) =>
        new(id, status, total, ready, message, [.. files]);

    private sealed class FakeApiClient : ISyncApiClient
    {
        public Guid NextJobId { get; set; } = Guid.NewGuid();
        public List<CreateJobRequest> CreatedJobs { get; } = [];
        public ConcurrentQueue<JobStatusResponse> Statuses { get; } = new();
        public ConcurrentQueue<Exception> StatusErrors { get; } = new();
        public int StatusCalls;
        public Dictionary<string, (byte[] Bytes, string Sha256)> FileContents { get; } = [];
        public Dictionary<string, Exception> FailDownloads { get; } = [];
        public List<(Guid JobId, string FileName, string? ExpectedSha256)> Downloads { get; } = [];

        public void Configure(string baseUrl, string apiKey)
        {
        }

        public Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new HealthResponse("1.0.0", true, false));

        public Task<Guid> CreateJobAsync(CreateJobRequest request, CancellationToken cancellationToken = default)
        {
            CreatedJobs.Add(request);
            return Task.FromResult(NextJobId);
        }

        public Task<JobStatusResponse> GetJobStatusAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref StatusCalls);
            if (StatusErrors.TryDequeue(out var error))
            {
                return Task.FromException<JobStatusResponse>(error);
            }

            // Kolejka statusów jest wspólna; zwracamy pierwszy pasujący do zadania (kolejność w testach jest jednoznaczna).
            if (Statuses.TryPeek(out var next) && next.JobId == jobId && Statuses.TryDequeue(out var status))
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
            Downloads.Add((jobId, fileName, expectedSha256));
            if (FailDownloads.TryGetValue(fileName, out var error))
            {
                await destination.WriteAsync("partial"u8.ToArray(), cancellationToken);
                throw error;
            }

            var (bytes, sha) = FileContents[fileName];
            await destination.WriteAsync(bytes, cancellationToken);
            return sha;
        }
    }

    private sealed class FakeLibrary : ITrackLibrary
    {
        public HashSet<(string? Folder, string FileName, long Size)> Existing { get; } = [];
        public HashSet<string> RejectOnSave { get; } = [];
        public List<(string? Folder, string FileName, string MimeType, byte[] Bytes)> Saved { get; } = [];

        public Task<bool> ContainsAsync(string? folderName, string fileName, long sizeBytes, CancellationToken cancellationToken = default) =>
            Task.FromResult(Existing.Contains((folderName, fileName, sizeBytes)));

        public async Task<bool> SaveAsync(Stream content, string? folderName, string fileName, string mimeType, CancellationToken cancellationToken = default)
        {
            if (RejectOnSave.Contains(fileName))
            {
                return false;
            }

            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            Saved.Add((folderName, fileName, mimeType, buffer.ToArray()));
            return true;
        }
    }
}
