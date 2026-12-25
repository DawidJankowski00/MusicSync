using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Resources;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Queues download jobs in a <see cref="Channel{T}"/> and runs them one after another in the background through <see cref="IDownloadProvider"/>.
/// </summary>
public sealed class JobQueueService : BackgroundService
{
    private const int DeleteAttempts = 10;
    private static readonly TimeSpan DeleteRetryDelay = TimeSpan.FromMilliseconds(300);

    private readonly JobStateStore _stateStore;
    private readonly IServiceProvider _serviceProvider;
    private readonly JobQueueOptions _options;
    private readonly ILogger<JobQueueService> _logger;
    private readonly Channel<Guid> _channel;
    private readonly ToolUseGate _toolUse;

    // Language of the phone that created each queued job; its status texts are written in that language.
    private readonly ConcurrentDictionary<Guid, CultureInfo> _jobCultures = new();

    public JobQueueService(
        JobStateStore stateStore,
        IServiceProvider serviceProvider,
        JobQueueOptions options,
        ILogger<JobQueueService>? logger = null,
        ToolUseGate? toolUse = null)
    {
        _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.ValidateLimits();
        _logger = logger ?? NullLogger<JobQueueService>.Instance;

        _toolUse = toolUse ?? new ToolUseGate();
        var capacity = Math.Max(1, _options.QueueCapacity);
        _channel = Channel.CreateBounded<Guid>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
    }

