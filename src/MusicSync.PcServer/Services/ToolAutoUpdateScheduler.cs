using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Automatic CLI tools update on a schedule (section <c>Tools:AutoUpdate</c>).
/// The first run happens <see cref="ToolAutoUpdateOptions.StartupDelay"/> after the server starts,
/// the next ones every <see cref="ToolAutoUpdateOptions.Interval"/>. When <see cref="JobQueueService"/> has a job
/// queued or running, the run waits for the queue to finish, so yt-dlp/spotDL are not updated
/// during a download. The existing <see cref="ToolUpdateService"/> does the update, so a manual
/// <c>POST /api/tools/update</c> and the schedule never start two runs at once.
/// </summary>
public sealed class ToolAutoUpdateScheduler : BackgroundService
{
    private static readonly TimeSpan DefaultQueuePollInterval = TimeSpan.FromSeconds(30);

    private readonly ToolUpdateService _updates;
    private readonly JobQueueService _jobQueue;
    private readonly ToolAutoUpdateOptions _options;
    private readonly TimeProvider _time;
    private readonly TimeSpan _queuePollInterval;
    private readonly ILogger<ToolAutoUpdateScheduler> _logger;

    public ToolAutoUpdateScheduler(
        ToolUpdateService updates,
        JobQueueService jobQueue,
        IOptions<ToolAutoUpdateOptions> options,
        TimeProvider? timeProvider = null,
        TimeSpan? queuePollInterval = null,
        ILogger<ToolAutoUpdateScheduler>? logger = null)
    {
        _updates = updates ?? throw new ArgumentNullException(nameof(updates));
        _jobQueue = jobQueue ?? throw new ArgumentNullException(nameof(jobQueue));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _time = timeProvider ?? TimeProvider.System;
        _queuePollInterval = queuePollInterval ?? DefaultQueuePollInterval;
        _logger = logger ?? NullLogger<ToolAutoUpdateScheduler>.Instance;

        if (_queuePollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(queuePollInterval), _queuePollInterval, "The queue check interval must be positive.");
        }
    }

    /// <summary>
    /// Date of the next automatic attempt (also shown in <c>GET /api/tools/update/status</c>);
    /// <c>null</c> when the automatic update is turned off.
    /// </summary>
    public DateTimeOffset? NextRunAtUtc { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            NextRunAtUtc = null;
            _updates.SetNextAutomaticRun(null);
            _logger.LogInformation(
                OperatingSystem.IsWindows()
                    ? "Automatic tools update is turned off (Tools:AutoUpdate:Enabled = false)."
                    : "Automatic tools update is off on this system: yt-dlp, spotDL and FFmpeg come from the system or " +
                      "the container image, so update those instead (Tools:AutoUpdate:Enabled = true turns it on).");
            return;
        }

        var nextRunAtUtc = _time.GetUtcNow() + _options.StartupDelay;
        SetNextRun(nextRunAtUtc);
        _logger.LogInformation(
            "Automatic tools update is on: first attempt {FirstRun:O}, then every {Interval}.",
            nextRunAtUtc,
            _options.Interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var wait = nextRunAtUtc - _time.GetUtcNow();
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, _time, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await RunScheduledAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // A failed update must not stop the server or the next runs.
                _logger.LogError(ex, "Automatic tools update failed; the next attempt follows the schedule.");
            }

            if (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            nextRunAtUtc = _time.GetUtcNow() + _options.Interval;
            SetNextRun(nextRunAtUtc);
        }
    }

    /// <summary>
    /// One run of the schedule: waits until the download queue is free and starts the update.
    /// When an update is already running (e.g. started by hand), it does not start a second one.
    /// </summary>
    public async Task RunScheduledAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
        {
            return;
        }

        if (_jobQueue.HasJobInProgress)
        {
            _logger.LogInformation("Automatic tools update postponed: the download queue has a job in progress.");
            while (_jobQueue.HasJobInProgress)
            {
                SetNextRun(_time.GetUtcNow() + _queuePollInterval);
                await Task.Delay(_queuePollInterval, _time, cancellationToken).ConfigureAwait(false);
            }

            _logger.LogInformation("The download queue is empty — running the postponed automatic tools update.");
        }

        if (_updates.TryStartAutomatic())
        {
            _logger.LogInformation("Started the automatic tools update (yt-dlp and spotDL).");
        }
        else
        {
            _logger.LogInformation("Automatic tools update skipped: an update is already running.");
        }
    }

    private void SetNextRun(DateTimeOffset nextRunAtUtc)
    {
        NextRunAtUtc = nextRunAtUtc;
        _updates.SetNextAutomaticRun(nextRunAtUtc);
    }
}
