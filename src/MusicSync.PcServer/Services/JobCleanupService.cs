using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>Settings of the safety net that cleans up old jobs (section <c>JobCleanup</c>).</summary>
public sealed class JobCleanupOptions
{
    public const string SectionName = "JobCleanup";

    /// <summary>
    /// After this many hours from its end, a job and its files are deleted from the PC, even if the phone did not take them.
    /// </summary>
    public double MaxAgeHours { get; set; } = 24;

    /// <summary>How often, in minutes, the server checks for old jobs.</summary>
    public double IntervalMinutes { get; set; } = 60;

    public TimeSpan MaxAge => TimeSpan.FromHours(MaxAgeHours);

    public TimeSpan Interval => TimeSpan.FromMinutes(IntervalMinutes);
}

/// <summary>
/// Safety net for the PC disk: usually the phone deletes the job itself (<c>DELETE /api/jobs/{id}</c>) after saving
/// all files, but when it does not (a file error, the phone offline), the files would stay forever.
/// Usuwa:
/// <list type="bullet">
/// <item>finished jobs (completed / partiallyCompleted / failed) older than <see cref="JobCleanupOptions.MaxAge"/>,
/// counted from the moment the cleanup first saw them finished (job state is only in memory);</item>
/// <item>orphaned job folders (name = job ID) that the server does not know — e.g. after a restart —
/// and whose last change is older than the same limit.</item>
/// </list>
/// Queued and running jobs are not touched; other folders in the working folder are not either.
/// </summary>
public sealed class JobCleanupService : BackgroundService
{
    private readonly JobQueueService _queue;
    private readonly JobStateStore _store;
    private readonly JobQueueOptions _queueOptions;
    private readonly JobCleanupOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<JobCleanupService> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, DateTimeOffset> _finishedSince = [];

    public JobCleanupService(
        JobQueueService queue,
        JobStateStore store,
        JobQueueOptions queueOptions,
        JobCleanupOptions options,
        TimeProvider? timeProvider = null,
        ILogger<JobCleanupService>? logger = null)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _queueOptions = queueOptions ?? throw new ArgumentNullException(nameof(queueOptions));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<JobCleanupService>.Instance;

        if (_options.MaxAge <= TimeSpan.Zero || _options.Interval <= TimeSpan.Zero)
        {
            throw new ArgumentException("JobCleanup:MaxAgeHours and JobCleanup:IntervalMinutes must be positive.", nameof(options));
        }
    }

    /// <summary>One cleanup pass; returns the number of deleted jobs and folders.</summary>
    public int RunOnce()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            return RemoveOldFinishedJobs(now) + RemoveOrphanedDirectories(now);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.Interval, _time);
        do
        {
            try
            {
                var removed = RunOnce();
                if (removed > 0)
                {
                    _logger.LogInformation("Cleanup deleted {Count} old jobs/folders from disk.", removed);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Cleaning up old jobs failed; will try again at the next pass.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private int RemoveOldFinishedJobs(DateTimeOffset now)
    {
        var removed = 0;
        var known = new HashSet<Guid>();

        foreach (var job in _store.ListAll())
        {
            known.Add(job.JobId);
            if (job.Status is JobStatus.Queued or JobStatus.Running)
            {
                _finishedSince.Remove(job.JobId);
                continue;
            }

            if (!_finishedSince.TryGetValue(job.JobId, out var since))
            {
                _finishedSince[job.JobId] = now;
                continue;
            }

            if (now - since < _options.MaxAge)
            {
                continue;
            }

            try
            {
                if (_queue.DeleteJob(job.JobId))
                {
                    removed++;
                    _finishedSince.Remove(job.JobId);
                    _logger.LogInformation("Deleted old job {JobId} (finished more than {Hours} h ago).", job.JobId, _options.MaxAgeHours);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not delete old job {JobId}; will try later.", job.JobId);
            }
        }

        // Jobs deleted in the meantime (e.g. by the phone) are no longer tracked.
        foreach (var gone in _finishedSince.Keys.Where(id => !known.Contains(id)).ToList())
        {
            _finishedSince.Remove(gone);
        }

        return removed;
    }

    private int RemoveOrphanedDirectories(DateTimeOffset now)
    {
        var root = _queueOptions.DownloadsDirectory;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return 0;
        }

        var removed = 0;
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            // Only job folders (name is an ID in the "N" format) that the server does not know.
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var jobId) ||
                _store.GetWorkingDirectory(jobId) is not null)
            {
                continue;
            }

            var lastChange = new DateTimeOffset(Directory.GetLastWriteTimeUtc(directory), TimeSpan.Zero);
            if (now - lastChange < _options.MaxAge)
            {
                continue;
            }

            try
            {
                Directory.Delete(directory, recursive: true);
                removed++;
                _logger.LogInformation("Deleted orphaned job folder {Directory}.", directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not delete orphaned folder {Directory}; will try later.", directory);
            }
        }

        return removed;
    }
}

public static class JobCleanupServiceCollectionExtensions
{
    /// <summary>Registers the cleanup of old jobs with settings from the <c>JobCleanup</c> section.</summary>
    public static IServiceCollection AddJobCleanup(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.GetSection(JobCleanupOptions.SectionName).Get<JobCleanupOptions>() ?? new JobCleanupOptions();
        services.AddSingleton(options);
        services.AddSingleton<JobCleanupService>();
        services.AddHostedService(sp => sp.GetRequiredService<JobCleanupService>());
        return services;
    }
}
