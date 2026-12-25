using System.Collections.Concurrent;
using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Resources;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Thread-safe job state in memory, with a check of the allowed status changes. The texts it writes itself use the language
/// of the caller: the request that creates the job, then the queue, which works in the language of the phone that created it.
/// </summary>
public sealed class JobStateStore
{
    private sealed class JobEntry(CreateJobRequest request, string workingDirectory)
    {
        public Lock Gate { get; } = new();
        public CreateJobRequest Request { get; } = request;
        public string WorkingDirectory { get; } = workingDirectory;
        public JobStatus Status { get; set; } = JobStatus.Queued;
        public int TotalFiles { get; set; }
        public int ReadyFiles { get; set; }
        public string LastMessage { get; set; } = ServerMessages.JobQueued;
        public List<TrackFileDto> Files { get; set; } = [];
        public bool DeleteRequested { get; set; }
        public CancellationTokenSource? RunCts { get; set; }
    }

    private readonly ConcurrentDictionary<Guid, JobEntry> _entries = new();

    public JobStatusResponse CreateQueued(Guid jobId, CreateJobRequest request, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);

        var entry = new JobEntry(request, workingDirectory);
        if (!_entries.TryAdd(jobId, entry))
        {
            throw new InvalidOperationException($"Job '{jobId}' already exists.");
        }

