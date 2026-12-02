using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Jobs;

public sealed class JobQueueServiceTests : IAsyncLifetime
{
    private readonly string _tempDownloadsDir = Path.Combine(
        Path.GetTempPath(),
        "musicsync-jobs-tests-" + Guid.NewGuid().ToString("N"));

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempDownloadsDir);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        if (Directory.Exists(_tempDownloadsDir))
        {
            Directory.Delete(_tempDownloadsDir, recursive: true);
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task EnqueueAsync_transitions_Queued_to_Running_to_Completed_and_scans_files_with_sha256()
    {
        var enteredProvider = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseProvider = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var track1Bytes = Encoding.UTF8.GetBytes("mp3-content-alpha");
        var track2Bytes = Encoding.UTF8.GetBytes("mp3-content-bravo-longer");

        var provider = new FakeDownloadProvider(DownloadEngine.SpotDl, async (_, outputDir, _, progress, ct) =>
        {
            progress?.Report(new DownloadProgress(2, 0, "Pobieranie 1/2..."));
            enteredProvider.TrySetResult();
            await releaseProvider.Task.WaitAsync(ct);

            await File.WriteAllBytesAsync(Path.Combine(outputDir, "B - Track.mp3"), track2Bytes, ct);
            await File.WriteAllBytesAsync(Path.Combine(outputDir, "A - Track.mp3"), track1Bytes, ct);
            await File.WriteAllTextAsync(Path.Combine(outputDir, "incomplete.mp3.part"), "partial", ct);

            return new DownloadResult(DownloadOutcome.Completed, 2, "Pobrano 2 z 2 utworów.");
        });

        await using var sp = BuildProvider(s => s.AddDownloadProvider(DownloadEngine.SpotDl, provider));
        var queue = sp.GetRequiredService<JobQueueService>();

        var jobId = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/playlist/abc", DownloadEngine.SpotDl, "mp3"));

        var queuedStatus = queue.GetJob(jobId);
        Assert.NotNull(queuedStatus);
        Assert.Equal(JobStatus.Queued, queuedStatus.Status);

        await queue.StartAsync(CancellationToken.None);
        try
        {
            await enteredProvider.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var runningStatus = queue.GetJob(jobId);
            Assert.NotNull(runningStatus);
            Assert.Equal(JobStatus.Running, runningStatus.Status);
            Assert.Equal(2, runningStatus.TotalFiles);
            Assert.Equal("Pobieranie 1/2...", runningStatus.LastMessage);

            releaseProvider.SetResult();

            var completedStatus = await WaitForTerminalStatusAsync(queue, jobId, TimeSpan.FromSeconds(5));
            Assert.Equal(JobStatus.Completed, completedStatus.Status);
            Assert.Equal(2, completedStatus.TotalFiles);
            Assert.Equal(2, completedStatus.ReadyFiles);
            Assert.Equal("Pobrano 2 z 2 utworów.", completedStatus.LastMessage);

            Assert.Collection(
                completedStatus.Files,
                first =>
                {
                    Assert.Equal("A - Track.mp3", first.FileName);
                    Assert.Equal(track1Bytes.LongLength, first.SizeBytes);
                    Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(track1Bytes)), first.Sha256);
                },
                second =>
                {
                    Assert.Equal("B - Track.mp3", second.FileName);
                    Assert.Equal(track2Bytes.LongLength, second.SizeBytes);
                    Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(track2Bytes)), second.Sha256);
                });
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task EnqueueAsync_transitions_to_PartiallyCompleted_and_lists_ready_files()
    {
        var trackBytes = Encoding.UTF8.GetBytes("single-ready-track");
        var provider = new FakeDownloadProvider(DownloadEngine.SpotDl, async (_, outputDir, _, _, ct) =>
        {
            await File.WriteAllBytesAsync(Path.Combine(outputDir, "OnlyOne.mp3"), trackBytes, ct);
            return new DownloadResult(DownloadOutcome.PartiallyCompleted, 3, "Pobrano 1 z 3 utworów (2 błędy).");
        });

        await using var sp = BuildProvider(s => s.AddDownloadProvider(DownloadEngine.SpotDl, provider));
        var queue = sp.GetRequiredService<JobQueueService>();

        await queue.StartAsync(CancellationToken.None);
        try
        {
            var jobId = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/album/xyz", DownloadEngine.SpotDl, "mp3"));
            var status = await WaitForTerminalStatusAsync(queue, jobId, TimeSpan.FromSeconds(5));

            Assert.Equal(JobStatus.PartiallyCompleted, status.Status);
            Assert.Equal(3, status.TotalFiles);
            Assert.Equal(1, status.ReadyFiles);
            Assert.Equal("Pobrano 1 z 3 utworów (2 błędy).", status.LastMessage);
            var file = Assert.Single(status.Files);
            Assert.Equal("OnlyOne.mp3", file.FileName);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(trackBytes)), file.Sha256);
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task EnqueueAsync_transitions_to_Failed_when_provider_returns_failed()
    {
        var provider = new FakeDownloadProvider(DownloadEngine.SpotDl, (_, _, _, _, _) =>
            Task.FromResult(new DownloadResult(DownloadOutcome.Failed, 0, "Playlista jest prywatna.")));

        await using var sp = BuildProvider(s => s.AddDownloadProvider(DownloadEngine.SpotDl, provider));
        var queue = sp.GetRequiredService<JobQueueService>();

        await queue.StartAsync(CancellationToken.None);
        try
        {
            var jobId = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/playlist/priv", DownloadEngine.SpotDl, "mp3"));
            var status = await WaitForTerminalStatusAsync(queue, jobId, TimeSpan.FromSeconds(5));

            Assert.Equal(JobStatus.Failed, status.Status);
            Assert.Equal(0, status.ReadyFiles);
            Assert.Empty(status.Files);
            Assert.Equal("Playlista jest prywatna.", status.LastMessage);
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task EnqueueAsync_transitions_to_Failed_on_provider_exception_and_keeps_processing_next_job()
    {
        var callCount = 0;
        var provider = new FakeDownloadProvider(DownloadEngine.SpotDl, async (_, outputDir, _, _, ct) =>
        {
            callCount++;
            if (callCount == 1)
            {
                throw new InvalidOperationException("Symulowany błąd procesu spotDL.");
            }

            await File.WriteAllTextAsync(Path.Combine(outputDir, "Recovered.mp3"), "ok", ct);
            return new DownloadResult(DownloadOutcome.Completed, 1, "Sukces drugiego zadania.");
        });

        await using var sp = BuildProvider(s => s.AddDownloadProvider(DownloadEngine.SpotDl, provider));
        var queue = sp.GetRequiredService<JobQueueService>();

        await queue.StartAsync(CancellationToken.None);
        try
        {
            var failingJobId = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/track/1", DownloadEngine.SpotDl, "mp3"));
            var succeedingJobId = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/track/2", DownloadEngine.SpotDl, "mp3"));

            var failedStatus = await WaitForTerminalStatusAsync(queue, failingJobId, TimeSpan.FromSeconds(5));
            var succeededStatus = await WaitForTerminalStatusAsync(queue, succeedingJobId, TimeSpan.FromSeconds(5));

            Assert.Equal(JobStatus.Failed, failedStatus.Status);
            Assert.Contains("Symulowany błąd procesu spotDL.", failedStatus.LastMessage);

            Assert.Equal(JobStatus.Completed, succeededStatus.Status);
            Assert.Equal(1, succeededStatus.ReadyFiles);
            Assert.Equal("Sukces drugiego zadania.", succeededStatus.LastMessage);
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task EnqueueAsync_dispatches_to_correct_keyed_provider_by_DownloadEngine()
    {
        var spotDlProvider = new FakeDownloadProvider(DownloadEngine.SpotDl, (_, _, _, _, _) =>
            Task.FromResult(new DownloadResult(DownloadOutcome.Completed, 0, "Wykonano przez SpotDl")));
        var directProvider = new FakeDownloadProvider(DownloadEngine.SpotifyDirect, (_, _, _, _, _) =>
            Task.FromResult(new DownloadResult(DownloadOutcome.Completed, 0, "Wykonano przez SpotifyDirect")));

        await using var sp = BuildProvider(s =>
        {
            s.AddDownloadProvider(DownloadEngine.SpotDl, spotDlProvider);
            s.AddDownloadProvider(DownloadEngine.SpotifyDirect, directProvider);
        });
        var queue = sp.GetRequiredService<JobQueueService>();

        await queue.StartAsync(CancellationToken.None);
        try
        {
            var job1 = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/track/1", DownloadEngine.SpotDl, "mp3"));
            var job2 = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/track/2", DownloadEngine.SpotifyDirect, "mp3"));

            var status1 = await WaitForTerminalStatusAsync(queue, job1, TimeSpan.FromSeconds(5));
            var status2 = await WaitForTerminalStatusAsync(queue, job2, TimeSpan.FromSeconds(5));

            Assert.Equal("Wykonano przez SpotDl", status1.LastMessage);
            Assert.Equal("Wykonano przez SpotifyDirect", status2.LastMessage);
            Assert.Equal(1, spotDlProvider.CallCount);
            Assert.Equal(1, directProvider.CallCount);
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task EnqueueAsync_transitions_to_Failed_when_engine_provider_is_not_registered()
    {
        var spotDlProvider = new FakeDownloadProvider(DownloadEngine.SpotDl, (_, _, _, _, _) =>
            Task.FromResult(new DownloadResult(DownloadOutcome.Completed, 0, "ok")));

        await using var sp = BuildProvider(s => s.AddDownloadProvider(DownloadEngine.SpotDl, spotDlProvider));
        var queue = sp.GetRequiredService<JobQueueService>();

        await queue.StartAsync(CancellationToken.None);
        try
        {
            var jobId = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/track/1", DownloadEngine.SpotifyDirect, "mp3"));
            var status = await WaitForTerminalStatusAsync(queue, jobId, TimeSpan.FromSeconds(5));

            Assert.Equal(JobStatus.Failed, status.Status);
            Assert.Contains("SpotifyDirect", status.LastMessage);
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task DeleteJob_removes_state_and_deletes_working_directory()
    {
        var provider = new FakeDownloadProvider(DownloadEngine.SpotDl, async (_, outputDir, _, _, ct) =>
        {
            await File.WriteAllTextAsync(Path.Combine(outputDir, "Track.mp3"), "audio", ct);
            return new DownloadResult(DownloadOutcome.Completed, 1, "Gotowe");
        });

        await using var sp = BuildProvider(s => s.AddDownloadProvider(DownloadEngine.SpotDl, provider));
        var queue = sp.GetRequiredService<JobQueueService>();

        await queue.StartAsync(CancellationToken.None);
        try
        {
            var jobId = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/track/del", DownloadEngine.SpotDl, "mp3"));
            await WaitForTerminalStatusAsync(queue, jobId, TimeSpan.FromSeconds(5));

            var workingDir = queue.GetJobWorkingDirectory(jobId);
            Assert.NotNull(workingDir);
            Assert.True(Directory.Exists(workingDir));

            Assert.True(queue.DeleteJob(jobId));
            Assert.Null(queue.GetJob(jobId));
            Assert.False(Directory.Exists(workingDir));
            Assert.False(queue.DeleteJob(jobId));
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void JobStateStore_rejects_invalid_state_transitions()
    {
        var store = new JobStateStore();
        var jobId = Guid.NewGuid();
        store.CreateQueued(
            jobId,
            new CreateJobRequest("https://open.spotify.com/track/1", DownloadEngine.SpotDl, "mp3"),
            Path.Combine(_tempDownloadsDir, jobId.ToString("N")));

        store.MarkRunning(jobId, "Running");

        Assert.Throws<InvalidOperationException>(() => store.MarkRunning(jobId, "Running again"));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Complete(jobId, JobStatus.Queued, 0, "bad", []));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Complete(jobId, JobStatus.Running, 0, "bad", []));
    }

    [Fact]
    public async Task JobFileScanner_includes_only_allowed_audio_extensions()
    {
        var dir = Path.Combine(_tempDownloadsDir, "scanner-filter");
        Directory.CreateDirectory(dir);

        await File.WriteAllTextAsync(Path.Combine(dir, "01.mp3"), "mp3");
        await File.WriteAllTextAsync(Path.Combine(dir, "02.M4A"), "m4a");
        await File.WriteAllTextAsync(Path.Combine(dir, "03.flac"), "flac");
        await File.WriteAllTextAsync(Path.Combine(dir, "04.opus"), "opus");
        await File.WriteAllTextAsync(Path.Combine(dir, "lyrics.lrc"), "lrc");
        await File.WriteAllTextAsync(Path.Combine(dir, "cover.jpg"), "jpg");
        await File.WriteAllTextAsync(Path.Combine(dir, "cover.webp"), "webp");
        await File.WriteAllTextAsync(Path.Combine(dir, "sync.spotdl"), "spotdl");
        await File.WriteAllTextAsync(Path.Combine(dir, "temp.part"), "part");
        await File.WriteAllTextAsync(Path.Combine(dir, "temp.tmp"), "tmp");
        await File.WriteAllTextAsync(Path.Combine(dir, "temp.ytdl"), "ytdl");

        var files = await JobFileScanner.ScanAsync(dir);

        Assert.Equal(["01.mp3", "02.M4A", "03.flac", "04.opus"], files.Select(f => f.FileName).ToArray());
    }

    [Fact]
    public async Task DeleteJob_while_Running_does_not_fault_queue_and_next_job_completes()
    {
        var enteredFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;

        var provider = new FakeDownloadProvider(DownloadEngine.SpotDl, async (_, outputDir, _, progress, ct) =>
        {
            var call = Interlocked.Increment(ref callCount);
            if (call == 1)
            {
                enteredFirst.TrySetResult();
                await releaseFirst.Task; // celowo ignoruje CancellationToken, jak w reprodukcji recenzenta
                progress?.Report(new DownloadProgress(1, 1, "Po DeleteJob"));
                await File.WriteAllTextAsync(Path.Combine(outputDir, "First.mp3"), "audio-1", CancellationToken.None);
                return new DownloadResult(DownloadOutcome.Completed, 1, "Pierwsze ukończone.");
            }

            await File.WriteAllTextAsync(Path.Combine(outputDir, "Second.mp3"), "audio-2", ct);
            return new DownloadResult(DownloadOutcome.Completed, 1, "Drugie ukończone.");
        });

        await using var sp = BuildProvider(s => s.AddDownloadProvider(DownloadEngine.SpotDl, provider));
        var queue = sp.GetRequiredService<JobQueueService>();

        await queue.StartAsync(CancellationToken.None);
        try
        {
            var job1 = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/track/1", DownloadEngine.SpotDl, "mp3"));
            await enteredFirst.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var job1Dir = queue.GetJobWorkingDirectory(job1)!;

            Assert.True(queue.DeleteJob(job1));
            releaseFirst.SetResult();

            var job2 = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/track/2", DownloadEngine.SpotDl, "mp3"));
            var status2 = await WaitForTerminalStatusAsync(queue, job2, TimeSpan.FromSeconds(5));

            Assert.Equal(JobStatus.Completed, status2.Status);
            Assert.Equal("Drugie ukończone.", status2.LastMessage);
            Assert.False(queue.ExecuteTask?.IsFaulted ?? false);

            await WaitUntilAsync(() => queue.GetJob(job1) is null && !Directory.Exists(job1Dir), TimeSpan.FromSeconds(5));
            Assert.Null(queue.GetJob(job1));
            Assert.False(Directory.Exists(job1Dir));
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task DeleteJob_while_Running_cancels_provider_token_and_cleans_up_folder()
    {
        var enteredFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceledObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;

        var provider = new FakeDownloadProvider(DownloadEngine.SpotDl, async (_, outputDir, _, _, ct) =>
        {
            var call = Interlocked.Increment(ref callCount);
            if (call == 1)
            {
                await File.WriteAllTextAsync(Path.Combine(outputDir, "Partial.mp3"), "partial", CancellationToken.None);
                enteredFirst.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }
                catch (OperationCanceledException)
                {
                    canceledObserved.TrySetResult();
                    throw;
                }
            }

            await File.WriteAllTextAsync(Path.Combine(outputDir, "Next.mp3"), "ok", ct);
            return new DownloadResult(DownloadOutcome.Completed, 1, "Gotowe");
        });

        await using var sp = BuildProvider(s => s.AddDownloadProvider(DownloadEngine.SpotDl, provider));
        var queue = sp.GetRequiredService<JobQueueService>();

        await queue.StartAsync(CancellationToken.None);
        try
        {
            var job1 = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/track/cancel", DownloadEngine.SpotDl, "mp3"));
            await enteredFirst.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var job1Dir = queue.GetJobWorkingDirectory(job1)!;

            Assert.True(queue.DeleteJob(job1));
            await canceledObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var job2 = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/track/next", DownloadEngine.SpotDl, "mp3"));
            var status2 = await WaitForTerminalStatusAsync(queue, job2, TimeSpan.FromSeconds(5));
            Assert.Equal(JobStatus.Completed, status2.Status);

            await WaitUntilAsync(() => queue.GetJob(job1) is null && !Directory.Exists(job1Dir), TimeSpan.FromSeconds(5));
            Assert.Null(queue.GetJob(job1));
            Assert.False(Directory.Exists(job1Dir));
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task DeleteJob_keeps_job_in_store_when_directory_cannot_be_deleted_and_succeeds_on_retry()
    {
        var provider = new FakeDownloadProvider(DownloadEngine.SpotDl, async (_, outputDir, _, _, ct) =>
        {
            await File.WriteAllTextAsync(Path.Combine(outputDir, "Locked.mp3"), "audio", ct);
            return new DownloadResult(DownloadOutcome.Completed, 1, "Gotowe");
        });

        await using var sp = BuildProvider(s => s.AddDownloadProvider(DownloadEngine.SpotDl, provider));
        var queue = sp.GetRequiredService<JobQueueService>();

        await queue.StartAsync(CancellationToken.None);
        try
        {
            var jobId = await queue.EnqueueAsync(new CreateJobRequest("https://open.spotify.com/track/locked", DownloadEngine.SpotDl, "mp3"));
            await WaitForTerminalStatusAsync(queue, jobId, TimeSpan.FromSeconds(5));

            var workingDir = queue.GetJobWorkingDirectory(jobId)!;
            var lockedFile = Path.Combine(workingDir, "Locked.mp3");

            await using (new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.ThrowsAny<IOException>(() => queue.DeleteJob(jobId));
                Assert.NotNull(queue.GetJob(jobId));
                Assert.True(Directory.Exists(workingDir));
            }

            Assert.True(queue.DeleteJob(jobId));
            Assert.Null(queue.GetJob(jobId));
            Assert.False(Directory.Exists(workingDir));
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(15);
        }

        throw new TimeoutException($"Condition was not met within {timeout}.");
    }

    private ServiceProvider BuildProvider(Action<IServiceCollection> registerProviders)
    {
        var services = new ServiceCollection();
        services.AddMusicSyncJobQueue(options => options.DownloadsDirectory = _tempDownloadsDir);
        registerProviders(services);
        return services.BuildServiceProvider();
    }

    private static async Task<JobStatusResponse> WaitForTerminalStatusAsync(
        JobQueueService queue,
        Guid jobId,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var status = queue.GetJob(jobId);
            if (status is not null && status.Status is JobStatus.Completed or JobStatus.PartiallyCompleted or JobStatus.Failed)
            {
                return status;
            }

            await Task.Delay(15);
        }

        var latest = queue.GetJob(jobId);
        throw new TimeoutException($"Job {jobId} did not reach terminal status within {timeout}. Latest: {latest?.Status}");
    }

    private sealed class FakeDownloadProvider(
        DownloadEngine engine,
        Func<string, string, string, IProgress<DownloadProgress>?, CancellationToken, Task<DownloadResult>> handler)
        : IDownloadProvider
    {
        private int _callCount;
        public int CallCount => Volatile.Read(ref _callCount);
        public DownloadEngine Engine { get; } = engine;

        public Task<DownloadResult> DownloadAsync(
            string url,
            string outputDirectory,
            string audioFormat,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _callCount);
            return handler(url, outputDirectory, audioFormat, progress, cancellationToken);
        }
    }
}
