using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Destination where downloaded tracks are stored (MediaStore <c>Music/MusicSync/{folder}</c> on Android).
/// Abstracted so the orchestrator can be unit tested without Android.
/// </summary>
public interface ITrackLibrary
{
    /// <summary>Whether a track with the same filename and size already exists in the library (skip re-download).</summary>
    Task<bool> ContainsAsync(string? folderName, string fileName, long sizeBytes, CancellationToken cancellationToken = default);

    /// <summary>Saves the downloaded file; returns <c>false</c> when treated as a duplicate by the library.</summary>
    Task<bool> SaveAsync(Stream content, string? folderName, string fileName, string mimeType, CancellationToken cancellationToken = default);
}

/// <summary>Phone-side download job phase.</summary>
public enum SyncJobPhase
{
    /// <summary>PC server is downloading tracks; phone polls status.</summary>
    Processing,

    /// <summary>PC server finished; phone is fetching ready files into the library.</summary>
    Transferring,

    /// <summary>All server files are in the library (newly saved or already present).</summary>
    Completed,

    /// <summary>Finished with errors: server job failed or one or more files failed to save.</summary>
    Failed,

    /// <summary>Cancelled by the user; tracks saved before that stay on the phone.</summary>
    Cancelled
}

/// <summary>Immutable job snapshot for UI display.</summary>
public sealed record SyncJobSnapshot(
    Guid JobId,
    string Url,
    DownloadEngine Engine,
    string? FolderName,
    SyncJobPhase Phase,
    JobStatus? ServerStatus,
    int TotalFiles,
    int ReadyFiles,
    int SavedFiles,
    int SkippedFiles,
    int FailedFiles,
    string LastMessage)
{
    public bool IsActive => Phase is SyncJobPhase.Processing or SyncJobPhase.Transferring;

    /// <summary>Progress 0-1: server work first, then transfer to phone (half each).</summary>
    public double Progress
    {
        get
        {
            if (!IsActive)
            {
                return 1.0;
            }

            if (Phase == SyncJobPhase.Processing)
            {
                return TotalFiles > 0 ? 0.5 * Math.Clamp((double)ReadyFiles / TotalFiles, 0, 1) : 0;
            }

            var handled = SavedFiles + SkippedFiles + FailedFiles;
            return TotalFiles > 0 ? 0.5 + (0.5 * Math.Clamp((double)handled / TotalFiles, 0, 1)) : 0.5;
        }
    }
}

/// <summary>Orchestrator configuration.</summary>
public sealed class SyncOrchestratorOptions
{
    /// <summary>Status polling interval (2-3 s).</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2.5);

    /// <summary>Longest pause between polls while the PC does not answer; every failed poll doubles the pause up to this.</summary>
    public TimeSpan MaxPollInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long a cancel waits for the PC to delete the job.</summary>
    public TimeSpan CancelTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Temporary download directory (app cache, not user music library).</summary>
    public required string TempDirectory { get; init; }

    /// <summary>Retry policy for single-file downloads on transient failure (resumes via Range).</summary>
    public RetryPolicy DownloadRetry { get; init; } = new();
}

/// <summary>
/// Creates jobs on the PC server, polls their status every few seconds, and once the server completes,
/// downloads ready files (verified with SHA-256) into <see cref="ITrackLibrary"/>. Tracks already present
/// in the library (same filename and size) are skipped. Runs one polling loop at a time and stops
/// automatically when no active jobs remain.
/// </summary>
public sealed class SyncOrchestrator
{
    private readonly ISyncApiClient _client;
    private readonly ITrackLibrary _library;
    private readonly SyncOrchestratorOptions _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly ISyncForegroundService _foregroundService;
    private readonly Lock _gate = new();
    private readonly Lock _foregroundLock = new();
    private readonly List<JobState> _jobs = [];
    private Task? _loop;
    private int _loopGeneration;
    private int _failedPolls;
    private CancellationTokenSource? _pause;
    private bool _foregroundActive;
    private SyncNotificationState? _lastForegroundState;

    public SyncOrchestrator(
        ISyncApiClient client,
        ITrackLibrary library,
        SyncOrchestratorOptions options,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        ISyncForegroundService? foregroundService = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _delay = delay ?? Task.Delay;
        _foregroundService = foregroundService ?? NullSyncForegroundService.Instance;
    }

