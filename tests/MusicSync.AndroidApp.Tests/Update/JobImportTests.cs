using MusicSync.AndroidApp.Media;
using MusicSync.AndroidApp.Resources.Strings;
using MusicSync.AndroidApp.Services;
using MusicSync.Shared;
using static MusicSync.AndroidApp.Tests.Update.FakePlaylistServer;

namespace MusicSync.AndroidApp.Tests.Update;

/// <summary>Album and track jobs go into the library as soon as they end, each under its own name.</summary>
public sealed class JobImportTests : IDisposable
{
    private const string AlbumA = "https://open.spotify.com/album/AAAAAAAAAAAAAAAAAAAAAA?si=1";
    private const string AlbumB = "https://open.spotify.com/intl-pl/album/BBBBBBBBBBBBBBBBBBBBBB";
    private const string TrackC = "https://open.spotify.com/track/CCCCCCCCCCCCCCCCCCCCCC";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-job-import-tests-" + Guid.NewGuid().ToString("N"));
    private readonly RecordingPlaylistFiles _playlistFiles = new();
    private readonly FakePlaylistServer _server = new();
    private readonly FakeMigrationMediaStore _phone;
    private readonly AlbumPc _pc = new();
    private readonly PlaylistUpdateService _updates;
    private readonly SyncOrchestrator _orchestrator;
    private readonly List<Task> _imports = [];

