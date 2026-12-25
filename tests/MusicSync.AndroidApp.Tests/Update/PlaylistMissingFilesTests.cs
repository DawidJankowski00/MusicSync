using MusicSync.AndroidApp.Services;
using static MusicSync.AndroidApp.Tests.Update.FakePlaylistServer;

namespace MusicSync.AndroidApp.Tests.Update;

/// <summary>Playlist updates when track files were deleted from the phone outside the app.</summary>
public sealed class PlaylistMissingFilesTests : IDisposable
{
    private const string FirstFile = "Artist a1 - Song a1.mp3";
    private const string SecondFile = "Artist a2 - Song a2.mp3";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-missing-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakePlaylistServer _server = new();
    private readonly RecordingTrackLibrary _library = new();
    private readonly PlaylistUpdateService _service;

    public PlaylistMissingFilesTests()
    {
        _service = new PlaylistUpdateService(
            _server,
            new JsonLibraryIndexStore(Path.Combine(_tempDir, "library-index.json")),
            _library,
            new RecordingPlaylistFiles(),
            new PlaylistUpdateOptions { TempDirectory = _tempDir },
            (_, _) => Task.CompletedTask);
        _server.SetPlaylist(Url('A'), "Road Trip", Track("a1"), Track("a2"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Track_whose_file_is_gone_is_downloaded_again()
    {
        await _service.AddPlaylistAsync(Url('A'));
        _library.Files.TryRemove(FirstFile, out _);

        var result = Assert.Single(await _service.UpdateAllAsync());

        Assert.Equal((PlaylistUpdateOutcome.Updated, 0, 1), (result.Outcome, result.AddedCount, result.DownloadedCount));
        Assert.Equal([Id("a1")], _server.CreatedJobs[^1].TrackIds);
        Assert.Equal([FirstFile, SecondFile], _library.Files.Keys.Order());

        Assert.Equal(PlaylistUpdateOutcome.Unchanged, Assert.Single(await _service.UpdateAllAsync()).Outcome);
        Assert.Equal(2, _server.CreatedJobs.Count);
    }

    [Fact]
    public async Task Missing_track_on_two_playlists_is_downloaded_once_with_one_look_at_the_library()
    {
        _server.SetPlaylist(Url('B'), "Chill", Track("a1"));
        await _service.AddPlaylistAsync(Url('A'));
        await _service.AddPlaylistAsync(Url('B'));
        _library.Files.TryRemove(FirstFile, out _);
        var jobs = _server.CreatedJobs.Count;
        var looks = _library.FindMissingCalls;

        await _service.UpdateAllAsync();

        Assert.Equal(jobs + 1, _server.CreatedJobs.Count);
        Assert.Equal(looks + 1, _library.FindMissingCalls);
    }

    [Fact]
    public async Task Missing_file_of_a_track_on_no_playlist_is_not_downloaded()
    {
        await _service.AddPlaylistAsync(Url('A'));
        _server.SetPlaylist(Url('A'), "Road Trip", Track("a2"));
        await _service.UpdateAllAsync();
        _library.Files.TryRemove(FirstFile, out _);

        Assert.Equal(PlaylistUpdateOutcome.Unchanged, Assert.Single(await _service.UpdateAllAsync()).Outcome);
        Assert.Single(_server.CreatedJobs);
    }

    [Fact]
    public async Task Nothing_is_downloaded_when_the_library_cannot_see_all_files()
    {
        await _service.AddPlaylistAsync(Url('A'));
        _library.Files.Clear();
        _library.CanSeeAllFiles = false;

        Assert.Equal(PlaylistUpdateOutcome.Unchanged, Assert.Single(await _service.UpdateAllAsync()).Outcome);
        Assert.Single(_server.CreatedJobs);
    }

    [Fact]
    public async Task Nothing_is_downloaded_when_looking_at_the_library_fails()
    {
        await _service.AddPlaylistAsync(Url('A'));
        _library.Files.Clear();
        _library.FindMissingError = new InvalidOperationException("MediaStore query failed");

        Assert.Equal(PlaylistUpdateOutcome.Unchanged, Assert.Single(await _service.UpdateAllAsync()).Outcome);
        Assert.Single(_server.CreatedJobs);
    }

    [Fact]
    public async Task Track_the_PC_cannot_deliver_again_stays_in_the_index_and_is_ordered_next_time()
    {
        await _service.AddPlaylistAsync(Url('A'));
        _library.Files.TryRemove(FirstFile, out _);
        _server.UndeliverableTrackIds.Add(Id("a1"));

        var failed = Assert.Single(await _service.UpdateAllAsync());
        _server.UndeliverableTrackIds.Clear();
        var repaired = Assert.Single(await _service.UpdateAllAsync());

        Assert.Equal((PlaylistUpdateOutcome.PartiallyUpdated, 1), (failed.Outcome, failed.FailedDownloads));
        Assert.Equal((PlaylistUpdateOutcome.Updated, 1), (repaired.Outcome, repaired.DownloadedCount));
    }
}
