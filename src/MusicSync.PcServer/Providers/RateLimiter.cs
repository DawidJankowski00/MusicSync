namespace MusicSync.PcServer.Providers;

/// <summary>
/// Abstrakcja zegara i opóźnień używana przez <see cref="RateLimiter"/>, umożliwiająca deterministyczne testy.
/// </summary>
public interface IRateLimitClock
{
    DateTimeOffset UtcNow { get; }

    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default);
}

/// <summary>
/// Produkcyjna implementacja <see cref="IRateLimitClock"/> oparta na zegarze systemowym i <see cref="Task.Delay"/>.
/// </summary>
public sealed class SystemRateLimitClock : IRateLimitClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default) =>
        Task.Delay(delay, cancellationToken);
}

/// <summary>
/// Generator wartości losowych z zakresu [0, 1) dla losowego odstępu między utworami.
/// </summary>
public interface IRateLimitRandom
{
    double NextDouble();
}

/// <summary>
/// Domyślna implementacja <see cref="IRateLimitRandom"/> oparta na <see cref="Random.Shared"/>.
/// </summary>
public sealed class SystemRateLimitRandom : IRateLimitRandom
{
    public double NextDouble() => Random.Shared.NextDouble();
}

/// <summary>
/// Zakres losowego opóźnienia między kolejnymi wywołaniami pobierania w silniku Spotify Direct.
/// Domyślnie 3–8 s, żeby ograniczyć ryzyko blokady konta przez limity tempa.
/// </summary>
public sealed class RateLimitOptions
{
    public TimeSpan MinDelay { get; init; } = TimeSpan.FromSeconds(3);

    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(8);

    public void Validate()
    {
        if (MinDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(MinDelay), MinDelay, "Minimalne opóźnienie nie może być ujemne.");
        }

        if (MaxDelay < MinDelay)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxDelay), MaxDelay, "Maksymalne opóźnienie nie może być mniejsze niż minimalne.");
        }
    }
}

/// <summary>
/// Wymusza sekwencyjne wykonywanie operacji (1 utwór naraz) oraz losowy odstęp czasowy między kolejnymi wywołaniami.
/// </summary>
public sealed class RateLimiter : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly RateLimitOptions _options;
    private readonly IRateLimitClock _clock;
    private readonly IRateLimitRandom _random;
    private DateTimeOffset? _lastCompletedAt;

    public RateLimiter(
        RateLimitOptions? options = null,
        IRateLimitClock? clock = null,
        IRateLimitRandom? random = null)
    {
        _options = options ?? new RateLimitOptions();
        _options.Validate();
        _clock = clock ?? new SystemRateLimitClock();
        _random = random ?? new SystemRateLimitRandom();
    }

    public TimeSpan SampleDelay()
    {
        var ratio = Math.Clamp(_random.NextDouble(), 0.0, 1.0);
        var minTicks = _options.MinDelay.Ticks;
        var spanTicks = _options.MaxDelay.Ticks - minTicks;
        var offsetTicks = (long)Math.Round(spanTicks * ratio);
        return TimeSpan.FromTicks(minTicks + offsetTicks);
    }

    public async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        // Oczekiwanie na semafor przed blokiem try gwarantuje brak nadmiarowego Release przy anulowaniu WaitAsync.
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_lastCompletedAt is { } lastCompleted)
            {
                var targetDelay = SampleDelay();
                var elapsed = _clock.UtcNow - lastCompleted;
                if (elapsed < TimeSpan.Zero)
                {
                    elapsed = TimeSpan.Zero;
                }

                var remaining = targetDelay - elapsed;
                if (remaining > TimeSpan.Zero)
                {
                    await _clock.DelayAsync(remaining, cancellationToken).ConfigureAwait(false);
                }
            }

            try
            {
                return await action(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // Znacznik czasu zapisujemy dopiero po faktycznym uruchomieniu akcji (nie po anulowaniu podczas opóźnienia).
                _lastCompletedAt = _clock.UtcNow;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}
