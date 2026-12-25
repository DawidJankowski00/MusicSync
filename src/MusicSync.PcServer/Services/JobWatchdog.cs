using System.Diagnostics;
using MusicSync.PcServer.Providers;

namespace MusicSync.PcServer.Services;

/// <summary>Which time limit a job has reached.</summary>
internal enum JobLimit
{
    None,
    NoProgress,
    MaxDuration
}

/// <summary>
/// Measures how long one running job has made no progress and how long it has run. Progress is a line from the engine
/// or a change of the files in the job folder.
/// </summary>
internal sealed class JobWatchdog(JobQueueOptions options, string workingDirectory)
{
    private readonly Lock _gate = new();
    private readonly TimeSpan _noProgressLimit = TimeSpan.FromMinutes(options.NoProgressMinutes);
    private readonly TimeSpan _durationLimit = TimeSpan.FromHours(options.MaxHours);
    private readonly TimeSpan _longestStep = options.CheckInterval * 2;
    private long _lastCheck = Stopwatch.GetTimestamp();
    private TimeSpan _idle;
    private TimeSpan _running;
    private bool _reported;
    private DateTime _lastReportUtc = DateTime.MinValue;
    private (int Count, long Bytes) _files = Measure(workingDirectory);

    /// <summary>The engine wrote a line.</summary>
    public void Reported()
    {
        lock (_gate)
        {
            _reported = true;
            _lastReportUtc = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Adds the time since the last check. A step much longer than the check interval means that the computer slept,
    /// so it does not count as a silence of the engine.
    /// </summary>
    public JobLimit Check()
    {
        var now = Stopwatch.GetTimestamp();
        var step = Stopwatch.GetElapsedTime(_lastCheck, now);
        _lastCheck = now;
        step = step < _longestStep ? step : _longestStep;

        var files = Measure(workingDirectory);
        lock (_gate)
        {
            _running += step;
            _idle = _reported || files != _files ? TimeSpan.Zero : _idle + step;
            _reported = false;
            _files = files;
        }

        if (_durationLimit > TimeSpan.Zero && _running >= _durationLimit)
        {
            return JobLimit.MaxDuration;
        }

        return _noProgressLimit > TimeSpan.Zero && _idle >= _noProgressLimit ? JobLimit.NoProgress : JobLimit.None;
    }

    /// <summary>
    /// Files the engine has probably not finished: still open in another process (seen on Windows only), or changed after
    /// the last line of the engine, which writes one after every finished track. Must be called before the engine is stopped.
    /// </summary>
    public IReadOnlyList<string> FindUnfinishedFiles()
    {
        DateTime lastReportUtc;
        lock (_gate)
        {
            lastReportUtc = _lastReportUtc;
        }

        try
        {
            return [.. new DirectoryInfo(workingDirectory)
                .EnumerateFiles()
                .Where(file => file.LastWriteTimeUtc > lastReportUtc || IsOpenElsewhere(file.FullName))
                .Select(file => file.FullName)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsOpenElsewhere(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static (int Count, long Bytes) Measure(string directory)
    {
        try
        {
            var count = 0;
            var bytes = 0L;
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                count++;
                bytes += file.Length;
            }

            return (count, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file renamed or deleted by the engine during the count: that is a change too.
            return (-1, Stopwatch.GetTimestamp());
        }
    }

    /// <summary>Passes the progress on and notes the time of it.</summary>
    public IProgress<DownloadProgress> Wrap(IProgress<DownloadProgress> inner) => new WatchedProgress(this, inner);

    private sealed class WatchedProgress(JobWatchdog watchdog, IProgress<DownloadProgress> inner) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value)
        {
            watchdog.Reported();
            inner.Report(value);
        }
    }
}

/// <summary>A job was stopped because it reached a time limit.</summary>
internal sealed class JobLimitReachedException(JobLimit limit, IReadOnlyList<string> unfinishedFiles)
    : Exception($"The job reached its time limit ({limit}).")
{
    public JobLimit Limit { get; } = limit;

    public IReadOnlyList<string> UnfinishedFiles { get; } = unfinishedFiles;
}
