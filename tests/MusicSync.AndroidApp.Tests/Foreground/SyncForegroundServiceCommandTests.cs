using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp.Tests.Foreground;

/// <summary>
/// Wybór akcji intencji usługi pierwszego planu. Zatrzymanie musi być rozpoznane jako
/// <see cref="SyncNotificationFormatter.ActionStop"/>, bo tylko wtedy usługa zdąży wywołać
/// <c>startForeground</c> przed <c>StopSelf</c> — inaczej Android zabija aplikację wyjątkiem
/// <c>ForegroundServiceDidNotStartInTimeException</c>.
/// </summary>
public sealed class SyncForegroundServiceCommandTests
{
    [Fact]
    public void Stop_action_is_recognised()
    {
        Assert.Equal(
            SyncForegroundCommand.Stop,
            SyncForegroundIntents.CommandFromAction(SyncNotificationFormatter.ActionStop));
    }

    [Theory]
    [InlineData(SyncNotificationFormatter.ActionStartOrUpdate)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("com.musicsync.app.action.UNKNOWN")]
    public void Start_and_unknown_actions_start_or_update(string? action)
    {
        Assert.Equal(
            SyncForegroundCommand.StartOrUpdate,
            SyncForegroundIntents.CommandFromAction(action));
    }

    [Fact]
    public void Stop_action_differs_from_start_action()
    {
        Assert.NotEqual(SyncNotificationFormatter.ActionStartOrUpdate, SyncNotificationFormatter.ActionStop);
    }
}
