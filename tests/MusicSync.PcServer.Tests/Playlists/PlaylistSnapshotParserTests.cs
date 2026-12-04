using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Tests.Playlists;

public sealed class PlaylistSnapshotParserTests
{
    [Fact]
    public void Parse_orders_tracks_by_playlist_position_and_maps_every_field()
    {
        var snapshot = PlaylistSnapshotParser.Parse(SpotdlSaveFixtures.ThreeTracksOutOfOrder, SpotdlSaveFixtures.PlaylistUrl);

        Assert.Equal(SpotdlSaveFixtures.PlaylistUrl, snapshot.Url);
        Assert.Equal("Moja playlista nr 1", snapshot.Name);
        Assert.Equal(
            [SpotdlSaveFixtures.FirstId, SpotdlSaveFixtures.SecondId, SpotdlSaveFixtures.ThirdId],
            snapshot.Tracks.Select(t => t.TrackId));

        var first = snapshot.Tracks[0];
        Assert.Equal("Utwór Pierwszy - Remix", first.Title);
        Assert.Equal(["Artysta Pierwszy", "Gość"], first.Artists);
        Assert.Equal("Album Pierwszy", first.Album);
        Assert.Equal(98, first.DurationSeconds);

        var third = snapshot.Tracks[2];
        Assert.Equal("Utwór Trzeci (Łąka Mix)", third.Title);
        Assert.Equal(178, third.DurationSeconds);
    }

    [Fact]
    public void Parse_of_empty_playlist_returns_no_tracks_and_fallback_name()
    {
        var snapshot = PlaylistSnapshotParser.Parse("[]", SpotdlSaveFixtures.PlaylistUrl);

        Assert.Empty(snapshot.Tracks);
        Assert.Equal(PlaylistSnapshotParser.FallbackName, snapshot.Name);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"2\"")]
    [InlineData("1.5")]
    public void Parse_puts_tracks_without_numeric_list_position_after_numbered_ones(string position)
    {
        // spotDL: Song.list_position to Optional[int], więc w pliku może być null.
        var json = $$"""
            [
                {"name":"Bez pozycji","artists":["A"],"song_id":"{{SpotdlSaveFixtures.SecondId}}","list_position":{{position}}},
                {"name":"Pierwszy","artists":["A"],"song_id":"{{SpotdlSaveFixtures.FirstId}}","list_position":1}
            ]
            """;

        var snapshot = PlaylistSnapshotParser.Parse(json, SpotdlSaveFixtures.PlaylistUrl);

        Assert.Equal([SpotdlSaveFixtures.FirstId, SpotdlSaveFixtures.SecondId], snapshot.Tracks.Select(t => t.TrackId));
    }

    [Theory]
    [InlineData("""[{"name":"Bez ID","artists":["A"],"list_position":1}]""")]
    [InlineData("""[{"name":"Puste ID","artists":["A"],"song_id":"","list_position":1}]""")]
    [InlineData("""[{"name":"Za krótkie","artists":["A"],"song_id":"abc","list_position":1}]""")]
    [InlineData("""[{"name":"Plik lokalny","artists":["A"],"song_id":"spotify:local:a:b:c:1","list_position":1}]""")]
    public void Parse_rejects_track_without_valid_spotify_id(string json)
    {
        var ex = Assert.Throws<PlaylistReadException>(() => PlaylistSnapshotParser.Parse(json, SpotdlSaveFixtures.PlaylistUrl));

        Assert.Contains("identyfikatora Spotify", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""[{"name":"T","artists":[],"artist":"Z pola artist","song_id":"748InvlEYQiWTVFQN1okdX"}]""", "Z pola artist")]
    [InlineData("""[{"name":"T","artists":["  "],"song_id":"748InvlEYQiWTVFQN1okdX"}]""", PlaylistSnapshotParser.UnknownArtist)]
    [InlineData("""[{"name":"T","song_id":"748InvlEYQiWTVFQN1okdX"}]""", PlaylistSnapshotParser.UnknownArtist)]
    public void Parse_always_returns_at_least_one_artist(string json, string expectedArtist)
    {
        var track = Assert.Single(PlaylistSnapshotParser.Parse(json, SpotdlSaveFixtures.PlaylistUrl).Tracks);

        Assert.Equal([expectedArtist], track.Artists);
    }

    [Fact]
    public void Parse_leaves_missing_album_and_non_positive_duration_empty()
    {
        const string json = """[{"name":"T","artists":["A"],"song_id":"748InvlEYQiWTVFQN1okdX","album_name":"","duration":0}]""";

        var track = Assert.Single(PlaylistSnapshotParser.Parse(json, SpotdlSaveFixtures.PlaylistUrl).Tracks);

        Assert.Null(track.Album);
        Assert.Null(track.DurationSeconds);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"songs":[]}""")]
    [InlineData("""["tekst zamiast utworu"]""")]
    public void Parse_rejects_unexpected_file_shape(string json)
    {
        Assert.Throws<PlaylistReadException>(() => PlaylistSnapshotParser.Parse(json, SpotdlSaveFixtures.PlaylistUrl));
    }

    [Theory]
    [InlineData("https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC")]
    [InlineData("https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC?si=abc123&pt=x")]
    [InlineData("  https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC/  ")]
    [InlineData("https://open.spotify.com/intl-pl/playlist/6XrnWzz8pX8GdbAyceGoQC")]
    [InlineData("https://OPEN.SPOTIFY.COM/playlist/6XrnWzz8pX8GdbAyceGoQC")]
    public void TryGetCanonicalPlaylistUrl_accepts_playlist_links_and_strips_tracking(string url)
    {
        Assert.Equal(SpotdlSaveFixtures.PlaylistUrl, PlaylistSnapshotParser.TryGetCanonicalPlaylistUrl(url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("6XrnWzz8pX8GdbAyceGoQC")]
    [InlineData("http://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC")]
    [InlineData("https://example.com/playlist/6XrnWzz8pX8GdbAyceGoQC")]
    [InlineData("https://open.spotify.com/album/6XrnWzz8pX8GdbAyceGoQC")]
    [InlineData("https://open.spotify.com/track/6XrnWzz8pX8GdbAyceGoQC")]
    [InlineData("https://open.spotify.com/playlist/../../etc")]
    [InlineData("https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQ")]
    public void TryGetCanonicalPlaylistUrl_rejects_everything_else(string? url)
    {
        Assert.Null(PlaylistSnapshotParser.TryGetCanonicalPlaylistUrl(url));
    }
}
