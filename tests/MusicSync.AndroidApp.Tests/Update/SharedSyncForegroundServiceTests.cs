using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp.Tests.Update;

/// <summary>Jedno powiadomienie ForegroundService dla zadań i aktualizacji playlist.</summary>
public sealed class SharedSyncForegroundServiceTests
{
    private readonly RecordingForeground _inner = new();

    [Fact]
    public void Notification_stays_until_both_jobs_and_playlist_update_finish()
    {
        var shared = new SharedSyncForegroundService(_inner);

        shared.Jobs.StartOrUpdate(State("jobs"));
        shared.Playlists.StartOrUpdate(State("playlists"));
        shared.Playlists.Stop();
        shared.Jobs.Stop();

        Assert.Equal(["start:jobs", "start:playlists", "start:jobs", "stop"], _inner.Calls);
    }

    [Fact]
    public void Stop_from_an_owner_that_never_started_does_not_hide_the_other()
    {
        var shared = new SharedSyncForegroundService(_inner);

        shared.Playlists.StartOrUpdate(State("playlists"));
        shared.Jobs.Stop();

        Assert.Equal(["start:playlists"], _inner.Calls);

        shared.Playlists.Stop();
        Assert.Equal("stop", _inner.Calls[^1]);
    }

    [Fact]
    public void Playlist_update_stops_its_notification_when_done()
    {
        var shared = new SharedSyncForegroundService(_inner);
        shared.Jobs.StartOrUpdate(State("jobs"));

        shared.Playlists.Stop();

        Assert.Equal(["start:jobs"], _inner.Calls);
    }

    private static SyncNotificationState State(string text) => new("MusicSync", text, 0, 1, true);
}
