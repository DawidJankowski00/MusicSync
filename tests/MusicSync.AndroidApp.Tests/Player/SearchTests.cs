using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Services.Player;

namespace MusicSync.AndroidApp.Tests.Player;

public sealed class SearchTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "MusicSync-MS41-Search-" + Guid.NewGuid().ToString("N"));
    private readonly PlayerLibrary _library;

    public SearchTests()
    {
        var allDir = Path.Combine(_tempRoot, "All");
        Directory.CreateDirectory(allDir);
        File.WriteAllBytes(Path.Combine(allDir, "zolw.mp3"), [1]);
        File.WriteAllBytes(Path.Combine(allDir, "lodz.mp3"), [1]);
        File.WriteAllBytes(Path.Combine(allDir, "wszystkie.mp3"), [1]);

        var index = new LibraryIndex();
        index.UpsertTrack(new LibraryTrackEntry("t1", "zolw.mp3", "Żółw", ["Jan Kowalski"]));
        index.UpsertTrack(new LibraryTrackEntry("t2", "lodz.mp3", "Łódź nocą", ["Marek Żółciński"]));
        index.UpsertTrack(new LibraryTrackEntry("t3", "wszystkie.mp3", "ĄĘĆŁŃÓŚŹŻ", ["Artysta Test"]));
        index.UpsertTrack(new LibraryTrackEntry("t4", "brak-zolwia.mp3", "Żółwik bez pliku", ["Zaginiony"]));

        index.UpsertPlaylist(new SyncedPlaylistEntry("https://open.spotify.com/playlist/P1", "Żółte Lato", ["t1", "t2"]));
        index.UpsertPlaylist(new SyncedPlaylistEntry("https://open.spotify.com/playlist/P2", "Łódzkie Klasyki", ["t2"]));

        _library = PlayerLibraryBuilder.Build(index, allDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void Search_ignores_polish_diacritics_and_case_including_l_stroke()
    {
        var zolw = LibrarySearch.Search(_library, "zolw");
        Assert.Equal(["t1", "t4"], zolw.Tracks.Select(t => t.TrackId).ToArray());

        var lodz = LibrarySearch.Search(_library, "LODZ");
        Assert.Single(lodz.Playlists);
        Assert.Equal("Łódzkie Klasyki", lodz.Playlists[0].Name);
        Assert.Single(lodz.Tracks);
        Assert.Equal("t2", lodz.Tracks[0].TrackId);

        var allPolish = LibrarySearch.Search(_library, "aeclnoszz");
        Assert.Equal("t3", Assert.Single(allPolish.Tracks).TrackId);
    }

    [Fact]
    public void Search_groups_playlists_and_tracks_and_matches_artists_and_multi_word_queries()
    {
        var artistMatch = LibrarySearch.Search(_library, "zolcinski");
        Assert.Empty(artistMatch.Playlists);
        Assert.Equal("t2", Assert.Single(artistMatch.Tracks).TrackId);

        var combined = LibrarySearch.Search(_library, "zolw kowalski");
        Assert.Equal("t1", Assert.Single(combined.Tracks).TrackId);

        var playlistAndTrack = LibrarySearch.Search(_library, "zol");
        Assert.Equal(["Żółte Lato"], playlistAndTrack.Playlists.Select(p => p.Name).ToArray());
        Assert.Equal(["t1", "t2", "t4"], playlistAndTrack.Tracks.Select(t => t.TrackId).ToArray());
    }

    [Fact]
    public void Blank_query_returns_empty_and_missing_tracks_can_be_excluded()
    {
        Assert.True(LibrarySearch.Search(_library, "   ").IsEmpty);
        Assert.True(LibrarySearch.Search(_library, null).IsEmpty);

        var onlyPlayable = LibrarySearch.Search(_library, "zolw", includeMissingTracks: false);
        Assert.Equal("t1", Assert.Single(onlyPlayable.Tracks).TrackId);
    }
}
