using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Services.Player;

namespace MusicSync.AndroidApp.Tests.Player;

public sealed class QueueControlTests
{
    private static PlayerTrack Track(string id) =>
        new(id, "Tytuł " + id, ["Wykonawca"], null, TimeSpan.FromSeconds(180), id + ".mp3", "/music/" + id + ".mp3", false);

    [Theory]
    // Gra albo buforuje z zamiarem grania → przycisk wstrzymuje.
    [InlineData(true, false, false, false)]
    // Wstrzymany przez użytkownika → wznawia.
    [InlineData(false, false, false, true)]
    // Koniec kolejki albo błąd (stan bezczynny) przy playWhenReady → wznawia od nowa.
    [InlineData(true, true, false, true)]
    // System wstrzymał (chwilowa utrata fokusu audio) → wznawia.
    [InlineData(true, false, true, true)]
    public void Toggle_pauses_while_playing_or_buffering_and_resumes_otherwise(
        bool playWhenReady, bool idleOrEnded, bool suppressed, bool expectedResume)
    {
        Assert.Equal(expectedResume, PlaybackToggle.ShouldResume(playWhenReady, idleOrEnded, suppressed));
    }

    [Fact]
    public void Repeat_set_on_an_empty_queue_carries_over_to_the_next_playlist_and_track()
    {
        var empty = PlaybackQueue.Empty.WithRepeat(PlaybackRepeatMode.Track);

        Assert.True(empty.IsEmpty);
        Assert.Equal(PlaybackRepeatMode.Track, empty.Repeat);

        var playlist = new PlayerPlaylist("PL1", "Playlista", "PL1", [Track("a"), Track("b")]);
        Assert.Equal(PlaybackRepeatMode.Track, PlaybackQueue.FromPlaylist(playlist, null, empty.Shuffle, empty.Repeat).Repeat);
        Assert.Equal(PlaybackRepeatMode.Track, PlaybackQueue.FromTrack(Track("c"), empty.Repeat).Repeat);
    }
}
