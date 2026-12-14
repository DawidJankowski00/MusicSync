using MusicSync.AndroidApp.Services;
using static MusicSync.AndroidApp.Tests.Update.FakePlaylistServer;

namespace MusicSync.AndroidApp.Tests.Update;

/// <summary>Which tracks deleting a playlist removes (pure rules), without touching any device or owner data.</summary>
public sealed class PlaylistDeletionPlanTests
{
    [Fact]
    public void Without_the_tracks_choice_nothing_but_the_playlist_is_deleted()
    {
        var index = Library();

        var plan = PlaylistDeletion.Plan(index, Url('A'), deleteTracks: false);

        Assert.NotNull(plan);
        Assert.Equal(Url('A'), plan.Playlist.Url);
        Assert.Empty(plan.TracksToDelete);
        Assert.Equal((0, 0), (plan.KeptInOtherPlaylists, plan.KeptBecausePlaying));
    }

    [Fact]
    public void With_the_tracks_choice_only_tracks_in_no_other_playlist_are_deleted()
    {
        var index = Library();

        var plan = PlaylistDeletion.Plan(index, Url('A') + "?si=share", deleteTracks: true);

        Assert.NotNull(plan);
        Assert.Equal([Id("only-a1"), Id("only-a2")], plan.TracksToDelete.Select(t => t.TrackId));
        Assert.Equal(1, plan.KeptInOtherPlaylists);
    }

    [Fact]
    public void Tracks_of_the_playing_queue_are_kept_so_playback_does_not_lose_its_files()
    {
        var index = Library();

        var plan = PlaylistDeletion.Plan(index, Url('A'), deleteTracks: true, playingTrackIds: [Id("only-a2"), Id("shared")]);

        Assert.NotNull(plan);
        Assert.Equal([Id("only-a1")], plan.TracksToDelete.Select(t => t.TrackId));
        Assert.Equal((1, 1), (plan.KeptInOtherPlaylists, plan.KeptBecausePlaying));
    }

    [Fact]
    public void A_listed_track_that_was_never_downloaded_is_skipped_and_an_unknown_playlist_gives_no_plan()
    {
        var index = Library();
        index.UpsertPlaylist(new SyncedPlaylistEntry(Url('C'), "Gamma", [Id("missing"), Id("only-a1")]));

        var plan = PlaylistDeletion.Plan(index, Url('C'), deleteTracks: true);

        Assert.NotNull(plan);
        Assert.Empty(plan.TracksToDelete);
        Assert.Equal(1, plan.KeptInOtherPlaylists);
        Assert.Null(PlaylistDeletion.Plan(index, Url('Z'), deleteTracks: true));
    }

    internal static LibraryIndex Library()
    {
        var index = new LibraryIndex();
        foreach (var seed in new[] { "only-a1", "only-a2", "shared", "only-b1" })
        {
            index.UpsertTrack(new LibraryTrackEntry(Id(seed), $"Artist - {seed}.mp3", seed, ["Artist"]));
        }

        index.UpsertPlaylist(new SyncedPlaylistEntry(Url('A'), "Alpha", [Id("only-a1"), Id("shared"), Id("only-a2")], FileName: "Alpha.m3u8"));
        index.UpsertPlaylist(new SyncedPlaylistEntry(Url('B'), "Beta", [Id("shared"), Id("only-b1")], FileName: "Beta.m3u8"));
        return index;
    }
}

