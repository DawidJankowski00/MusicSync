using MusicSync.PcTray.Hosting;

namespace MusicSync.PcTray.Tests;

/// <summary>
/// Jedna kopia programu. Mutex należy do wątku, więc „druga kopia” działa w osobnym wątku, jak osobny proces.
/// Nazwy są losowe, żeby nie kolidować z prawdziwym programem właściciela.
/// </summary>
public sealed class SingleInstanceGuardTests
{
    private static string UniqueName() => @"Local\MusicSync.PcTray.Tests." + Guid.NewGuid().ToString("N");

    [Fact]
    public void Second_copy_cannot_start_while_first_is_running_and_can_after_it_exits()
    {
        var name = UniqueName();
        using var first = new SingleInstanceGuard(name);
        Assert.True(first.TryAcquire());

        Assert.False(RunOnOtherThread(() =>
        {
            using var second = new SingleInstanceGuard(name);
            return second.TryAcquire();
        }));

        first.Dispose();

        Assert.True(RunOnOtherThread(() =>
        {
            using var third = new SingleInstanceGuard(name);
            return third.TryAcquire();
        }));
    }

    [Fact]
    public void Second_copy_asks_the_first_one_to_show_itself()
    {
        var name = UniqueName();
        using var first = new SingleInstanceGuard(name);
        Assert.True(first.TryAcquire());
        using var activated = new ManualResetEventSlim();
        first.StartListening(activated.Set);

        var signalled = RunOnOtherThread(() =>
        {
            using var second = new SingleInstanceGuard(name);
            return !second.TryAcquire() && second.SignalExisting();
        });

        Assert.True(signalled);
        Assert.True(activated.Wait(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Signal_without_a_running_copy_returns_false()
    {
        using var lonely = new SingleInstanceGuard(UniqueName());

        Assert.False(lonely.SignalExisting());
    }

    private static bool RunOnOtherThread(Func<bool> action)
    {
        var result = false;
        var thread = new Thread(() => result = action());
        thread.Start();
        thread.Join();
        return result;
    }
}