    /// <summary>Raised when the job list or state changes (invoked from background threads).</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// A job ended or was cancelled after it saved tracks; the argument is their folder in <c>Music/MusicSync</c>.
    /// Raised from background threads.
    /// </summary>
    public event EventHandler<string?>? FilesSaved;

    /// <summary>Whether any job is active (screen should stay on during polling or transfer).</summary>
    public bool HasActiveJobs
    {
        get
        {
            lock (_gate)
            {
                return _jobs.Exists(job => job.IsActive);
            }
        }
    }

    public IReadOnlyList<SyncJobSnapshot> Jobs
    {
        get
        {
            lock (_gate)
            {
                return _jobs.Select(job => job.ToSnapshot()).ToList();
            }
        }
    }

    /// <summary>Submits a job on the PC server and prepends it to the list.</summary>
    public async Task<SyncJobSnapshot> StartJobAsync(
        string url,
        DownloadEngine engine,
        string? folderName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var folder = string.IsNullOrWhiteSpace(folderName) ? null : folderName.Trim();

        var jobId = await _client
            .CreateJobAsync(new CreateJobRequest(url.Trim(), engine, "mp3", folder), cancellationToken)
            .ConfigureAwait(false);

        var job = new JobState(jobId, url.Trim(), engine, folder);
        lock (_gate)
        {
            _jobs.Insert(0, job);
        }

        SyncForeground();
        OnChanged();
        return job.ToSnapshot();
    }