/// <summary>
/// Deleting a playlist through <see cref="PlaylistUpdateService"/> with a real <see cref="JsonLibraryIndexStore"/>
/// in a temporary folder and fake MediaStore files.
/// </summary>
public sealed class PlaylistDeletionServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-delete-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakePlaylistServer _server = new();
    private readonly RecordingTrackLibrary _library = new();
    private readonly RecordingPlaylistFiles _playlistFiles = new();
    private readonly JsonLibraryIndexStore _store;
    private readonly PlaylistUpdateService _service;

    public PlaylistDeletionServiceTests()
    {
        _store = new JsonLibraryIndexStore(Path.Combine(_tempDir, "library-index.json"));
        _service = new PlaylistUpdateService(
            _server,
            _store,
            _library,
            _playlistFiles,
            new PlaylistUpdateOptions { TempDirectory = Path.Combine(_tempDir, "tmp") },
            (_, _) => Task.CompletedTask);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Deleting_without_tracks_removes_the_m3u8_and_the_entry_and_the_playlist_is_not_updated_again()
    {
        await SeedAsync();
        _server.SetPlaylist(Url('A'), "Alpha", Track("only-a1"));
        _server.SetPlaylist(Url('B'), "Beta", Track("shared"), Track("only-b1"));

        var result = await _service.DeletePlaylistAsync(Url('A'), deleteTracks: false);

        Assert.Equal(PlaylistDeletionOutcome.Deleted, result.Outcome);
        Assert.Equal(("Alpha", 0, 0), (result.Name, result.TracksDeleted, result.TracksNotDeleted));
        Assert.Equal(["Alpha.m3u8"], _playlistFiles.Deletes);
        Assert.True(_playlistFiles.Files.ContainsKey("Beta.m3u8"));
        Assert.Empty(_library.DeleteRequests);
        var index = await _store.LoadAsync();
        Assert.Equal([Url('B')], index.Playlists.Select(p => p.Url));
        Assert.Equal(4, index.Tracks.Count);
        Assert.Equal([Url('B')], _service.Playlists.Select(p => p.Url));
        Assert.Equal("Playlist “Alpha” deleted. Its tracks stay in Music/MusicSync/All.", _service.StatusMessage);

        await _service.UpdateAllAsync();

        Assert.DoesNotContain(Url('A'), _server.SnapshotRequests);
        Assert.Contains(Url('B'), _server.SnapshotRequests);
    }

    [Fact]
    public async Task Deleting_with_tracks_removes_only_files_in_no_other_playlist_and_updates_the_index()
    {
        await SeedAsync();

        var result = await _service.DeletePlaylistAsync(Url('A'), deleteTracks: true);

        Assert.Equal(PlaylistDeletionOutcome.Deleted, result.Outcome);
        Assert.Equal((2, 0, 1), (result.TracksDeleted, result.TracksNotDeleted, result.KeptInOtherPlaylists));
        Assert.Equal(["Artist - only-a1.mp3", "Artist - only-a2.mp3"], _library.DeleteRequests);
        Assert.Equal(["Artist - only-b1.mp3", "Artist - shared.mp3"], _library.Files.Keys.Order());
        var index = await _store.LoadAsync();
        Assert.Equal([Id("only-b1"), Id("shared")], index.Tracks.Keys.Order());
        Assert.Equal([Id("shared"), Id("only-b1")], Assert.Single(index.Playlists).TrackIds);
        Assert.Equal("Playlist “Alpha” deleted. Tracks deleted: 2.", _service.StatusMessage);
    }

    [Fact]
    public async Task Deleting_the_playing_playlist_keeps_its_queued_tracks()
    {
        await SeedAsync();

        var result = await _service.DeletePlaylistAsync(Url('A'), deleteTracks: true, playingTrackIds: [Id("only-a1"), Id("only-a2"), Id("shared")]);

        Assert.Equal(PlaylistDeletionOutcome.Deleted, result.Outcome);
        Assert.Equal((0, 2), (result.TracksDeleted, result.KeptBecausePlaying));
        Assert.Empty(_library.DeleteRequests);
        Assert.Equal(4, (await _store.LoadAsync()).Tracks.Count);
        Assert.Equal("Playlist “Alpha” deleted. Its tracks stay in Music/MusicSync/All. Kept because they are in the playing queue: 2.", _service.StatusMessage);
    }

    [Fact]
    public async Task A_track_the_user_did_not_allow_deleting_stays_in_the_index_and_is_reported()
    {
        await SeedAsync();
        _library.UndeletableFileNames.Add("Artist - only-a2.mp3");

        var result = await _service.DeletePlaylistAsync(Url('A'), deleteTracks: true);

        Assert.Equal((1, 1), (result.TracksDeleted, result.TracksNotDeleted));
        var index = await _store.LoadAsync();
        Assert.True(index.ContainsTrack(Id("only-a2")));
        Assert.False(index.ContainsTrack(Id("only-a1")));
        Assert.Contains("Files not deleted: 1 (files of an earlier installation need your permission)", _service.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_the_m3u8_cannot_be_deleted_nothing_changes()
    {
        await SeedAsync();
        _playlistFiles.FailingDeletes.Add("Alpha.m3u8");

        var result = await _service.DeletePlaylistAsync(Url('A'), deleteTracks: true);

        Assert.Equal(PlaylistDeletionOutcome.Failed, result.Outcome);
        Assert.Empty(_library.DeleteRequests);
        var index = await _store.LoadAsync();
        Assert.Equal(2, index.Playlists.Count);
        Assert.Equal(4, index.Tracks.Count);
        Assert.StartsWith("Could not delete playlist “Alpha”: cannot delete Alpha.m3u8", _service.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_is_refused_while_a_playlist_update_runs_and_an_unknown_playlist_is_reported()
    {
        await SeedAsync();
        _server.SetPlaylist(Url('C'), "Gamma", Track("c1"));
        _server.HoldJobs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var update = _service.AddPlaylistAsync(Url('C'));
        await WaitUntilAsync(() => _server.SnapshotRequests.Contains(Url('C')));

        var busy = await _service.DeletePlaylistAsync(Url('A'), deleteTracks: false);

        Assert.Equal(PlaylistDeletionOutcome.Busy, busy.Outcome);
        Assert.Empty(_playlistFiles.Deletes);
        _server.HoldJobs.SetResult();
        await update;

        var missing = await _service.DeletePlaylistAsync(Url('Z'), deleteTracks: false);
        Assert.Equal(PlaylistDeletionOutcome.NotFound, missing.Outcome);
        Assert.Equal(3, (await _store.LoadAsync()).Playlists.Count);
    }

    [Fact]
    public async Task Preview_counts_the_tracks_the_dialog_offers_to_delete()
    {
        await SeedAsync();

        var plan = await _service.PreviewDeletionAsync(Url('A'), [Id("only-a2")]);

        Assert.NotNull(plan);
        Assert.Equal([Id("only-a1")], plan.TracksToDelete.Select(t => t.TrackId));
        Assert.Equal(1, plan.KeptBecausePlaying);
    }

    [Fact]
    public async Task Cancelling_the_dialog_changes_nothing_and_the_dialog_sees_the_offered_tracks()
    {
        await SeedAsync();
        PlaylistDeletionPlan? asked = null;

        var result = await _service.DeleteWithConfirmationAsync(Url('A'), plan =>
        {
            asked = plan;
            return Task.FromResult<bool?>(null);
        });

        Assert.Null(result);
        Assert.Equal("Alpha", asked?.Playlist.Name);
        Assert.Equal(2, asked?.TracksToDelete.Count);
        Assert.Empty(_playlistFiles.Deletes);
        Assert.Equal(2, (await _store.LoadAsync()).Playlists.Count);
    }

    [Fact]
    public async Task Choosing_to_keep_tracks_in_the_dialog_deletes_only_the_playlist()
    {
        await SeedAsync();

        var result = await _service.DeleteWithConfirmationAsync(Url('A'), _ => Task.FromResult<bool?>(false));

        Assert.Equal(PlaylistDeletionOutcome.Deleted, result?.Outcome);
        Assert.Empty(_library.DeleteRequests);
        Assert.Equal(["Alpha.m3u8"], _playlistFiles.Deletes);
    }

    private async Task SeedAsync()
    {
        var index = PlaylistDeletionPlanTests.Library();
        await _store.SaveAsync(index);
        foreach (var track in index.Tracks.Values)
        {
            _library.Files[track.FileName] = track.Title;
        }

        _playlistFiles.Files["Alpha.m3u8"] = "#EXTM3U\n";
        _playlistFiles.Files["Beta.m3u8"] = "#EXTM3U\n";
        await _service.LoadAsync();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "The condition was not met in time.");
    }
}
