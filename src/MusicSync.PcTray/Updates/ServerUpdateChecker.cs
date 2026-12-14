namespace MusicSync.PcTray.Updates;

public enum UpdateCheckStatus
{
    /// <summary>A newer stable release with a verified-download-ready installer exists.</summary>
    UpdateAvailable,

    /// <summary>The running version is the latest one (or newer).</summary>
    UpToDate,

    /// <summary>A local 0.0.0 build: never offered an update, the network is not asked.</summary>
    DevelopmentBuild,

    /// <summary>The latest release is a draft or a pre-release.</summary>
    NoStableRelease,

    /// <summary>HTTP 404: no published release yet, or the repository is not public.</summary>
    NotFound,

    /// <summary>GitHub rate limit for anonymous clients (403/429).</summary>
    RateLimited,

    /// <summary>No network, a timeout or a server error.</summary>
    NetworkError,

    /// <summary>The latest release lacks the installer or SHA256SUMS.txt, or its tag is malformed.</summary>
    InvalidRelease
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    ReleaseVersion Current,
    ServerRelease? Release = null,
    string? Detail = null)
{
    public bool IsUpdateAvailable => Status == UpdateCheckStatus.UpdateAvailable && Release is not null;
}

/// <summary>Compares the running version with the latest stable release. Never throws, except on the caller's cancellation.</summary>
public sealed class ServerUpdateChecker
{
    private readonly IServerReleaseSource _source;

    public ServerUpdateChecker(IServerReleaseSource source, ReleaseVersion current)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        Current = current;
    }

    public ReleaseVersion Current { get; }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (Current.IsDevelopment)
        {
            return new UpdateCheckResult(UpdateCheckStatus.DevelopmentBuild, Current);
        }

        ReleaseLookup lookup;
        try
        {
            lookup = await _source.GetLatestAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A broken source must not take the tray app down: report it like a network failure.
            return new UpdateCheckResult(UpdateCheckStatus.NetworkError, Current, Detail: ex.Message);
        }

        return lookup.Status switch
        {
            ReleaseLookupStatus.Found when lookup.Release is { } release && release.Version > Current =>
                new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, Current, release),
            ReleaseLookupStatus.Found => new UpdateCheckResult(UpdateCheckStatus.UpToDate, Current, lookup.Release),
            ReleaseLookupStatus.NoStableRelease => new UpdateCheckResult(UpdateCheckStatus.NoStableRelease, Current, Detail: lookup.Detail),
            ReleaseLookupStatus.NotFound => new UpdateCheckResult(UpdateCheckStatus.NotFound, Current, Detail: lookup.Detail),
            ReleaseLookupStatus.RateLimited => new UpdateCheckResult(UpdateCheckStatus.RateLimited, Current, Detail: lookup.Detail),
            ReleaseLookupStatus.InvalidRelease => new UpdateCheckResult(UpdateCheckStatus.InvalidRelease, Current, Detail: lookup.Detail),
            _ => new UpdateCheckResult(UpdateCheckStatus.NetworkError, Current, Detail: lookup.Detail)
        };
    }
}

/// <summary>
/// Automatic checks: one at start, then one per <see cref="DefaultInterval"/>, while the setting allows it.
/// The setting is read before every check, so turning it off takes effect without a restart.
/// </summary>
public sealed class ServerUpdateScheduler
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromDays(1);

    private readonly ServerUpdateChecker _checker;
    private readonly Func<bool> _isEnabled;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeSpan _interval;

    /// <param name="isEnabled">Reads the "check automatically" setting (in the app: <c>ServerSettingsStore.LoadUpdateSettings</c>).</param>
    /// <param name="delay">Waiting between checks; <see cref="Task.Delay(TimeSpan, CancellationToken)"/> by default, a fake in tests.</param>
    public ServerUpdateScheduler(
        ServerUpdateChecker checker,
        Func<bool> isEnabled,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        TimeSpan? interval = null)
    {
        _checker = checker ?? throw new ArgumentNullException(nameof(checker));
        _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        _delay = delay ?? Task.Delay;
        _interval = interval ?? DefaultInterval;
        if (_interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), _interval, "The interval must be positive.");
        }
    }

    /// <summary>Raised after every automatic check with its result.</summary>
    public event Action<UpdateCheckResult>? Checked;

    /// <summary>Runs until <paramref name="cancellationToken"/> is cancelled (then returns without an exception).</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (IsEnabledSafe())
                {
                    var result = await _checker.CheckAsync(cancellationToken).ConfigureAwait(false);
                    Checked?.Invoke(result);
                }

                await _delay(_interval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private bool IsEnabledSafe()
    {
        try
        {
            return _isEnabled();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // An unreadable settings file: keep the default (checks on) rather than stop updating for good.
            return true;
        }
    }
}
