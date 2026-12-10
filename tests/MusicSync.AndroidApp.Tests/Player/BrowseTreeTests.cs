using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Services.Player;
using MusicSync.AndroidApp.Tests.Localization;

namespace MusicSync.AndroidApp.Tests.Player;

public sealed class BrowseTreeTests
{
    private const string Running = "https://open.spotify.com/playlist/RUN";
    private const string Empty = "https://open.spotify.com/playlist/EMPTY";
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 20, 0, 0, TimeSpan.Zero);

    // t1 „Akord” i t3 „Żółw” w playliście biegowej, t2 „Brak” bez pliku, t4 „Cisza” tylko w „Wszystkich utworach”.
    private static PlayerLibrary Library()
    {
        var index = new LibraryIndex();
        index.UpsertTrack(new LibraryTrackEntry("t1", "t1.mp3", "Akord", ["Banda"], null, 100));
        index.UpsertTrack(new LibraryTrackEntry("t2", "t2.mp3", "Brak", ["Nikt"], null, 100));
        index.UpsertTrack(new LibraryTrackEntry("t3", "t3.mp3", "Żółw", ["Zespół"], null, 100));
        index.UpsertTrack(new LibraryTrackEntry("t4", "t4.mp3", "Cisza", ["Solo"], null, 100));
        index.UpsertPlaylist(new SyncedPlaylistEntry(Running, "Biegowe", ["t3", "t2", "t1"]));
        index.UpsertPlaylist(new SyncedPlaylistEntry(Empty, "Pusta", ["t2"]));
        return PlayerLibraryBuilder.Build(index, new FakeResolver("t2.mp3"));
    }

    private static PlaybackHistoryEntry Played(PlaybackHistoryItemKind kind, string id) => new(kind, id, id, null, Now);

    [Fact]
    public void Root_has_recent_playlists_and_all_tracks_in_this_order()
    {
        var children = BrowseTree.GetChildren(BrowseTree.RootId, Library(), [])!;

        Assert.Equal([BrowseTree.RecentId, BrowseTree.PlaylistsId, BrowseTree.AllTracksId], children.Select(c => c.MediaId));
        Assert.Equal(["Recently played", "Playlists", "All tracks"], children.Select(c => c.Title));
        Assert.All(children, c => Assert.True(c.IsBrowsable));
        Assert.False(children[0].IsPlayable);
        Assert.False(children[1].IsPlayable);
        // "All tracks" is also playable immediately.
        Assert.True(children[2].IsPlayable);
        Assert.Equal("3 tracks", children[2].Subtitle);

        using (new UiCultureScope("pl-PL"))
        {
            var polishChildren = BrowseTree.GetChildren(BrowseTree.RootId, Library(), [])!;
            Assert.Equal(["Ostatnio odtwarzane", "Playlisty", "Wszystkie utwory"], polishChildren.Select(c => c.Title));
            Assert.Equal("Ostatnio odtwarzane", BrowseTree.GetItem(BrowseTree.RecentId, Library(), [])!.Title);
        }
    }

    [Fact]
    public void Playlists_keep_library_order_and_playlist_without_files_is_browsable_but_not_playable()
    {
        var playlists = BrowseTree.GetChildren(BrowseTree.PlaylistsId, Library(), [])!;

        Assert.Equal(["Biegowe", "Pusta"], playlists.Select(p => p.Title));
        Assert.Equal(BrowseTree.PlaylistNodeId(Running), playlists[0].MediaId);
        Assert.True(playlists[0].IsPlayable);
        Assert.Equal("2 tracks", playlists[0].Subtitle);
        Assert.True(playlists[1].IsBrowsable);
        Assert.False(playlists[1].IsPlayable);
        Assert.Equal("0 tracks", playlists[1].Subtitle);
    }

    [Fact]
    public void Playlist_children_are_its_tracks_with_files_in_playlist_order_and_playing_one_plays_the_playlist_from_it()
    {
        var library = Library();
        var tracks = BrowseTree.GetChildren(BrowseTree.PlaylistNodeId(Running), library, [])!;

        Assert.Equal(["Żółw", "Akord"], tracks.Select(t => t.Title));
        Assert.All(tracks, t => Assert.True(t.IsPlayable && !t.IsBrowsable));
        Assert.Equal("Banda", tracks[1].Subtitle);

        var request = BrowseTree.ResolvePlay(tracks[1].MediaId, library)!;
        Assert.Equal(Running, request.Playlist!.Id);
        Assert.Equal("t1", request.StartTrackId);
        Assert.Null(request.Track);
    }

    [Fact]
    public void All_tracks_lists_every_playable_track_alphabetically()
    {
        var tracks = BrowseTree.GetChildren(BrowseTree.AllTracksId, Library(), [])!;

        Assert.Equal(["Akord", "Cisza", "Żółw"], tracks.Select(t => t.Title));
    }

    [Fact]
    public void Recent_maps_history_to_playlists_and_single_tracks_skipping_unknown_missing_and_duplicates()
    {
        var library = Library();
        var history = new[]
        {
            Played(PlaybackHistoryItemKind.Track, "t4"),
            Played(PlaybackHistoryItemKind.Playlist, Running + "?si=abc"),
            Played(PlaybackHistoryItemKind.Track, "t2"),          // bez pliku
            Played(PlaybackHistoryItemKind.Playlist, "https://open.spotify.com/playlist/GONE"),
            Played(PlaybackHistoryItemKind.Track, "t4"),          // powtórka
        };

        var recent = BrowseTree.GetChildren(BrowseTree.RecentId, library, history)!;

        Assert.Equal([BrowseTree.TrackNodeId("t4"), BrowseTree.PlaylistNodeId(Running)], recent.Select(r => r.MediaId));
        // Utwór z historii gra sam, a nie całą bibliotekę.
        var request = BrowseTree.ResolvePlay(recent[0].MediaId, library)!;
        Assert.Null(request.Playlist);
        Assert.Equal("t4", request.Track!.TrackId);
    }

    [Fact]
    public void Empty_library_gives_empty_folders_and_nothing_to_play()
    {
        var library = PlayerLibraryBuilder.Build(new LibraryIndex(), new FakeResolver());

        Assert.Equal(3, BrowseTree.GetChildren(BrowseTree.RootId, library, [])!.Count);
        Assert.Empty(BrowseTree.GetChildren(BrowseTree.RecentId, library, [])!);
        Assert.Empty(BrowseTree.GetChildren(BrowseTree.PlaylistsId, library, [])!);
        Assert.Empty(BrowseTree.GetChildren(BrowseTree.AllTracksId, library, [])!);
        Assert.False(BrowseTree.GetItem(BrowseTree.AllTracksId, library, [])!.IsPlayable);
        Assert.Null(BrowseTree.ResolvePlay(BrowseTree.AllTracksId, library));
        Assert.Null(BrowseTree.ResolveSearchPlay(null, library));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nieznany")]
    [InlineData("playlist|")]
    [InlineData("playlist|https://open.spotify.com/playlist/GONE")]
    [InlineData("track|")]
    [InlineData("track||")]
    [InlineData("track||nie-ma")]
    public void Unknown_or_malformed_ids_give_no_children_no_item_and_nothing_to_play(string? id)
    {
        var library = Library();

        Assert.Null(BrowseTree.GetChildren(id, library, []));
        Assert.Null(BrowseTree.GetItem(id, library, []));
        Assert.Null(BrowseTree.ResolvePlay(id, library));
    }

    [Fact]
    public void Track_without_file_cannot_be_played_even_by_its_id()
    {
        var library = Library();

        Assert.Null(BrowseTree.ResolvePlay(BrowseTree.TrackNodeId("t2", Running), library));
        Assert.Null(BrowseTree.GetItem(BrowseTree.TrackNodeId("t2"), library, []));
    }

    [Fact]
    public void Track_id_with_a_context_it_does_not_belong_to_falls_back_to_the_single_track()
    {
        var request = BrowseTree.ResolvePlay(BrowseTree.TrackNodeId("t4", Running), Library())!;

        Assert.Null(request.Playlist);
        Assert.Equal("t4", request.Track!.TrackId);
    }

    [Fact]
    public void Items_are_found_by_id_with_the_same_data_as_in_lists()
    {
        var library = Library();

        var playlist = BrowseTree.GetItem(BrowseTree.PlaylistNodeId(Running), library, [])!;
        Assert.Equal("Biegowe", playlist.Title);
        Assert.Equal(BrowseNodeKind.Playlist, playlist.Kind);

        var track = BrowseTree.GetItem(BrowseTree.TrackNodeId("t1", Running), library, [])!;
        Assert.Equal("Akord", track.Title);
        Assert.Equal(Running, track.Playlist!.Id);

        Assert.Equal("Recently played", BrowseTree.GetItem(BrowseTree.RecentId, library, [])!.Title);
        Assert.Same(BrowseTree.Root, BrowseTree.GetItem(BrowseTree.RootId, library, []));
    }

    [Fact]
    public void Search_lists_playlists_first_then_tracks_with_files_only()
    {
        var library = Library();

        var results = BrowseTree.Search("b", library);

        // „Biegowe” (playlista), potem „Akord” (Banda); „Brak” (Nikt) nie ma pliku.
        Assert.Equal(["Biegowe", "Akord"], results.Select(r => r.Title));
        Assert.Equal(BrowseNodeKind.Playlist, results[0].Kind);
        Assert.Equal(BrowseTree.TrackNodeId("t1"), results[1].MediaId);
    }

    [Fact]
    public void Voice_search_plays_matching_playlist_else_track_and_empty_query_plays_all_tracks()
    {
        var library = Library();

        Assert.Equal(Running, BrowseTree.ResolveSearchPlay("biegowe", library)!.Playlist!.Id);
        Assert.Equal("t3", BrowseTree.ResolveSearchPlay("zolw", library)!.Track!.TrackId);
        Assert.True(BrowseTree.ResolveSearchPlay("  ", library)!.Playlist!.IsAllTracks);
        // Pasuje tylko playlista bez plików i utwór bez pliku — nie ma czego grać.
        Assert.Null(BrowseTree.ResolveSearchPlay("brak", library));
        Assert.Null(BrowseTree.ResolveSearchPlay("pusta", library));
    }

    [Theory]
    [InlineData(0, 2, new[] { 0, 1 })]
    [InlineData(1, 2, new[] { 2, 3 })]
    [InlineData(2, 2, new[] { 4 })]
    [InlineData(3, 2, new int[0])]
    [InlineData(-1, 2, new[] { 0, 1, 2, 3, 4 })]
    [InlineData(0, 0, new[] { 0, 1, 2, 3, 4 })]
    [InlineData(int.MaxValue, int.MaxValue, new int[0])]
    public void Pages_slice_the_list_and_invalid_paging_returns_everything(int page, int pageSize, int[] expected)
    {
        Assert.Equal(expected, BrowseTree.Page([0, 1, 2, 3, 4], page, pageSize));
    }

    [Theory]
    [InlineData(0, "0 tracks")]
    [InlineData(1, "1 track")]
    [InlineData(2, "2 tracks")]
    [InlineData(4, "4 tracks")]
    [InlineData(5, "5 tracks")]
    [InlineData(12, "12 tracks")]
    [InlineData(14, "14 tracks")]
    [InlineData(22, "22 tracks")]
    [InlineData(112, "112 tracks")]
    [InlineData(123, "123 tracks")]
    public void Track_count_label_uses_english_plural_forms(int count, string expected)
    {
        Assert.Equal(expected, BrowseTree.TrackCountLabel(count));
    }

    [Theory]
    [InlineData(0, "0 utworów")]
    [InlineData(1, "1 utwór")]
    [InlineData(2, "2 utwory")]
    [InlineData(4, "4 utwory")]
    [InlineData(5, "5 utworów")]
    [InlineData(12, "12 utworów")]
    [InlineData(14, "14 utworów")]
    [InlineData(22, "22 utwory")]
    [InlineData(112, "112 utworów")]
    [InlineData(123, "123 utwory")]
    public void Track_count_label_uses_polish_plural_forms(int count, string expected)
    {
        using var _ = new UiCultureScope("pl-PL");
        Assert.Equal(expected, BrowseTree.TrackCountLabel(count));
    }

    private sealed class FakeResolver(params string[] missing) : ITrackFileResolver
    {
        public ResolvedTrackFile Resolve(LibraryTrackEntry track) =>
            new("/music/" + track.FileName, !missing.Contains(track.FileName));
    }
}
