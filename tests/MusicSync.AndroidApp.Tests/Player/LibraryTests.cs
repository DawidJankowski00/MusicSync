using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Services.Player;

namespace MusicSync.AndroidApp.Tests.Player;

public sealed class LibraryTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "MusicSync-MS41-Library-" + Guid.NewGuid().ToString("N"));
    private readonly string _allDir;

    public LibraryTests()
    {
        _allDir = Path.Combine(_tempRoot, "All");
        Directory.CreateDirectory(_allDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Build_from_index_preserves_playlist_order_computes_totals_and_sorts_all_tracks_alphabetically()
    {
        var file1 = CreateAudioFile("01-zolw.mp3");
        var file2 = CreateAudioFile("02-akord.mp3");
        var file3 = CreateAudioFile("03-luzny.mp3");

        var index = new LibraryIndex();
        index.UpsertTrack(new LibraryTrackEntry("t1", "01-zolw.mp3", "Żółw", ["Zespół A", "Gość"], "Album 1", 125));
        index.UpsertTrack(new LibraryTrackEntry("t2", "02-akord.mp3", "Akord", ["Banda"], "Album 2", 95));
        index.UpsertTrack(new LibraryTrackEntry("t3", "03-luzny.mp3", "Łąka", ["Solo"], null, 60));
        index.UpsertPlaylist(new SyncedPlaylistEntry(
            "https://open.spotify.com/playlist/PL1?si=ignore",
            "Biegowe",
            ["t1", "t2"]));

        var store = new JsonLibraryIndexStore(Path.Combine(_tempRoot, "library-index.json"));
        await store.SaveAsync(index);

        var library = await PlayerLibraryBuilder.LoadAsync(store, _allDir);

        Assert.Single(library.Playlists);
        var playlist = library.Playlists[0];
        Assert.Equal("Biegowe", playlist.Name);
        Assert.Equal("https://open.spotify.com/playlist/PL1", playlist.Id);
        Assert.Equal(2, playlist.TrackCount);
        Assert.Equal(2, playlist.PlayableTrackCount);
        Assert.Equal(TimeSpan.FromSeconds(220), playlist.TotalDuration);
        Assert.Equal(["t1", "t2"], playlist.Tracks.Select(t => t.TrackId).ToArray());

        Assert.Equal("t1", playlist.Tracks[0].TrackId);
        Assert.Equal("Żółw", playlist.Tracks[0].Title);
        Assert.Equal("Zespół A, Gość", playlist.Tracks[0].ArtistsDisplay);
        Assert.Equal("Album 1", playlist.Tracks[0].Album);
        Assert.Equal(TimeSpan.FromSeconds(125), playlist.Tracks[0].Duration);
        Assert.Equal(file1, playlist.Tracks[0].FilePath);
        Assert.False(playlist.Tracks[0].IsFileMissing);

        // Wszystkie utwory: alfabetycznie po polsku wraz z utworem spoza playlisty (t3 = Łąka).
        Assert.True(library.AllTracks.IsAllTracks);
        Assert.Equal(PlayerLibrary.AllTracksPlaylistName, library.AllTracks.Name);
        Assert.Equal(["Akord", "Łąka", "Żółw"], library.Tracks.Select(t => t.Title).ToArray());
        Assert.Equal([file2, file3, file1], library.Tracks.Select(t => t.FilePath).ToArray());
        Assert.Empty(library.MissingTracks);
    }

    [Fact]
    public void Blank_title_falls_back_to_file_stem_and_negative_duration_becomes_null()
    {
        CreateAudioFile("NoTag - Track.mp3");

        var index = new LibraryIndex();
        index.UpsertTrack(new LibraryTrackEntry("t1", "NoTag - Track.mp3", "   ", [], " ", DurationSeconds: -5));

        var library = PlayerLibraryBuilder.Build(index, _allDir);

        var track = Assert.Single(library.Tracks);
        Assert.Equal("NoTag - Track", track.Title);
        Assert.Null(track.Album);
        Assert.Null(track.Duration);
        Assert.Equal(string.Empty, track.ArtistsDisplay);
        Assert.Equal(TimeSpan.Zero, library.AllTracks.TotalDuration);
    }

    [Fact]
    public void Missing_files_are_flagged_and_skipped_in_playable_queue_without_crashing_on_unknown_ids()
    {
        CreateAudioFile("a.mp3");
        CreateAudioFile("c.mp3");

        var index = new LibraryIndex();
        index.UpsertTrack(new LibraryTrackEntry("t1", "a.mp3", "Pierwszy", ["Artysta"], DurationSeconds: 100));
        index.UpsertTrack(new LibraryTrackEntry("t2", "brak.mp3", "Brakujący", ["Artysta"], DurationSeconds: 200));
        index.UpsertTrack(new LibraryTrackEntry("t3", "c.mp3", "Trzeci", ["Artysta"], DurationSeconds: 150));
        index.UpsertPlaylist(new SyncedPlaylistEntry(
            "https://open.spotify.com/playlist/PL2",
            "Mieszana",
            ["t1", "t2", "nieznany-id", "t3"]));

        var library = PlayerLibraryBuilder.Build(index, _allDir);

        var playlist = library.Playlists[0];
        Assert.Equal(3, playlist.TrackCount);
        Assert.Equal(2, playlist.PlayableTrackCount);
        Assert.Equal(1, playlist.MissingTrackCount);
        Assert.Equal(TimeSpan.FromSeconds(250), playlist.TotalDuration);

        var missing = Assert.Single(library.MissingTracks);
        Assert.Equal("t2", missing.TrackId);
        Assert.True(missing.IsFileMissing);
        Assert.False(missing.IsPlayable);

        var queueFromThird = playlist.BuildPlaybackQueue("t3");
        Assert.Equal(["t1", "t3"], queueFromThird.Tracks.Select(t => t.TrackId).ToArray());
        Assert.Equal(1, queueFromThird.StartIndex);

        var queueFromMissing = playlist.BuildPlaybackQueue("t2");
        Assert.Equal(0, queueFromMissing.StartIndex);
    }

    [Fact]
    public void Empty_or_all_missing_playlist_produces_empty_queue_with_start_index_minus_one()
    {
        var index = new LibraryIndex();
        index.UpsertTrack(new LibraryTrackEntry("t1", "missing.mp3", "Brak", ["A"], DurationSeconds: 100));
        index.UpsertPlaylist(new SyncedPlaylistEntry("https://open.spotify.com/playlist/EMPTY", "Pusta", ["t1"]));

        var library = PlayerLibraryBuilder.Build(index, _allDir);
        var queue = library.Playlists[0].BuildPlaybackQueue("t1");

        Assert.Empty(queue.Tracks);
        Assert.Equal(-1, queue.StartIndex);
    }

    [Fact]
    public void File_resolver_rejects_path_traversal_outside_library_all_directory()
    {
        var secretOutside = Path.Combine(_tempRoot, "secret.mp3");
        File.WriteAllBytes(secretOutside, [1, 2, 3]);

        var index = new LibraryIndex();
        index.UpsertTrack(new LibraryTrackEntry("escape1", "../secret.mp3", "Escape Unix", ["A"]));
        index.UpsertTrack(new LibraryTrackEntry("escape2", @"..\secret.mp3", "Escape Windows", ["A"]));

        var library = PlayerLibraryBuilder.Build(index, _allDir);

        Assert.Equal(2, library.MissingTracks.Count);
        Assert.All(library.Tracks, track =>
        {
            Assert.True(track.IsFileMissing);
            Assert.False(track.IsPlayable);
            Assert.Equal(string.Empty, track.FilePath);
        });
    }

    [Fact]
    public async Task Cover_art_fallback_is_deterministic_valid_hex_and_generates_monograms()
    {
        CreateAudioFile("song.mp3");
        var index = new LibraryIndex();
        index.UpsertTrack(new LibraryTrackEntry("t1", "song.mp3", "Cisza nocna", ["Ktoś"], Album: "Nocny album"));
        index.UpsertPlaylist(new SyncedPlaylistEntry("https://open.spotify.com/playlist/COV", "Wieczorne Bieganie", ["t1"]));

        var library = PlayerLibraryBuilder.Build(index, _allDir);
        ICoverArtSource covers = new FallbackCoverArtSource();

        var p1 = await covers.GetPlaylistCoverAsync(library.Playlists[0]);
        var p2 = await covers.GetPlaylistCoverAsync(library.Playlists[0]);
        var t1 = await covers.GetTrackCoverAsync(library.Tracks[0]);

        Assert.False(p1.HasImage);
        Assert.Equal(p1.FallbackColorHex, p2.FallbackColorHex);
        Assert.Matches("^#[0-9A-F]{6}$", p1.FallbackColorHex);
        Assert.Equal("WB", p1.FallbackMonogram);
        Assert.Matches("^#[0-9A-F]{6}$", t1.FallbackColorHex);
        Assert.Equal("CN", t1.FallbackMonogram);
        Assert.Equal("♪", CoverArtFallback.GetMonogram("   "));
        Assert.Equal("P", CoverArtFallback.GetMonogram("Playlista"));
    }

    private string CreateAudioFile(string fileName)
    {
        var path = Path.Combine(_allDir, fileName);
        File.WriteAllBytes(path, [0x49, 0x44, 0x33]);
        return path;
    }
}