    /// <summary>
    /// Starts the polling loop if not already running. The loop exits once no active jobs remain;
    /// calling <see cref="StartJobAsync"/> + <see cref="EnsurePolling"/> restarts it. A longer pause of a running loop
    /// (the PC did not answer) ends at once, so a new job or a return to the screen does not wait for it.
    /// </summary>
    public Task EnsurePolling(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            // Clear _loop under the same lock used to check for active jobs so a job added right
            // before loop exit never gets left without polling.
            if (_loop is null)
            {
                var generation = ++_loopGeneration;
                _failedPolls = 0;
                _loop = Task.Run(() => RunLoopAsync(generation, cancellationToken), CancellationToken.None);
            }
            else if (_failedPolls > 0)
            {
                _failedPolls = 0;
                _ = _pause?.CancelAsync();
            }

            return _loop;
        }
    }

    /// <summary>Polls all active jobs once and transfers files for jobs finished on the server.</summary>
    public async Task PollOnceAsync(CancellationToken cancellationToken = default)
    {
        List<JobState> active;
        lock (_gate)
        {
            active = _jobs.Where(job => job.IsActive).ToList();
        }

        var answered = active.Count == 0;
        foreach (var job in active)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, job.CancelToken);
            try
            {
                answered |= await PollJobAsync(job, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (job.CancelToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // The user cancelled this job; CancelJobAsync has already ended it.
                answered = true;
            }
        }

        lock (_gate)
        {
            _failedPolls = answered ? 0 : _failedPolls + 1;
        }
    }

    /// <summary>
    /// Cancels an active job: stops its polling and transfer at once, also without a connection, and then asks the PC to
    /// delete it. Tracks already saved on the phone stay. Does nothing for a job that is not active.
    /// </summary>
    public async Task CancelJobAsync(Guid jobId)
    {
        JobState? job;
        lock (_gate)
        {
            job = _jobs.Find(j => j.JobId == jobId && j.IsActive);
            if (job is null)
            {
                return;
            }

            job.Phase = SyncJobPhase.Cancelled;
            job.LastMessage = Sync.JobCancelled;
        }

        await job.CancelAsync().ConfigureAwait(false);
        SyncForeground();
        OnChanged();
        RaiseFilesSaved(job);

        string note;
        using (var timeout = new CancellationTokenSource(_options.CancelTimeout))
        {
            try
            {
                note = await DeleteServerJobAsync(jobId, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                note = Sync.JobCancelPcNotTold;
            }
        }

        if (note.Length > 0)
        {
            lock (_gate)
            {
                job.LastMessage = $"{Sync.JobCancelled} {Sync.JobCancelPcNotTold}";
            }

            OnChanged();
        }
    }

    private async Task RunLoopAsync(int generation, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && !TryFinishLoop(generation))
            {
                await PollOnceAsync(cancellationToken).ConfigureAwait(false);
                if (TryFinishLoop(generation))
                {
                    return;
                }

                await PauseAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            lock (_gate)
            {
                // On cancellation or unexpected error, release the slot so EnsurePolling can start
                // again cleanly — only if _loop is still this generation (not a newer loop).
                if (_loopGeneration == generation)
                {
                    _loop = null;
                }
            }

            SyncForeground();
        }
    }

    private async Task PauseAsync(CancellationToken cancellationToken)
    {
        using var pause = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        TimeSpan delay;
        lock (_gate)
        {
            _pause = pause;
            delay = GetPollDelay(_failedPolls);
        }

        try
        {
            await _delay(delay, pause.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Woken by EnsurePolling.
        }
        finally
        {
            lock (_gate)
            {
                _pause = null;
            }
        }
    }

    private TimeSpan GetPollDelay(int failedPolls)
    {
        var delay = _options.PollInterval * Math.Pow(2, Math.Min(failedPolls, 16));
        return delay > _options.MaxPollInterval && failedPolls > 0 ? _options.MaxPollInterval : delay;
    }

    private bool TryFinishLoop(int generation)
    {
        lock (_gate)
        {
            if (_jobs.Exists(job => job.IsActive))
            {
                return false;
            }

            if (_loopGeneration == generation)
            {
                _loop = null;
            }

            return true;
        }
    }

    /// <summary>Returns whether the PC answered (also with a refusal), so the normal pause between polls is enough.</summary>
    private async Task<bool> PollJobAsync(JobState job, CancellationToken cancellationToken)
    {
        JobStatusResponse status;
        try
        {
            status = await _client.GetJobStatusAsync(job.JobId, cancellationToken).ConfigureAwait(false);
        }
        catch (SyncApiException ex) when (ex.Kind == SyncApiErrorKind.NotFound)
        {
            // Server no longer knows this job (e.g. after server restart — jobs live in memory). Stop polling.
            Update(job, j =>
            {
                j.Phase = SyncJobPhase.Failed;
                j.LastMessage = Sync.JobNotFoundOnServer;
            });
            return true;
        }
        catch (SyncApiException ex) when (ex.Kind == SyncApiErrorKind.Unauthorized)
        {
            // The key was changed or the phone removed on the PC: asking again gives the same answer.
            Update(job, j =>
            {
                j.Phase = SyncJobPhase.Failed;
                j.LastMessage = Sync.JobKeyRejected;
            });
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Transient network loss or server error: keep job active and try again on the next poll.
            Update(job, j => j.LastMessage = Text.Format(Sync.JobPollConnectionLost, ex.Message));
            return false;
        }

        Update(job, j =>
        {
            j.ServerStatus = status.Status;
            j.TotalFiles = Math.Max(status.TotalFiles, status.Files.Count);
            j.ReadyFiles = status.ReadyFiles;
            j.LastMessage = status.LastMessage;
        });

        if (status.Status is JobStatus.Queued or JobStatus.Running)
        {
            return true;
        }

        // Server finished (including partial or failed): the listed files are ready to transfer.
        Update(job, j =>
        {
            j.Phase = SyncJobPhase.Transferring;
            j.TotalFiles = status.Files.Count;
        });

        foreach (var file in status.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await TransferFileAsync(job, file, cancellationToken).ConfigureAwait(false);
        }

        // Every server file is now in the library (newly saved or already present): server job can be removed.
        // If any file failed, keep it on PC until periodic cleanup.
        bool allFilesInLibrary;
        lock (_gate)
        {
            allFilesInLibrary = job.FailedFiles == 0 && status.Files.All(file => job.IsHandled(file.FileName));
        }

        var cleanupNote = allFilesInLibrary
            ? await DeleteServerJobAsync(job.JobId, cancellationToken).ConfigureAwait(false)
            : string.Empty;

        Update(job, j =>
        {
            var problems = j.FailedFiles > 0 || status.Status != JobStatus.Completed || status.Files.Count == 0;
            j.Phase = problems ? SyncJobPhase.Failed : SyncJobPhase.Completed;
            var resultText = DescribeResult(j, status);
            j.LastMessage = cleanupNote.Length > 0 ? $"{resultText} {cleanupNote}" : resultText;
        });
        RaiseFilesSaved(job);
        return true;
    }

    /// <summary>Deletes the job and its files from PC; returns a note appended to the summary on failure.</summary>
    private async Task<string> DeleteServerJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        try
        {
            await _client.DeleteJobAsync(jobId, cancellationToken).ConfigureAwait(false);
            return string.Empty;
        }
        catch (SyncApiException ex) when (ex.Kind == SyncApiErrorKind.NotFound)
        {
            // Already deleted (e.g. by server cleanup) — goal achieved.
            return string.Empty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return Text.Format(Sync.JobCleanupLeftOnPc, ex.Message);
        }
    }

    private async Task TransferFileAsync(JobState job, TrackFileDto file, CancellationToken cancellationToken)
    {
        if (job.IsHandled(file.FileName))
        {
            return;
        }

        try
        {
            if (await _library.ContainsAsync(job.LibraryFolder, file.FileName, file.SizeBytes, cancellationToken).ConfigureAwait(false))
            {
                Update(job, j =>
                {
                    j.MarkHandled(file.FileName);
                    j.SkippedFiles++;
                    j.LastMessage = Text.Format(Sync.JobTrackAlreadyInLibrary, file.FileName);
                });
                return;
            }

            Update(job, j => j.LastMessage = Text.Format(Sync.JobTrackDownloading, file.FileName));

            Directory.CreateDirectory(_options.TempDirectory);
            var tempPath = Path.Combine(_options.TempDirectory, $"{job.JobId:N}-{Guid.NewGuid():N}.part");
            try
            {
                bool saved;
                await using (var temp = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    await DownloadWithRetryAsync(job, file, temp, cancellationToken).ConfigureAwait(false);
                    temp.Seek(0, SeekOrigin.Begin);
                    saved = await _library.SaveAsync(temp, job.LibraryFolder, file.FileName, GetMimeType(file.FileName), cancellationToken)
                        .ConfigureAwait(false);
                }

                Update(job, j =>
                {
                    j.MarkHandled(file.FileName);
                    if (saved)
                    {
                        j.SavedFiles++;
                        j.LastMessage = Text.Format(Sync.JobTrackSaved, file.FileName);
                    }
                    else
                    {
                        j.SkippedFiles++;
                        j.LastMessage = Text.Format(Sync.JobTrackAlreadyInLibrary, file.FileName);
                    }
                });
            }
            finally
            {
                TryDelete(tempPath);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A single broken file does not halt the rest of the playlist (retries already ran).
            var error = $"{file.FileName}: {ex.Message}";
            Update(job, j =>
            {
                j.MarkHandled(file.FileName);
                j.FailedFiles++;
                j.FirstFileError ??= error;
                j.LastMessage = Text.Format(Sync.JobTrackSaveFailed, error);
            });
        }
    }

    /// <summary>
    /// Downloads a file into <paramref name="temp"/>, retrying transient errors with exponential backoff.
    /// After a dropped connection the temp file is kept so the next attempt resumes from its length
    /// (Range header in <see cref="ISyncApiClient.DownloadFileAsync"/>). On SHA-256 mismatch the file
    /// is truncated and re-downloaded from scratch.
    /// </summary>
    private async Task DownloadWithRetryAsync(JobState job, TrackFileDto file, FileStream temp, CancellationToken cancellationToken)
    {
        var retry = _options.DownloadRetry;
        var maxAttempts = Math.Max(1, retry.MaxAttempts);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _client.DownloadFileAsync(job.JobId, file.FileName, temp, file.Sha256, null, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (RetryPolicy.IsTransient(ex) && !cancellationToken.IsCancellationRequested)
            {
                if (attempt >= maxAttempts)
                {
                    throw new FileTransferException(
                        Text.Format(Sync.JobDownloadAttemptsExhausted, maxAttempts, ex.Message),
                        ex);
                }

                if (ex is SyncApiException { Kind: SyncApiErrorKind.ChecksumMismatch })
                {
                    temp.SetLength(0);
                }

                var delay = retry.GetDelay(attempt);
                var delaySeconds = delay.TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture);
                Update(job, j => j.LastMessage = Text.Format(
                    Sync.JobDownloadRetrying,
                    file.FileName,
                    delaySeconds,
                    attempt + 1,
                    maxAttempts));
                await _delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private sealed class FileTransferException(string message, Exception innerException) : Exception(message, innerException);

    private static string DescribeResult(JobState job, JobStatusResponse status)
    {
        if (status.Files.Count == 0)
        {
            return string.IsNullOrWhiteSpace(status.LastMessage)
                ? Sync.JobNoFilesPrepared
                : Text.Format(Sync.JobNoFilesPreparedWithReason, status.LastMessage);
        }

        var summary = job.FailedFiles > 0
            ? Text.Format(Sync.JobResultSummaryWithErrors, job.SavedFiles, job.SkippedFiles, job.FailedFiles, status.Files.Count)
            : Text.Format(Sync.JobResultSummary, job.SavedFiles, job.SkippedFiles, status.Files.Count);

        if (job.FirstFileError is { } firstError)
        {
            var errorNote = job.FailedFiles > 1
                ? Text.Format(Sync.JobResultFirstError, firstError)
                : Text.Format(Sync.JobResultSingleError, firstError);
            summary = $"{summary} {errorNote}";
        }

        return status.Status == JobStatus.Completed
            ? summary
            : $"{summary} {Text.Format(Sync.JobResultIncomplete, status.LastMessage)}";
    }

    private static string GetMimeType(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".mp3" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".aac" => "audio/aac",
            ".flac" => "audio/flac",
            ".opus" => "audio/opus",
            ".ogg" => "audio/ogg",
            ".wav" => "audio/wav",
            _ => "application/octet-stream"
        };

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Temporary file in app cache; the OS will eventually clean it up anyway.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void Update(JobState job, Action<JobState> change)
    {
        lock (_gate)
        {
            if (job.Phase == SyncJobPhase.Cancelled)
            {
                // A step that was under way when the user cancelled must not bring the job back.
                return;
            }

            change(job);
        }

        SyncForeground();
        OnChanged();
    }

    private void SyncForeground()
    {
        lock (_foregroundLock)
        {
            SyncNotificationState? nextState;
            var shouldStop = false;

            lock (_gate)
            {
                var snapshots = _jobs.Select(job => job.ToSnapshot()).ToList();
                nextState = SyncNotificationFormatter.Format(snapshots);
                if (nextState is null)
                {
                    if (!_foregroundActive)
                    {
                        return;
                    }

                    _foregroundActive = false;
                    _lastForegroundState = null;
                    shouldStop = true;
                }
                else
                {
                    if (_foregroundActive && Equals(_lastForegroundState, nextState))
                    {
                        return;
                    }

                    _foregroundActive = true;
                    _lastForegroundState = nextState;
                }
            }

            try
            {
                if (shouldStop)
                {
                    _foregroundService.Stop();
                }
                else if (nextState is not null)
                {
                    _foregroundService.StartOrUpdate(nextState);
                }
            }
            catch (Exception ex)
            {
                // ForegroundService/notification failure (e.g. OEM restrictions) must not abort downloads.
                System.Diagnostics.Debug.WriteLine($"SyncForegroundService error: {ex.Message}");
            }
        }
    }

    private void RaiseFilesSaved(JobState job)
    {
        if (job.SavedFiles > 0)
        {
            FilesSaved?.Invoke(this, job.LibraryFolder);
        }
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private sealed class JobState(Guid jobId, string url, DownloadEngine engine, string? folderName)
    {
        private readonly HashSet<string> _handled = new(StringComparer.Ordinal);

        // Not disposed: it has no timer, and a poll may still link to its token.
        private readonly CancellationTokenSource _cancel = new();

        public CancellationToken CancelToken => _cancel.Token;

        public Task CancelAsync() => _cancel.CancelAsync();

        public Guid JobId { get; } = jobId;
        public string Url { get; } = url;
        public DownloadEngine Engine { get; } = engine;
        public string? FolderName { get; } = folderName;

        /// <summary>Where the files go: the user's folder, or one of its own for each album and track.</summary>
        public string? LibraryFolder { get; } = folderName ?? LibraryMigrationPlan.BuildJobFolder(url);

        public SyncJobPhase Phase { get; set; } = SyncJobPhase.Processing;
        public JobStatus? ServerStatus { get; set; }
        public int TotalFiles { get; set; }
        public int ReadyFiles { get; set; }
        public int SavedFiles { get; set; }
        public int SkippedFiles { get; set; }
        public int FailedFiles { get; set; }
        public string LastMessage { get; set; } = Sync.JobSubmittedToServer;

        /// <summary>First file-save error — shown in the job summary.</summary>
        public string? FirstFileError { get; set; }

        public bool IsActive => Phase is SyncJobPhase.Processing or SyncJobPhase.Transferring;

        public bool IsHandled(string fileName)
        {
            lock (_handled)
            {
                return _handled.Contains(fileName);
            }
        }

        public void MarkHandled(string fileName)
        {
            lock (_handled)
            {
                _handled.Add(fileName);
            }
        }

        public SyncJobSnapshot ToSnapshot() => new(
            JobId, Url, Engine, FolderName, Phase, ServerStatus, TotalFiles, ReadyFiles,
            SavedFiles, SkippedFiles, FailedFiles, LastMessage);
    }
}
