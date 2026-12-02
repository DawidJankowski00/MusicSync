using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>Ustawienia bezpiecznika sprzątającego stare zadania (sekcja <c>JobCleanup</c>).</summary>
public sealed class JobCleanupOptions
{
    public const string SectionName = "JobCleanup";

    /// <summary>
    /// Po tylu godzinach od zakończenia zadanie i jego pliki są usuwane z PC, nawet jeśli telefon ich nie odebrał.
    /// </summary>
    public double MaxAgeHours { get; set; } = 24;

    /// <summary>Co ile minut serwer sprawdza, czy są stare zadania.</summary>
    public double IntervalMinutes { get; set; } = 60;

    public TimeSpan MaxAge => TimeSpan.FromHours(MaxAgeHours);

    public TimeSpan Interval => TimeSpan.FromMinutes(IntervalMinutes);
}

/// <summary>
/// Bezpiecznik na dysk PC: zwykle telefon sam usuwa zadanie (<c>DELETE /api/jobs/{id}</c>) po zapisaniu
/// wszystkich plików, ale gdy tego nie zrobi (błąd pliku, telefon offline), pliki zostałyby na zawsze.
/// Usuwa:
/// <list type="bullet">
/// <item>zakończone zadania (completed / partiallyCompleted / failed) starsze niż <see cref="JobCleanupOptions.MaxAge"/>,
/// licząc od chwili, gdy sprzątanie pierwszy raz zobaczyło je zakończone (stan zadań jest tylko w pamięci);</item>
/// <item>osierocone foldery zadań (nazwa = identyfikator zadania), których serwer nie zna — np. po restarcie —
/// i których ostatnia zmiana jest starsza niż ten sam limit.</item>
/// </list>
/// Zadań w kolejce i w toku nie rusza; innych folderów w katalogu roboczym też nie.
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
            throw new ArgumentException("JobCleanup:MaxAgeHours i JobCleanup:IntervalMinutes muszą być dodatnie.", nameof(options));
        }
    }

    /// <summary>Jedno przejście sprzątania; zwraca liczbę usuniętych zadań i folderów.</summary>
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
                    _logger.LogInformation("Sprzątanie usunęło {Count} starych zadań/folderów z dysku.", removed);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Sprzątanie starych zadań nie powiodło się; spróbuję przy kolejnym przebiegu.");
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
                    _logger.LogInformation("Usunięto stare zadanie {JobId} (zakończone ponad {Hours} h temu).", job.JobId, _options.MaxAgeHours);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Nie udało się usunąć starego zadania {JobId}; spróbuję później.", job.JobId);
            }
        }

        // Zadania usunięte w międzyczasie (np. przez telefon) nie są już śledzone.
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
            // Tylko foldery zadań (nazwa to identyfikator w formacie „N”), których serwer nie zna.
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
                _logger.LogInformation("Usunięto osierocony folder zadania {Directory}.", directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Nie udało się usunąć osieroconego folderu {Directory}; spróbuję później.", directory);
            }
        }

        return removed;
    }
}

public static class JobCleanupServiceCollectionExtensions
{
    /// <summary>Rejestruje sprzątanie starych zadań z ustawieniami z sekcji <c>JobCleanup</c>.</summary>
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
