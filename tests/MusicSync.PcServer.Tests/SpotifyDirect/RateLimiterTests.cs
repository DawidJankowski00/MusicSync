using MusicSync.PcServer.Providers;

namespace MusicSync.PcServer.Tests.SpotifyDirect;

/// <summary>Testy sekwencyjności i losowych opóźnień dla <see cref="RateLimiter"/>.</summary>
public sealed class RateLimiterTests
{
    [Fact]
    public async Task First_execution_runs_without_delay()
    {
        var clock = new FakeRateLimitClock();
        var random = new SequenceRateLimitRandom(0.5);
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, random);

        var result = await limiter.ExecuteAsync(_ => Task.FromResult(42));

        Assert.Equal(42, result);
        Assert.Empty(clock.RecordedDelays);
    }

    [Fact]
    public async Task Consecutive_executions_wait_random_delay_within_default_3_to_8_seconds_range()
    {
        var clock = new FakeRateLimitClock();
        // 0.0 -> 3.0 s, 0.5 -> 5.5 s, 1.0 -> 8.0 s
        var random = new SequenceRateLimitRandom(0.0, 0.5, 1.0);
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, random);

        for (var i = 0; i < 4; i++)
        {
            await limiter.ExecuteAsync(_ => Task.FromResult(i));
        }

        Assert.Equal(3, clock.RecordedDelays.Count);
        Assert.Equal(TimeSpan.FromSeconds(3), clock.RecordedDelays[0]);
        Assert.Equal(TimeSpan.FromSeconds(5.5), clock.RecordedDelays[1]);
        Assert.Equal(TimeSpan.FromSeconds(8), clock.RecordedDelays[2]);
        Assert.All(clock.RecordedDelays, delay =>
            Assert.InRange(delay, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8)));
    }

    [Fact]
    public async Task Delay_respects_custom_configured_min_and_max_bounds()
    {
        var clock = new FakeRateLimitClock();
        var random = new SequenceRateLimitRandom(0.25, 0.75);
        var options = new RateLimitOptions
        {
            MinDelay = TimeSpan.FromSeconds(10),
            MaxDelay = TimeSpan.FromSeconds(14)
        };
        using var limiter = new RateLimiter(options, clock, random);

        await limiter.ExecuteAsync(_ => Task.FromResult(1));
        await limiter.ExecuteAsync(_ => Task.FromResult(2));
        await limiter.ExecuteAsync(_ => Task.FromResult(3));

        Assert.Equal(
            [TimeSpan.FromSeconds(11), TimeSpan.FromSeconds(13)],
            clock.RecordedDelays);
    }

    [Fact]
    public async Task Elapsed_time_since_previous_completion_reduces_remaining_delay()
    {
        var clock = new FakeRateLimitClock();
        var random = new SequenceRateLimitRandom(0.4); // 3 + 0.4 * 5 = 5 s
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, random);

        await limiter.ExecuteAsync(_ => Task.FromResult(1));
        clock.Advance(TimeSpan.FromSeconds(2));
        await limiter.ExecuteAsync(_ => Task.FromResult(2));

        Assert.Single(clock.RecordedDelays);
        Assert.Equal(TimeSpan.FromSeconds(3), clock.RecordedDelays[0]);
    }

    [Fact]
    public async Task Concurrent_executions_run_strictly_sequentially_one_at_a_time()
    {
        var clock = new FakeRateLimitClock();
        var random = new SequenceRateLimitRandom(0.2, 0.6, 0.8, 0.4);
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, random);

        var activeCount = 0;
        var maxActiveCount = 0;
        var completedCount = 0;

        var tasks = Enumerable.Range(0, 5)
            .Select(_ => Task.Run(() => limiter.ExecuteAsync(async __ =>
            {
                var current = Interlocked.Increment(ref activeCount);
                maxActiveCount = Math.Max(maxActiveCount, current);

                // Celowe oddanie wątku, aby bez semafora równoległe wywołania weszły do środka jednocześnie.
                await Task.Delay(15);

                Interlocked.Decrement(ref activeCount);
                return Interlocked.Increment(ref completedCount);
            })))
            .ToArray();

        await Task.WhenAll(tasks);

        Assert.Equal(5, completedCount);
        Assert.Equal(1, maxActiveCount);
        Assert.Equal(4, clock.RecordedDelays.Count);
        Assert.All(clock.RecordedDelays, delay =>
            Assert.InRange(delay, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8)));
    }

    [Fact]
    public async Task Cancellation_during_delay_propagates_and_releases_gate_without_recording_completion()
    {
        using var cts = new CancellationTokenSource();
        var clock = new FakeRateLimitClock
        {
            OnDelayAsync = (_, token) =>
            {
                cts.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }
        };
        var random = new SequenceRateLimitRandom(0.5);
        using var limiter = new RateLimiter(new RateLimitOptions(), clock, random);

        await limiter.ExecuteAsync(_ => Task.FromResult(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => limiter.ExecuteAsync(_ => Task.FromResult(2), cts.Token));

        // Kolejne wywołanie po anulowaniu powinno od razu przejąć semafor zamiast zawieszać się na zablokowanym zamku.
        using var verifyGateReleased = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var next = await limiter.ExecuteAsync(_ => Task.FromResult(3), verifyGateReleased.Token);

        Assert.Equal(3, next);
        Assert.Single(clock.RecordedDelays);
    }

    [Fact]
    public void Invalid_bounds_throw_ArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new RateLimiter(new RateLimitOptions
            {
                MinDelay = TimeSpan.FromSeconds(-1),
                MaxDelay = TimeSpan.FromSeconds(3)
            }));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new RateLimiter(new RateLimitOptions
            {
                MinDelay = TimeSpan.FromSeconds(9),
                MaxDelay = TimeSpan.FromSeconds(8)
            }));
    }
}
