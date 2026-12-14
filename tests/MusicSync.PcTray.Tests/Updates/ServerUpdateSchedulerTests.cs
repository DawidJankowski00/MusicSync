using MusicSync.PcServer.Configuration;
using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray.Tests.Updates;

public sealed class ServerUpdateSchedulerTests : IDisposable
{
    private readonly TempDirectory _dir = new("musicsync-update-schedule-");

    public void Dispose() => _dir.Dispose();

    private sealed class CountingSource : IServerReleaseSource
    {
        public int Calls { get; private set; }

        public Task<ReleaseLookup> GetLatestAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new ReleaseLookup(ReleaseLookupStatus.Found, ReleaseSamples.Release()));
        }
    }

    /// <summary>A scheduler whose waits return at once and are recorded; after <paramref name="waitsBeforeStop"/> waits it is cancelled.</summary>
    private static ServerUpdateScheduler Create(
        IServerReleaseSource source,
        Func<bool> isEnabled,
        List<TimeSpan> delays,
        int waitsBeforeStop,
        CancellationTokenSource cts,
        Action<int>? onWait = null) =>
        new(
            new ServerUpdateChecker(source, new ReleaseVersion(1, 2, 0)),
            isEnabled,
            (interval, _) =>
            {
                delays.Add(interval);
                onWait?.Invoke(delays.Count);
                if (delays.Count >= waitsBeforeStop)
                {
                    cts.Cancel();
                    return Task.FromCanceled(cts.Token);
                }

                return Task.CompletedTask;
            });

    [Fact]
    public async Task Checks_at_start_and_then_once_a_day()
    {
        var source = new CountingSource();
        var delays = new List<TimeSpan>();
        using var cts = new CancellationTokenSource();
        var results = new List<UpdateCheckResult>();
        var scheduler = Create(source, () => true, delays, waitsBeforeStop: 3, cts);
        scheduler.Checked += results.Add;

        await scheduler.RunAsync(cts.Token);

        Assert.Equal(3, source.Calls);
        Assert.All(delays, d => Assert.Equal(TimeSpan.FromDays(1), d));
        Assert.All(results, r => Assert.Equal(UpdateCheckStatus.UpdateAvailable, r.Status));
    }

    [Fact]
    public async Task Turned_off_means_no_check_and_turning_it_off_later_stops_the_checks()
    {
        var source = new CountingSource();
        var delays = new List<TimeSpan>();
        using var cts = new CancellationTokenSource();
        var enabled = true;
        var scheduler = Create(source, () => enabled, delays, waitsBeforeStop: 4, cts, onWait: _ => enabled = false);

        await scheduler.RunAsync(cts.Token);

        Assert.Equal(1, source.Calls);
        Assert.Equal(4, delays.Count);
    }

    [Fact]
    public async Task The_setting_comes_from_the_settings_file()
    {
        var store = new ServerSettingsStore(_dir.Combine("appsettings.Local.json"));
        store.SaveUpdateSettings(new ServerUpdateSettings(AutoCheck: false));
        var source = new CountingSource();
        var delays = new List<TimeSpan>();
        using var cts = new CancellationTokenSource();
        var scheduler = Create(source, () => store.LoadUpdateSettings().AutoCheck, delays, waitsBeforeStop: 2, cts);

        await scheduler.RunAsync(cts.Token);

        Assert.Equal(0, source.Calls);
    }

    [Fact]
    public async Task Cancellation_ends_the_loop_without_an_exception()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var scheduler = new ServerUpdateScheduler(new ServerUpdateChecker(new CountingSource(), new ReleaseVersion(1, 2, 0)), () => true);

        await scheduler.RunAsync(cts.Token);
    }
}
