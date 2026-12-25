using MusicSync.AndroidApp.Media;
using MusicSync.AndroidApp.Services;
using static MusicSync.AndroidApp.Tests.Update.FakePlaylistServer;

namespace MusicSync.AndroidApp.Tests.Update;

/// <summary>Different Spotify tracks with the same artist and title never share a file in All.</summary>
public sealed class SameNameLibraryTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-same-name-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakePlaylistServer _server = new();
    private readonly RecordingTrackLibrary _library = new();
    private readonly PlaylistUpdateService _service;

    public SameNameLibraryTests()
    {
        _service = new PlaylistUpdateService(
            _server,
            new JsonLibraryIndexStore(IndexPath),
            _library,
            new RecordingPlaylistFiles(),
            new PlaylistUpdateOptions { TempDirectory = Path.Combine(_tempDir, "temp") },
            (_, _) => Task.CompletedTask);
        _server.SetPlaylist(Url('A'), "Albums", SameName("a1"));
        _server.SetPlaylist(Url('B'), "Remasters", SameName("b1"));
    }

    private string IndexPath => Path.Combine(_tempDir, "library-index.json");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Two_playlists_with_different_tracks_of_the_same_name_give_two_files()
    {
        await _service.AddPlaylistAsync(Url('A'));
        await _service.AddPlaylistAsync(Url('B'));

        var index = await LoadIndexAsync();
        Assert.Equal("X - Song.mp3", index.Tracks[Id("a1")].FileName);
        Assert.Equal($"X - Song [{Id("b1")}].mp3", index.Tracks[Id("b1")].FileName);
        Assert.Equal(2, _library.Files.Count);
    }

    [Fact]
    public async Task Deleting_the_second_playlist_with_its_tracks_keeps_the_file_of_the_first()
    {
        await _service.AddPlaylistAsync(Url('A'));
        await _service.AddPlaylistAsync(Url('B'));

        var result = await _service.DeletePlaylistAsync(Url('B'), deleteTracks: true);

        Assert.Equal(1, result.TracksDeleted);
        Assert.Equal(["X - Song.mp3"], _library.Files.Keys);
        Assert.Equal([Id("a1")], (await LoadIndexAsync()).Tracks.Keys);
    }

    [Fact]
    public async Task A_track_downloaded_again_replaces_its_own_file()
    {
        await _service.AddPlaylistAsync(Url('A'));
        await _service.AddPlaylistAsync(Url('B'));
        _library.Files.TryRemove($"X - Song [{Id("b1")}].mp3", out _);

        var results = await _service.UpdateAllAsync();

        Assert.Equal(1, results.Sum(r => r.DownloadedCount));
        Assert.Equal(["X - Song [" + Id("b1") + "].mp3", "X - Song.mp3"], _library.Files.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task In_an_index_damaged_by_an_older_version_a_shared_file_is_never_deleted()
    {
        await SaveDamagedIndexAsync();

        var result = await _service.DeletePlaylistAsync(Url('B'), deleteTracks: true);

        Assert.Equal((PlaylistDeletionOutcome.Deleted, 0, 0), (result.Outcome, result.TracksDeleted, result.TracksNotDeleted));
        Assert.Empty(_library.DeleteRequests);
        Assert.Equal([Id("a1")], (await LoadIndexAsync()).Tracks.Keys);
    }

    [Fact]
    public async Task A_shared_file_goes_with_the_last_playlist_that_uses_it()
    {
        await SaveDamagedIndexAsync();
        await _service.DeletePlaylistAsync(Url('B'), deleteTracks: true);

        await _service.DeletePlaylistAsync(Url('A'), deleteTracks: true);

        Assert.Equal(["X - Song.mp3"], _library.DeleteRequests);
        Assert.Empty((await LoadIndexAsync()).Tracks);
    }

    [Theory]
    [InlineData("X - Song.mp3", "X - Song.mp3", "X - Song [b1xxxxxxxxxxxxxxxxxxxx].mp3")]
    [InlineData("X - Song.mp3", "x - SONG.mp3", "x - SONG [b1xxxxxxxxxxxxxxxxxxxx].mp3")]
    [InlineData("X - Song_ Live.mp3", "X - Song: Live.mp3", "X - Song_ Live [b1xxxxxxxxxxxxxxxxxxxx].mp3")]
    [InlineData("X - Other.mp3", "X - Song.mp3", "X - Song.mp3")]
    public void The_name_is_compared_as_the_phone_stores_it(string taken, string fromPc, string expected)
    {
        var index = new LibraryIndex();
        index.UpsertTrack(Entry("a1", taken));

        Assert.Equal(expected, PlaylistTrackFileName.Choose(index, Id("b1"), fromPc));
    }

    [Fact]
    public void Own_file_is_used_again_unless_another_track_has_it_or_the_format_changed()
    {
        var index = new LibraryIndex();
        index.UpsertTrack(Entry("a1", "X - Song (1).mp3"));

        Assert.Equal("X - Song (1).mp3", PlaylistTrackFileName.Choose(index, Id("a1"), "X - Song.mp3"));
        Assert.Equal("X - Song.flac", PlaylistTrackFileName.Choose(index, Id("a1"), "X - Song.flac"));

        index.UpsertTrack(Entry("b1", "X - Song (1).mp3"));
        Assert.Equal("X - Song.mp3", PlaylistTrackFileName.Choose(index, Id("a1"), "X - Song.mp3"));
    }

    [Fact]
    public void A_long_name_is_shortened_but_the_id_stays()
    {
        var longName = new string('n', 200) + ".mp3";
        var index = new LibraryIndex();
        index.UpsertTrack(Entry("a1", MediaStoreNames.SanitizeFileName(longName)));

        var name = PlaylistTrackFileName.Choose(index, Id("b1"), longName);

        Assert.EndsWith($" [{Id("b1")}].mp3", name, StringComparison.Ordinal);
        Assert.Equal(name, MediaStoreNames.SanitizeFileName(name));
    }

    private static MusicSync.Shared.PlaylistTrackDto SameName(string seed) => new(Id(seed), "Song", ["X"], "Album", 200);

    private static LibraryTrackEntry Entry(string seed, string fileName) =>
        new(Id(seed), fileName, "Song", ["X"], "Album", 200, 1, "sha", DateTimeOffset.UnixEpoch);

    /// <summary>What versions up to 1.4.0 left: both tracks point to one file.</summary>
    private async Task SaveDamagedIndexAsync()
    {
        var index = new LibraryIndex();
        index.UpsertTrack(Entry("a1", "X - Song.mp3"));
        index.UpsertTrack(Entry("b1", "X - Song.mp3"));
        index.UpsertPlaylist(new SyncedPlaylistEntry(Url('A'), "Albums", [Id("a1")], DateTimeOffset.UnixEpoch, 1, 0, "Albums.m3u8"));
        index.UpsertPlaylist(new SyncedPlaylistEntry(Url('B'), "Remasters", [Id("b1")], DateTimeOffset.UnixEpoch, 1, 0, "Remasters.m3u8"));
        _library.Files["X - Song.mp3"] = "remaster";
        await new JsonLibraryIndexStore(IndexPath).SaveAsync(index);
    }

    private Task<LibraryIndex> LoadIndexAsync() => new JsonLibraryIndexStore(IndexPath).LoadAsync();
}
