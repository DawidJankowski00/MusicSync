using MusicSync.PcServer.Providers;

namespace MusicSync.PcServer.Tests.SpotifyDirect;

internal sealed class FakeRateLimitClock : IRateLimitClock
{
    private readonly Lock _gate = new();
    private DateTimeOffset _utcNow = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public List<TimeSpan> RecordedDelays { get; } = [];

    public Func<TimeSpan, CancellationToken, Task>? OnDelayAsync { get; init; }

    public DateTimeOffset UtcNow
    {
        get
        {
            lock (_gate)
            {
                return _utcNow;
            }
        }
    }

    public void Advance(TimeSpan duration)
    {
        lock (_gate)
        {
            _utcNow = _utcNow.Add(duration);
        }
    }

    public async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (OnDelayAsync is not null)
        {
            await OnDelayAsync(delay, cancellationToken).ConfigureAwait(false);
        }

        lock (_gate)
        {
            RecordedDelays.Add(delay);
            _utcNow = _utcNow.Add(delay);
        }
    }
}

internal sealed class SequenceRateLimitRandom(params double[] values) : IRateLimitRandom
{
    private readonly Lock _gate = new();
    private readonly double[] _values = values.Length > 0 ? values : [0.5];
    private int _index;

    public double NextDouble()
    {
        lock (_gate)
        {
            var value = _values[_index % _values.Length];
            _index++;
            return value;
        }
    }
}