        return CreateSnapshot(jobId, entry);
    }

    public bool TryGetStatus(Guid jobId, out JobStatusResponse? status)
    {
        if (!_entries.TryGetValue(jobId, out var entry))
        {
            status = null;
            return false;
        }

        lock (entry.Gate)
        {
            status = CreateSnapshot(jobId, entry);
            return true;
        }
    }

    public bool TryGetRequest(Guid jobId, out CreateJobRequest? request, out string? workingDirectory)
    {
        if (!_entries.TryGetValue(jobId, out var entry))
        {
            request = null;
            workingDirectory = null;
            return false;
        }

        request = entry.Request;
        workingDirectory = entry.WorkingDirectory;
        return true;
    }

    public string? GetWorkingDirectory(Guid jobId) =>
        _entries.TryGetValue(jobId, out var entry) ? entry.WorkingDirectory : null;

    public IReadOnlyList<JobStatusResponse> ListAll()
    {
        var list = new List<JobStatusResponse>();
        foreach (var pair in _entries)
        {
            lock (pair.Value.Gate)
            {
                list.Add(CreateSnapshot(pair.Key, pair.Value));
            }
        }

        return list;
    }

    public bool TryStartRunning(
        Guid jobId,
        CancellationTokenSource runCts,
        out CreateJobRequest? request,
        out string? workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(runCts);

        if (!_entries.TryGetValue(jobId, out var entry))
        {
            request = null;
            workingDirectory = null;
            return false;
        }

        lock (entry.Gate)
        {
            if (entry.DeleteRequested || entry.Status != JobStatus.Queued)
            {
                request = null;
                workingDirectory = null;
                return false;
            }

            entry.Status = JobStatus.Running;
            entry.LastMessage = ServerCulture.Format(ServerMessages.JobStarting, entry.Request.Engine);
            entry.RunCts = runCts;
            request = entry.Request;
            workingDirectory = entry.WorkingDirectory;
            return true;
        }
    }

    public void MarkRunning(Guid jobId, string message)
    {
        var entry = GetRequiredEntry(jobId);

        lock (entry.Gate)
        {
            if (entry.Status != JobStatus.Queued)
            {
                throw new InvalidOperationException(
                    $"Cannot transition job '{jobId}' from {entry.Status} to {JobStatus.Running}.");
            }

            entry.Status = JobStatus.Running;
            entry.LastMessage = message ?? string.Empty;
        }
    }

    public void UpdateProgress(Guid jobId, DownloadProgress progress, List<TrackFileDto>? files = null)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (!_entries.TryGetValue(jobId, out var entry))
        {
            return;
        }

        lock (entry.Gate)
        {
            if (entry.Status != JobStatus.Running)
            {
                return;
            }

            entry.TotalFiles = Math.Max(0, progress.TotalFiles);
            entry.ReadyFiles = Math.Max(0, progress.ReadyFiles);
            entry.LastMessage = progress.LastMessage ?? string.Empty;

            if (files is not null)
            {
                entry.Files = [.. files];
            }
        }
    }

    public bool TryComplete(
        Guid jobId,
        JobStatus terminalStatus,
        int totalFiles,
        string lastMessage,
        List<TrackFileDto> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        ValidateTerminalStatus(terminalStatus);

        if (!_entries.TryGetValue(jobId, out var entry))
        {
            return false;
        }

        lock (entry.Gate)
        {
            if (entry.Status != JobStatus.Running)
            {
                return false;
            }

            ApplyCompletion(entry, terminalStatus, totalFiles, lastMessage, files);
            return true;
        }
    }

    public void Complete(
        Guid jobId,
        JobStatus terminalStatus,
        int totalFiles,
        string lastMessage,
        List<TrackFileDto> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        ValidateTerminalStatus(terminalStatus);

        var entry = GetRequiredEntry(jobId);

        lock (entry.Gate)
        {
            if (entry.Status != JobStatus.Running)
            {
                throw new InvalidOperationException(
                    $"Cannot transition job '{jobId}' from {entry.Status} to {terminalStatus}.");
            }

            ApplyCompletion(entry, terminalStatus, totalFiles, lastMessage, files);
        }
    }

    public bool FinishRunAndCheckDelete(Guid jobId, out string? workingDirectory)
    {
        if (!_entries.TryGetValue(jobId, out var entry))
        {
            workingDirectory = null;
            return false;
        }

        lock (entry.Gate)
        {
            entry.RunCts = null;
            if (entry.DeleteRequested)
            {
                workingDirectory = entry.WorkingDirectory;
                return true;
            }

            workingDirectory = null;
            return false;
        }
    }

    public bool TryBeginDelete(
        Guid jobId,
        out string? workingDirectory,
        out CancellationTokenSource? runningCts,
        out bool deferredToRunner)
    {
        if (!_entries.TryGetValue(jobId, out var entry))
        {
            workingDirectory = null;
            runningCts = null;
            deferredToRunner = false;
            return false;
        }

        lock (entry.Gate)
        {
            entry.DeleteRequested = true;
            if (entry.Status == JobStatus.Running)
            {
                deferredToRunner = true;
                runningCts = entry.RunCts;
                workingDirectory = null;
                return true;
            }

            deferredToRunner = false;
            runningCts = null;
            workingDirectory = entry.WorkingDirectory;
            return true;
        }
    }

    public void AbortDelete(Guid jobId)
    {
        if (!_entries.TryGetValue(jobId, out var entry))
        {
            return;
        }

        lock (entry.Gate)
        {
            entry.DeleteRequested = false;
        }
    }

    public void DeleteEntryIfPresent(Guid jobId) => _entries.TryRemove(jobId, out _);

    public bool TryRemove(Guid jobId, out string? workingDirectory)
    {
        if (_entries.TryRemove(jobId, out var entry))
        {
            workingDirectory = entry.WorkingDirectory;
            return true;
        }

        workingDirectory = null;
        return false;
    }

    private JobEntry GetRequiredEntry(Guid jobId) =>
        _entries.TryGetValue(jobId, out var entry)
            ? entry
            : throw new KeyNotFoundException($"Job '{jobId}' was not found.");

    private static void ValidateTerminalStatus(JobStatus terminalStatus)
    {
        if (terminalStatus is not (JobStatus.Completed or JobStatus.PartiallyCompleted or JobStatus.Failed))
        {
            throw new ArgumentOutOfRangeException(
                nameof(terminalStatus),
                terminalStatus,
                "Terminal job status must be Completed, PartiallyCompleted or Failed.");
        }
    }

    private static void ApplyCompletion(
        JobEntry entry,
        JobStatus terminalStatus,
        int totalFiles,
        string lastMessage,
        List<TrackFileDto> files)
    {
        entry.Status = terminalStatus;
        entry.Files = [.. files];
        entry.ReadyFiles = files.Count;
        entry.TotalFiles = Math.Max(totalFiles, files.Count);
        entry.LastMessage = lastMessage ?? string.Empty;
    }

    private static JobStatusResponse CreateSnapshot(Guid jobId, JobEntry entry) =>
        new(
            jobId,
            entry.Status,
            entry.TotalFiles,
            entry.ReadyFiles,
            entry.LastMessage,
            [.. entry.Files]);
}
