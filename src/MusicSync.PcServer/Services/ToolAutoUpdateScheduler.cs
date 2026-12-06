using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Automatyczna aktualizacja narzędzi CLI według harmonogramu (sekcja <c>Tools:AutoUpdate</c>).
/// Pierwszy przebieg odbywa się po <see cref="ToolAutoUpdateOptions.StartupDelay"/> od startu serwera,
/// kolejne co <see cref="ToolAutoUpdateOptions.Interval"/>. Gdy <see cref="JobQueueService"/> ma zadanie
/// w kolejce albo w toku, przebieg czeka na zakończenie kolejki, żeby nie aktualizować yt-dlp/spotDL
/// w trakcie pobierania. Aktualizację wykonuje istniejący <see cref="ToolUpdateService"/>, dzięki czemu
/// ręczne <c>POST /api/tools/update</c> i harmonogram nie uruchamiają dwóch przebiegów naraz.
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
            throw new ArgumentOutOfRangeException(nameof(queuePollInterval), _queuePollInterval, "Odstęp sprawdzania kolejki musi być dodatni.");
        }
    }

    /// <summary>
    /// Data następnej automatycznej próby (widoczna też w <c>GET /api/tools/update/status</c>);
    /// <c>null</c>, gdy automatyczna aktualizacja jest wyłączona.
    /// </summary>
    public DateTimeOffset? NextRunAtUtc { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            NextRunAtUtc = null;
            _updates.SetNextAutomaticRun(null);
            _logger.LogInformation("Automatyczna aktualizacja narzędzi jest wyłączona (Tools:AutoUpdate:Enabled = false).");
            return;
        }

        var nextRunAtUtc = _time.GetUtcNow() + _options.StartupDelay;
        SetNextRun(nextRunAtUtc);
        _logger.LogInformation(
            "Automatyczna aktualizacja narzędzi włączona: pierwsza próba {FirstRun:O}, kolejne co {Interval}.",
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
                // Błąd pojedynczej aktualizacji nie może zatrzymać serwera ani dalszych przebiegów.
                _logger.LogError(ex, "Automatyczna aktualizacja narzędzi nie powiodła się; następna próba według harmonogramu.");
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
    /// Jeden przebieg harmonogramu: czeka na zwolnienie kolejki pobrań i zleca aktualizację.
    /// Gdy aktualizacja już trwa (np. zlecona ręcznie), nie uruchamia drugiej.
    /// </summary>
    public async Task RunScheduledAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
        {
            return;
        }

        if (_jobQueue.HasJobInProgress)
        {
            _logger.LogInformation("Automatyczna aktualizacja narzędzi odłożona: kolejka pobrań ma zadanie w toku.");
            while (_jobQueue.HasJobInProgress)
            {
                SetNextRun(_time.GetUtcNow() + _queuePollInterval);
                await Task.Delay(_queuePollInterval, _time, cancellationToken).ConfigureAwait(false);
            }

            _logger.LogInformation("Kolejka pobrań jest pusta — wykonuję odłożoną automatyczną aktualizację narzędzi.");
        }

        if (_updates.TryStartAutomatic())
        {
            _logger.LogInformation("Zlecono automatyczną aktualizację narzędzi (yt-dlp i spotDL).");
        }
        else
        {
            _logger.LogInformation("Automatyczna aktualizacja narzędzi pominięta: aktualizacja już trwa.");
        }
    }

    private void SetNextRun(DateTimeOffset nextRunAtUtc)
    {
        NextRunAtUtc = nextRunAtUtc;
        _updates.SetNextAutomaticRun(nextRunAtUtc);
    }
}