    public async Task<Guid> EnqueueAsync(CreateJobRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Url);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.AudioFormat);
        if (request.TrackIds is { Count: 0 })
        {
            throw new ArgumentException("TrackIds cannot be empty; pass null to download the full URL.", nameof(request));
        }

        var jobId = Guid.NewGuid();
        var workingDirectory = Path.GetFullPath(Path.Combine(_options.DownloadsDirectory, jobId.ToString("N")));

        _stateStore.CreateQueued(jobId, request, workingDirectory);
        _jobCultures[jobId] = ServerCulture.Current;

        try
        {
            await _channel.Writer.WriteAsync(jobId, cancellationToken).ConfigureAwait(false);
            return jobId;
        }
        catch
        {
            _jobCultures.TryRemove(jobId, out _);
            _stateStore.TryRemove(jobId, out _);
            throw;
        }
    }

    /// <summary>
    /// Whether the queue has a waiting or running job. The automatic tools update
    /// waits with its run while this value is <c>true</c>.
    /// </summary>
    public bool HasJobInProgress =>
        _stateStore.ListAll().Any(job => job.Status is JobStatus.Queued or JobStatus.Running);

    public JobStatusResponse? GetJob(Guid jobId) =>
        _stateStore.TryGetStatus(jobId, out var status) ? status : null;

    public string? GetJobWorkingDirectory(Guid jobId) =>
        _stateStore.GetWorkingDirectory(jobId);

    public bool DeleteJob(Guid jobId)
    {
        if (!_stateStore.TryBeginDelete(jobId, out var workingDirectory, out var runningCts, out var deferredToRunner))
        {
            return false;
        }

        if (deferredToRunner)
        {
            try
            {
                runningCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The job may have finished at the same time; the finally block or the next DELETE cleans up.
            }

            return true;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory))
            {
                Directory.Delete(workingDirectory, recursive: true);
            }
        }
        catch
        {
            _stateStore.AbortDelete(jobId);
            throw;
        }

        _stateStore.DeleteEntryIfPresent(jobId);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var jobId in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                // Not while a tools update replaces yt-dlp or spotDL; the job stays queued until then.
                using var tools = await _toolUse.EnterAsync(ToolUse.Download, stoppingToken).ConfigureAwait(false);
                await ProcessJobAsync(jobId, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error in the processing loop of job {JobId}.", jobId);
            }
        }
    }

    private async Task ProcessJobAsync(Guid jobId, CancellationToken stoppingToken)
    {
        var culture = _jobCultures.TryRemove(jobId, out var jobCulture) ? jobCulture : ServerCulture.English;
        using var language = ServerCulture.Use(culture);
        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        if (!_stateStore.TryStartRunning(jobId, jobCts, out var request, out var workingDirectory) ||
            request is null ||
            workingDirectory is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(workingDirectory);

            var provider = _serviceProvider.GetKeyedService<IDownloadProvider>(request.Engine);
            if (provider is null)
            {
                _stateStore.TryComplete(
                    jobId,
                    JobStatus.Failed,
                    totalFiles: 0,
                    ServerCulture.Format(ServerMessages.EngineNotRegistered, request.Engine),
                    files: []);
                return;
            }

            // A synchronous IProgress adapter prevents races with System.Progress<T> after Complete().
            var progress = new SynchronousProgress(p => _stateStore.UpdateProgress(jobId, p));

            DownloadResult result;
            if (request.TrackIds is { Count: > 0 } trackIds)
            {
                if (provider is not ITrackSelectionDownloadProvider trackProvider)
                {
                    _stateStore.TryComplete(
                        jobId,
                        JobStatus.Failed,
                        totalFiles: 0,
                        ServerCulture.Format(ServerMessages.EngineCannotSelectTracks, request.Engine),
                        files: []);
                    return;
                }

                result = await RunWithLimitsAsync(
                        jobId,
                        workingDirectory,
                        progress,
                        jobCts,
                        (watched, ct) => trackProvider.DownloadTracksAsync(
                            request.Url, trackIds, workingDirectory, request.AudioFormat, watched, ct))
                    .ConfigureAwait(false);
            }
            else
            {
                result = await RunWithLimitsAsync(
                        jobId,
                        workingDirectory,
                        progress,
                        jobCts,
                        (watched, ct) => provider.DownloadAsync(
                            request.Url, workingDirectory, request.AudioFormat, watched, ct))
                    .ConfigureAwait(false);
            }

            var files = await JobFileScanner.ScanAsync(workingDirectory, jobCts.Token).ConfigureAwait(false);
            var terminalStatus = MapOutcome(result.Outcome);

            _stateStore.TryComplete(jobId, terminalStatus, result.TotalFiles, result.LastMessage, files);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            var files = await ScanBestEffortAsync(workingDirectory).ConfigureAwait(false);
            _stateStore.TryComplete(
                jobId,
                JobStatus.Failed,
                files.Count,
                ServerMessages.JobCancelledOnShutdown,
                files);
            throw;
        }
        catch (OperationCanceledException)
        {
            var files = await ScanBestEffortAsync(workingDirectory).ConfigureAwait(false);
            _stateStore.TryComplete(
                jobId,
                JobStatus.Failed,
                files.Count,
                ServerMessages.JobCancelled,
                files);
        }
        catch (JobLimitReachedException ex)
        {
            var cutFiles = await DeleteUnfinishedFilesAsync(jobId, ex.UnfinishedFiles).ConfigureAwait(false);
            var files = await ScanBestEffortAsync(workingDirectory, cutFiles).ConfigureAwait(false);
            var knownTotal = _stateStore.TryGetStatus(jobId, out var status) ? status!.TotalFiles : 0;
            _stateStore.TryComplete(
                jobId,
                files.Count > 0 ? JobStatus.PartiallyCompleted : JobStatus.Failed,
                Math.Max(knownTotal, files.Count),
                ex.Limit == JobLimit.NoProgress
                    ? ServerCulture.Format(ServerMessages.JobStoppedNoProgress, _options.NoProgressMinutes)
                    : ServerCulture.Format(ServerMessages.JobStoppedTooLong, _options.MaxHours),
                files);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Job {JobId} ({Engine}) ended with an unhandled error.", jobId, request.Engine);
            var files = await ScanBestEffortAsync(workingDirectory).ConfigureAwait(false);
            _stateStore.TryComplete(jobId, JobStatus.Failed, files.Count, ex.Message, files);
        }
        finally
        {
            if (_stateStore.FinishRunAndCheckDelete(jobId, out var dirToDelete))
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(dirToDelete) && Directory.Exists(dirToDelete))
                    {
                        Directory.Delete(dirToDelete, recursive: true);
                    }

                    _stateStore.DeleteEntryIfPresent(jobId);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(
                        ex,
                        "Could not delete the folder of job {JobId}; the job stays for another delete.",
                        jobId);
                    _stateStore.AbortDelete(jobId);
                }
            }
        }
    }

    /// <summary>
    /// Runs the engine and stops it when the job reaches a time limit. An engine that does not end after it was stopped
    /// (also by a delete or a server shutdown) is left behind after <see cref="JobQueueOptions.StopGrace"/>,
    /// so it cannot block the queue.
    /// </summary>
    private async Task<DownloadResult> RunWithLimitsAsync(
        Guid jobId,
        string workingDirectory,
        IProgress<DownloadProgress> progress,
        CancellationTokenSource jobCts,
        Func<IProgress<DownloadProgress>, CancellationToken, Task<DownloadResult>> start)
    {
        var watchdog = new JobWatchdog(_options, workingDirectory);
        var run = start(watchdog.Wrap(progress), jobCts.Token);

        while (await Task.WhenAny(run, Task.Delay(_options.CheckInterval, jobCts.Token)).ConfigureAwait(false) != run)
        {
            if (jobCts.IsCancellationRequested)
            {
                await WaitForStoppedEngineAsync(jobId, run).ConfigureAwait(false);
                break;
            }

            var limit = watchdog.Check();
            if (limit == JobLimit.None)
            {
                continue;
            }

            _logger.LogWarning(
                "Job {JobId} is stopped: limit {Limit} (no progress for {NoProgressMinutes} min, or longer than {MaxHours} h).",
                jobId,
                limit,
                _options.NoProgressMinutes,
                _options.MaxHours);
            var unfinishedFiles = watchdog.FindUnfinishedFiles();
            await jobCts.CancelAsync().ConfigureAwait(false);
            await WaitForStoppedEngineAsync(jobId, run).ConfigureAwait(false);
            if (run.IsCompletedSuccessfully)
            {
                break;
            }

            throw new JobLimitReachedException(limit, unfinishedFiles);
        }

        if (!run.IsCompleted)
        {
            throw new OperationCanceledException(jobCts.Token);
        }

        return await run.ConfigureAwait(false);
    }

    private async Task WaitForStoppedEngineAsync(Guid jobId, Task run)
    {
        if (await Task.WhenAny(run, Task.Delay(_options.StopGrace)).ConfigureAwait(false) == run)
        {
            return;
        }

        _logger.LogWarning("The engine of job {JobId} did not end after it was stopped; the queue goes on without it.", jobId);
        _ = run.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// Deletes the files that were still being written. A child process of the engine (FFmpeg) can hold one for a moment
    /// after the engine has ended, so a locked file is tried again. Returns the files that are still there.
    /// </summary>
    private async Task<IReadOnlyCollection<string>> DeleteUnfinishedFilesAsync(Guid jobId, IReadOnlyList<string> paths)
    {
        var left = paths.ToList();
        for (var attempt = 1; ; attempt++)
        {
            left.RemoveAll(TryDeleteFile);
            if (left.Count == 0 || attempt == DeleteAttempts)
            {
                break;
            }

            await Task.Delay(DeleteRetryDelay).ConfigureAwait(false);
        }

        foreach (var path in left)
        {
            _logger.LogWarning("Could not delete the unfinished file {Path} of job {JobId}; it is not offered to the phone.", path, jobId);
        }

        return left;
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static JobStatus MapOutcome(DownloadOutcome outcome) => outcome switch
    {
        DownloadOutcome.Completed => JobStatus.Completed,
        DownloadOutcome.PartiallyCompleted => JobStatus.PartiallyCompleted,
        DownloadOutcome.Failed => JobStatus.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unsupported download outcome.")
    };

    private static async Task<List<TrackFileDto>> ScanBestEffortAsync(string workingDirectory, IReadOnlyCollection<string>? ignoredPaths = null)
    {
        try
        {
            return await JobFileScanner.ScanAsync(workingDirectory, CancellationToken.None, ignoredPaths).ConfigureAwait(false);
        }
        catch
        {
            return [];
        }
    }

    private sealed class SynchronousProgress(Action<DownloadProgress> onReport) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => onReport(value);
    }
}
