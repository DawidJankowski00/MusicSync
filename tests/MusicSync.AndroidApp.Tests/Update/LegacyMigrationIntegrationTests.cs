using MusicSync.AndroidApp.Services;
using static MusicSync.AndroidApp.Tests.Update.FakePlaylistServer;

namespace MusicSync.AndroidApp.Tests.Update;

/// <summary>
/// Migracja starych folderów (MS-30) razem z aktualizacją playlist (MS-28): start aplikacji, pomijanie wpisów
/// „legacy-folder:” i łączenie starego folderu z playlistą Spotify przy jej udostępnieniu.
/// Prawdziwy <see cref="JsonLibraryIndexStore"/> w folderze tymczasowym.
/// </summary>
public sealed class LegacyMigrationIntegrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-legacy-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakePlaylistServer _server = new();
    private readonly RecordingTrackLibrary _library = new();
    private readonly RecordingPlaylistFiles _playlistFiles = new();
    private readonly FakeMigrationMediaStore _mediaStore;
    private readonly JsonLibraryIndexStore _store;
    private readonly PlaylistUpdateService _service;

    public LegacyMigrationIntegrationTests()
    {
        _mediaStore = new FakeMigrationMediaStore(_playlistFiles);
        _store = new JsonLibraryIndexStore(Path.Combine(_tempDir, "library-index.json"));
        _library.OtherFiles = () => _mediaStore.FilesIn("All");
        _service = new PlaylistUpdateService(
            _server,
            _store,
            _library,
            _playlistFiles,
            new PlaylistUpdateOptions { TempDirectory = Path.Combine(_tempDir, "tmp") },
            (_, _) => Task.CompletedTask,
            legacyMigration: _mediaStore);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static string LegacyUrl(string folder) => LibraryMigrationPlan.BuildLegacyPlaylistUrl(folder);

    [Fact]
    public async Task Startup_migration_moves_old_folders_into_All_once()
    {
        _mediaStore.AddLegacyFile("Road Trip", "Artist a1 - Song a1.mp3");
        _mediaStore.AddLegacyFile("Road Trip", "Artist a2 - Song a2.mp3");
        Assert.True(_service.NeedsMigration);

        await _service.MigrateLegacyFoldersAsync();
        await _service.MigrateLegacyFoldersAsync();

        Assert.False(_service.NeedsMigration);
        Assert.Equal(1, _mediaStore.QueryCount);
        Assert.Empty(_mediaStore.FilesIn("Road Trip"));
        Assert.Equal(2, _mediaStore.FilesIn("All").Count());
        var legacy = Assert.Single(_service.Playlists);
        Assert.Equal(LegacyUrl("Road Trip"), legacy.Url);
        Assert.Equal("Road Trip.m3u8", legacy.FileName);
        Assert.True(_playlistFiles.Files.ContainsKey("Road Trip.m3u8"));
        Assert.Contains("2 tracks", _service.StatusMessage, StringComparison.Ordinal);
        Assert.False(_service.IsRunning);
        Assert.Empty(_server.SnapshotRequests);
    }

    [Fact]
    public async Task Update_all_skips_legacy_folders_instead_of_asking_the_PC()
    {
        _mediaStore.AddLegacyFile("Old Mix", "Someone - Else.mp3");
        var url = Url('A');
        _server.SetPlaylist(url, "Alpha", Track("a1"));
        await _service.AddPlaylistAsync(url);

        var results = await _service.UpdateAllAsync();

        var result = Assert.Single(results);
        Assert.Equal(url, result.Url);
        Assert.NotEqual(PlaylistUpdateOutcome.Failed, result.Outcome);
        Assert.DoesNotContain(_server.SnapshotRequests, r => LibraryMigrationPlan.IsLegacyPlaylistUrl(r));
        Assert.Contains(_service.Playlists, p => p.Url == LegacyUrl("Old Mix"));
    }

    [Fact]
    public async Task Update_all_with_only_legacy_folders_explains_how_to_connect_them()
    {
        _mediaStore.AddLegacyFile("Old Mix", "Someone - Else.mp3");

        var results = await _service.UpdateAllAsync();

        Assert.Empty(results);
        Assert.Empty(_server.SnapshotRequests);
        Assert.Contains("Share a playlist from Spotify", _service.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sharing_the_playlist_reuses_old_tracks_and_replaces_the_old_folder_entry()
    {
        // Brak wywołania MigrateLegacyFoldersAsync: udostępnienie tuż po starcie też najpierw przenosi stare foldery.
        _mediaStore.AddLegacyFile("Road Trip", "Artist a1 - Song a1.mp3");
        _mediaStore.AddLegacyFile("Road Trip", "Artist a2 - Song a2.mp3");
        var url = Url('R');
        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a2"), Track("a3"));

        var result = await _service.AddPlaylistAsync(url);

        Assert.Equal(PlaylistUpdateOutcome.Updated, result.Outcome);
        Assert.Equal([Id("a3")], Assert.Single(_server.CreatedJobs).TrackIds);
        var index = await _store.LoadAsync();
        Assert.Null(index.FindPlaylistByUrl(LegacyUrl("Road Trip")));
        var playlist = Assert.Single(index.Playlists);
        Assert.Equal(url, playlist.Url);
        Assert.Equal([Id("a1"), Id("a2"), Id("a3")], playlist.TrackIds);
        Assert.Equal("Road Trip.m3u8", playlist.FileName);
        Assert.True(index.TryGetTrack(Id("a1"), out var a1));
        Assert.Equal("Artist a1 - Song a1.mp3", a1!.FileName);
        Assert.DoesNotContain(index.Tracks.Keys, LibraryMigrationPlan.IsLegacyTrackId);

        // Jeden plik playlisty: stary „Road Trip.m3u8” nadpisany nowym składem, nic nie skasowane.
        Assert.Equal(["Road Trip.m3u8"], _playlistFiles.Files.Keys);
        Assert.Empty(_playlistFiles.Deletes);
        var content = _playlistFiles.Files["Road Trip.m3u8"];
        Assert.Contains("All/Artist a1 - Song a1.mp3", content, StringComparison.Ordinal);
        Assert.Contains("All/Artist a3 - Song a3.mp3", content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Old_folder_with_another_name_is_replaced_when_all_its_tracks_are_in_the_playlist()
    {
        _mediaStore.AddLegacyFile("Stary folder", "Artist a1 - Song a1.mp3");
        _mediaStore.AddLegacyFile("Inne", "Someone - Else.mp3");
        await _service.MigrateLegacyFoldersAsync();
        var url = Url('R');
        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a2"));

        await _service.AddPlaylistAsync(url);

        Assert.Equal([Id("a2")], Assert.Single(_server.CreatedJobs).TrackIds);
        Assert.Equal(["Stary folder.m3u8"], _playlistFiles.Deletes);
        Assert.False(_playlistFiles.Files.ContainsKey("Stary folder.m3u8"));
        Assert.True(_playlistFiles.Files.ContainsKey("Road Trip.m3u8"));
        // Folder bez związku z tą playlistą zostaje na liście i ze swoim plikiem.
        Assert.Equal(
            new[] { LegacyUrl("Inne"), url }.Order(StringComparer.Ordinal),
            _service.Playlists.Select(p => p.Url).Order(StringComparer.Ordinal));
        Assert.True(_playlistFiles.Files.ContainsKey("Inne.m3u8"));
    }

    [Fact]
    public async Task Old_folder_entry_stays_when_the_new_playlist_file_cannot_be_written()
    {
        _mediaStore.AddLegacyFile("Road Trip", "Artist a1 - Song a1.mp3");
        await _service.MigrateLegacyFoldersAsync();
        _playlistFiles.FailingFileNames.Add("Road Trip.m3u8");
        var url = Url('R');
        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a2"));

        var result = await _service.AddPlaylistAsync(url);

        Assert.Equal(PlaylistUpdateOutcome.Failed, result.Outcome);
        Assert.Contains(_service.Playlists, p => p.Url == LegacyUrl("Road Trip"));
        var index = await _store.LoadAsync();
        Assert.NotNull(index.FindPlaylistByUrl(LegacyUrl("Road Trip")));
        Assert.Null(index.FindPlaylistByUrl(url));
        Assert.Empty(_playlistFiles.Deletes);
    }

    [Fact]
    public async Task Files_from_a_previous_installation_stay_in_place_and_the_user_is_told()
    {
        _mediaStore.AddLegacyFile("Road Trip", "Artist a1 - Song a1.mp3");
        _mediaStore.AddLegacyFile("Road Trip", "Artist a2 - Song a2.mp3");
        _mediaStore.ForeignFileNames.Add("Artist a2 - Song a2.mp3");

        await _service.MigrateLegacyFoldersAsync();

        Assert.Equal(["Artist a2 - Song a2.mp3"], _mediaStore.FilesIn("Road Trip"));
        Assert.Contains("Could not move 1 files", _service.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("previous app install", _service.StatusMessage, StringComparison.Ordinal);
        var legacy = Assert.Single(_service.Playlists);
        Assert.Single(legacy.TrackIds);
        Assert.False(_service.IsRunning);
    }

    [Fact]
    public async Task Failed_migration_does_not_block_the_update()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Alpha", Track("a1"));
        var broken = new PlaylistUpdateService(
            _server,
            _store,
            _library,
            _playlistFiles,
            new PlaylistUpdateOptions { TempDirectory = Path.Combine(_tempDir, "tmp") },
            (_, _) => Task.CompletedTask,
            legacyMigration: new ThrowingMigrationMediaStore());

        var result = await broken.AddPlaylistAsync(url);

        Assert.Equal(PlaylistUpdateOutcome.Updated, result.Outcome);
        Assert.False(broken.NeedsMigration);
    }

    [Fact]
    public void Migration_report_without_work_leaves_no_status()
    {
        Assert.Equal(string.Empty, PlaylistUpdateService.DescribeMigration(new LibraryMigrationReport(false, 0, 0, 0, [])));
    }

    private sealed class ThrowingMigrationMediaStore : ILibraryMigrationMediaStore
    {
        public Task<IReadOnlyList<MediaStoreAudioRow>> QueryMusicSyncAudioAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<IReadOnlyList<MediaStoreAudioRow>>(new InvalidOperationException("MediaStore niedostępny"));

        public Task<string> MoveAudioToLibraryAsync(long mediaStoreId, string targetFileName, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> DeleteAudioAsync(long mediaStoreId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> WritePlaylistAsync(string fileName, string content, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