    public JobImportTests()
    {
        _phone = new FakeMigrationMediaStore(_playlistFiles);
        _updates = new PlaylistUpdateService(
            _server,
            new JsonLibraryIndexStore(IndexPath),
            new RecordingTrackLibrary { OtherFiles = () => _phone.FilesIn("All") },
            _playlistFiles,
            new PlaylistUpdateOptions { TempDirectory = Path.Combine(_tempDir, "temp") },
            (_, _) => Task.CompletedTask,
            legacyMigration: _phone);
        _orchestrator = new SyncOrchestrator(
            _pc,
            new PhoneFolders(_phone, _pc),
            new SyncOrchestratorOptions { TempDirectory = Path.Combine(_tempDir, "jobs") },
            (_, _) => Task.CompletedTask);
        // The same wiring as in MauiProgram.
        _orchestrator.FilesSaved += (_, folder) => _imports.Add(_updates.ImportJobFolderAsync(folder));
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
    public async Task After_a_job_the_library_has_the_album_without_a_new_app_start()
    {
        await _updates.MigrateLegacyFoldersAsync();

        await DownloadAsync(AlbumA, "First Album", "X - One.mp3", "X - Two.mp3");

        var album = Assert.Single(_updates.Playlists);
        Assert.Equal(("First Album", 2), (album.Name, album.TrackIds.Count));
        Assert.Equal("https://open.spotify.com/album/AAAAAAAAAAAAAAAAAAAAAA", album.Url);
        Assert.Equal(["X - One.mp3", "X - Two.mp3"], _phone.FilesIn("All").Order());
        Assert.Contains("X - One.mp3", _playlistFiles.Files["First Album.m3u8"], StringComparison.Ordinal);
        Assert.Equal(2, (await LoadIndexAsync()).Tracks.Count);
    }

    [Fact]
    public async Task Two_albums_and_a_track_without_a_folder_name_are_separate_entries()
    {
        await DownloadAsync(AlbumA, "Greatest Hits", "X - One.mp3");
        await DownloadAsync(AlbumB, "Greatest Hits", "Y - Two.mp3");
        await DownloadAsync(TrackC, "Some Album", "Z - Three.mp3");

        Assert.Equal(["Greatest Hits", "Greatest Hits", "Z - Three"], _updates.Playlists.Select(p => p.Name));
        Assert.All(_updates.Playlists, entry => Assert.Single(entry.TrackIds));
        Assert.Equal(3, _playlistFiles.Files.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public async Task The_same_album_again_adds_no_duplicates(int sizeChange)
    {
        await DownloadAsync(AlbumA, "First Album", "X - One.mp3", "X - Two.mp3");
        _pc.SizeChange = sizeChange;

        await DownloadAsync(AlbumA, "First Album", "X - One.mp3", "X - Two.mp3");

        Assert.Equal(2, Assert.Single(_updates.Playlists).TrackIds.Count);
        Assert.Equal(2, _phone.Rows.Count);
        Assert.Equal(2, (await LoadIndexAsync()).Tracks.Count);
    }

    [Fact]
    public async Task The_same_album_again_adds_no_duplicates_when_a_name_was_taken()
    {
        await DownloadAsync(AlbumA, "First Album", "X - One.mp3");
        _pc.SizeChange = 5;
        await DownloadAsync(AlbumB, "Second Album", "X - One.mp3");
        Assert.Equal(["X - One (2).mp3", "X - One.mp3"], _phone.FilesIn("All").Order(StringComparer.Ordinal));
        _pc.SizeChange = 9;

        await DownloadAsync(AlbumB, "Second Album", "X - One.mp3");

        Assert.Equal(2, _phone.Rows.Count);
        Assert.All(_updates.Playlists, entry => Assert.Single(entry.TrackIds));
    }

    [Fact]
    public async Task Two_albums_in_one_named_folder_keep_their_tracks_of_the_same_name()
    {
        await DownloadAsync(AlbumA, "First Album", ["X - Intro.mp3"], folder: "Mix");
        _pc.SizeChange = 5;

        await DownloadAsync(AlbumB, "Second Album", ["X - Intro.mp3"], folder: "Mix");

        Assert.Equal(2, Assert.Single(_updates.Playlists).TrackIds.Count);
        Assert.Equal(2, _phone.Rows.Count);
    }

    [Fact]
    public async Task Entries_from_jobs_are_not_reported_as_old_folders_and_the_pc_is_not_asked_about_them()
    {
        await DownloadAsync(AlbumA, "First Album", "X - One.mp3");
        await DownloadAsync(AlbumB, "Second Album", ["Y - Two.mp3"], folder: "My Folder");

        Assert.Empty(await _updates.UpdateAllAsync());

        Assert.Equal(Sync.NoSyncedPlaylists, _updates.StatusMessage);
        Assert.Empty(_server.SnapshotRequests);
        Assert.Contains(_updates.Playlists, entry => entry.Name == "My Folder");
        // The same after a restart: the mark is in the index file.
        Assert.All((await LoadIndexAsync()).Playlists, entry => Assert.True(entry.IsFromJob));
    }

    [Fact]
    public async Task Old_folders_keep_working_next_to_a_job()
    {
        _phone.AddLegacyFile("Road Trip", "O - Old.mp3");
        await _updates.MigrateLegacyFoldersAsync();

        await DownloadAsync(AlbumA, "First Album", ["X - One.mp3"], folder: "Road Trip");

        var entry = Assert.Single(_updates.Playlists);
        Assert.Equal((2, false), (entry.TrackIds.Count, entry.IsFromJob));
        await _updates.UpdateAllAsync();
        Assert.Contains("(1)", _updates.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shared_playlist_does_not_swallow_a_folder_from_a_job()
    {
        await DownloadAsync(AlbumA, "First Album", ["Artist a1 - Song a1.mp3"], folder: "Album");
        _server.SetPlaylist(Url('A'), "Album", Track("a1"), Track("a2"));

        await _updates.AddPlaylistAsync(Url('A'));

        Assert.Equal(2, _updates.Playlists.Count);
        Assert.Equal(2, _playlistFiles.Files.Count);
    }

    [Fact]
    public async Task Tracks_saved_before_a_cancel_are_imported_too()
    {
        _pc.HoldFile = "X - Two.mp3";
        _pc.Prepare("First Album", "X - One.mp3", "X - Two.mp3");
        var job = await _orchestrator.StartJobAsync(AlbumA, DownloadEngine.SpotDl, null);
        var loop = _orchestrator.EnsurePolling();
        await _pc.Held.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await _orchestrator.CancelJobAsync(job.JobId);
        await loop.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.WhenAll(_imports);

        Assert.Single(Assert.Single(_updates.Playlists).TrackIds);
    }

    [Theory]
    [InlineData(null, "Playlist AAAAAA")]
    [InlineData("<unknown>", "Playlist AAAAAA")]
    [InlineData("spotify-album-AAAAAAAAAAAAAAAAAAAAAA", "Playlist AAAAAA")]
    public async Task An_album_without_a_tag_still_gets_a_name(string? tag, string expected)
    {
        await DownloadAsync(AlbumA, tag, "X - One.mp3");

        Assert.Equal(expected, Assert.Single(_updates.Playlists).Name);
    }

    [Theory]
    [InlineData("https://open.spotify.com/playlist/AAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("https://example.com/album/AAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("legacy-folder:Road%20Trip")]
    [InlineData(null)]
    public void Only_spotify_albums_and_tracks_get_their_own_folder(string? url) =>
        Assert.Null(LibraryMigrationPlan.BuildJobFolder(url));

    private Task DownloadAsync(string url, string? album, params string[] files) => DownloadAsync(url, album, files, folder: null);

    private async Task DownloadAsync(string url, string? album, string[] files, string? folder)
    {
        _pc.Prepare(album, files);
        await _orchestrator.StartJobAsync(url, DownloadEngine.SpotDl, folder);
        await _orchestrator.PollOnceAsync();
        Assert.Equal(SyncJobPhase.Completed, _orchestrator.Jobs[0].Phase);
        await Task.WhenAll(_imports);
    }

    private Task<LibraryIndex> LoadIndexAsync() => new JsonLibraryIndexStore(IndexPath).LoadAsync();

    /// <summary>Folders in Music/MusicSync on the phone, shared with the import.</summary>
    private sealed class PhoneFolders(FakeMigrationMediaStore phone, AlbumPc pc) : ITrackLibrary
    {
        private long _nextId = 1000;

        public Task<bool> ContainsAsync(string? folderName, string fileName, long sizeBytes, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> SaveAsync(Stream content, string? folderName, string fileName, string mimeType, CancellationToken cancellationToken = default)
        {
            phone.Rows.Add(new MediaStoreAudioRow(
                _nextId++, MediaStoreNames.BuildRelativePath(folderName), fileName, 100 + pc.SizeChange, Album: pc.Album));
            return Task.FromResult(true);
        }
    }

    private sealed class AlbumPc : ISyncApiClient
    {
        private string[] _files = [];

        public string? Album { get; private set; }
        public int SizeChange { get; set; }
        public string? HoldFile { get; set; }
        public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Prepare(string? album, params string[] files) => (Album, _files) = (album, files);

        public void Configure(string baseUrl, string apiKey)
        {
        }

        public Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Guid> CreateJobAsync(CreateJobRequest request, CancellationToken cancellationToken = default) => Task.FromResult(Guid.NewGuid());

        public Task<JobStatusResponse> GetJobStatusAsync(Guid jobId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new JobStatusResponse(
                jobId, JobStatus.Completed, _files.Length, _files.Length, "done", [.. _files.Select(f => new TrackFileDto(f, 100 + SizeChange, "sha"))]));

        public Task DeleteJobAsync(Guid jobId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<string> UpdateToolsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task<string> DownloadFileAsync(
            Guid jobId,
            string fileName,
            Stream destination,
            string? expectedSha256 = null,
            IProgress<long>? bytesDownloadedProgress = null,
            CancellationToken cancellationToken = default)
        {
            if (fileName == HoldFile)
            {
                Held.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return "sha";
        }
    }
}
