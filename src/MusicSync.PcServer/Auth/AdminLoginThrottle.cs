namespace MusicSync.PcServer.Auth;

/// <summary>
/// Slows down guessing of the admin password and the setup code. After <see cref="MaxFailuresPerClient"/> failed
/// attempts from one address within <see cref="Window"/> that address is locked out for <see cref="LockoutDuration"/>;
/// after <see cref="MaxFailuresOverall"/> failures from all addresses together every login is locked out for the same
/// time (guessing from many addresses). A successful login clears the failures of that address.
/// </summary>
public sealed class AdminLoginThrottle(TimeProvider? timeProvider = null)
{
    public const int MaxFailuresPerClient = 5;
    public const int MaxFailuresOverall = 20;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private const string Everyone = "*";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>When the client may try again, or null when it may try now.</summary>
    public DateTimeOffset? LockedUntil(string client)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            var until = Latest(LockedUntilLocked(Key(client), now), LockedUntilLocked(Everyone, now));
            return until;
        }
    }

    public void RecordFailure(string client)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            Add(Key(client), now, MaxFailuresPerClient);
            Add(Everyone, now, MaxFailuresOverall);
        }
    }

    public void RecordSuccess(string client)
    {
        lock (_gate)
        {
            _entries.Remove(Key(client));
        }
    }

    private void Add(string key, DateTimeOffset now, int limit)
    {
        if (!_entries.TryGetValue(key, out var entry) || now - entry.FirstFailure > Window)
        {
            entry = new Entry(now, 0, null);
        }

        entry = entry with { Failures = entry.Failures + 1 };
        if (entry.Failures >= limit)
        {
            entry = new Entry(now, 0, now + LockoutDuration);
        }

        _entries[key] = entry;
        if (_entries.Count > 10_000)
        {
            // Many addresses: forget the oldest records rather than grow without limit.
            foreach (var stale in _entries.Where(e => e.Value.LockedUntil is null && now - e.Value.FirstFailure > Window).Select(e => e.Key).ToList())
            {
                _entries.Remove(stale);
            }
        }
    }

    private DateTimeOffset? LockedUntilLocked(string key, DateTimeOffset now) =>
        _entries.TryGetValue(key, out var entry) && entry.LockedUntil is { } until && until > now ? until : null;

    private static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : a > b ? a : b;

    private static string Key(string? client) => string.IsNullOrWhiteSpace(client) ? "unknown" : client;

    private sealed record Entry(DateTimeOffset FirstFailure, int Failures, DateTimeOffset? LockedUntil);
}
