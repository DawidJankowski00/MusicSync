using MusicSync.AndroidApp.Resources.Strings;
using MusicSync.AndroidApp.Services;
using static MusicSync.AndroidApp.Tests.Update.FakePlaylistServer;

namespace MusicSync.AndroidApp.Tests.Update;

/// <summary>
/// Przebieg aktualizacji żywych playlist z udawanym serwerem PC, udawaną biblioteką MediaStore i prawdziwym
/// <see cref="JsonLibraryIndexStore"/> w folderze tymczasowym (bez danych właściciela).
/// </summary>
public sealed class PlaylistUpdateServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 17, 30, 0, TimeSpan.Zero);

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-update-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakePlaylistServer _server = new();
    private readonly RecordingTrackLibrary _library = new();
    private readonly RecordingPlaylistFiles _playlistFiles = new();
    private readonly RecordingForeground _foreground = new();
    private readonly List<TimeSpan> _delays = [];
    private readonly JsonLibraryIndexStore _store;

    public PlaylistUpdateServiceTests()
    {
        _store = new JsonLibraryIndexStore(Path.Combine(_tempDir, "library-index.json"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Shared_playlist_is_added_to_the_index_its_tracks_saved_to_All_and_an_m3u8_named_after_it_written()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a2"));
        var service = CreateService();

        var result = await service.AddPlaylistAsync(url + "?si=share-token");

        Assert.Equal(PlaylistUpdateOutcome.Updated, result.Outcome);
        Assert.Equal((2, 0, 2), (result.AddedCount, result.RemovedCount, result.DownloadedCount));
        var job = Assert.Single(_server.CreatedJobs);
        Assert.Equal(url, job.Url);
        Assert.Equal([Id("a1"), Id("a2")], job.TrackIds);
        Assert.Equal(["Artist a1 - Song a1.mp3", "Artist a2 - Song a2.mp3"], _library.Files.Keys.Order());
        Assert.Equal(["Road Trip.m3u8"], _playlistFiles.Writes);
        Assert.Equal(
            "#EXTM3U\n#EXTINF:200,Artist a1 - Song a1\nAll/Artist a1 - Song a1.mp3\n#EXTINF:200,Artist a2 - Song a2\nAll/Artist a2 - Song a2.mp3\n",
            _playlistFiles.Files["Road Trip.m3u8"]);

        var index = await _store.LoadAsync();
        var playlist = Assert.Single(index.Playlists);
        Assert.Equal((url, "Road Trip", "Road Trip.m3u8"), (playlist.Url, playlist.Name, playlist.FileName));
        Assert.Equal([Id("a1"), Id("a2")], playlist.TrackIds);
        Assert.Equal(Now, playlist.LastSyncedAtUtc);
        Assert.Equal((2, 0), (playlist.LastAddedCount, playlist.LastRemovedCount));
        Assert.True(index.TryGetTrack(Id("a1"), out var track));
        Assert.Equal(("Artist a1 - Song a1.mp3", "sha-" + Id("a1"), Now), (track!.FileName, track.Sha256, track.AddedAtUtc));
        Assert.Single(_server.DeletedJobs);
        Assert.Equal("stop", _foreground.Calls[^1]);
        Assert.Contains(_foreground.Calls, call => call.StartsWith("start:Road Trip", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Update_downloads_only_new_tracks_and_rewrites_the_m3u8_in_spotify_order()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a2"));
        var service = CreateService();
        await service.AddPlaylistAsync(url);
        _server.CreatedJobs.Clear();
        _playlistFiles.Writes.Clear();

        _server.SetPlaylist(url, "Road Trip", Track("a3"), Track("a1"), Track("a2"));
        var results = await service.UpdateAllAsync();

        var result = Assert.Single(results);
        Assert.Equal((PlaylistUpdateOutcome.Updated, 1, 0, 1), (result.Outcome, result.AddedCount, result.RemovedCount, result.DownloadedCount));
        Assert.Equal([Id("a3")], Assert.Single(_server.CreatedJobs).TrackIds);
        Assert.Equal(["Road Trip.m3u8"], _playlistFiles.Writes);
        Assert.Equal(
            ["All/Artist a3 - Song a3.mp3", "All/Artist a1 - Song a1.mp3", "All/Artist a2 - Song a2.mp3"],
            PathsIn(_playlistFiles.Files["Road Trip.m3u8"]));
        var playlist = Assert.Single((await _store.LoadAsync()).Playlists);
        Assert.Equal((1, 0), (playlist.LastAddedCount, playlist.LastRemovedCount));
    }

    [Fact]
    public async Task Removed_track_disappears_from_the_m3u8_but_stays_in_the_All_library()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a2"), Track("a3"));
        var service = CreateService();
        await service.AddPlaylistAsync(url);
        _server.CreatedJobs.Clear();
        _playlistFiles.Writes.Clear();

        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a3"));
        var result = Assert.Single(await service.UpdateAllAsync());

        Assert.Equal((PlaylistUpdateOutcome.Updated, 0, 1, 0), (result.Outcome, result.AddedCount, result.RemovedCount, result.DownloadedCount));
        Assert.Empty(_server.CreatedJobs);
        Assert.Equal(["Road Trip.m3u8"], _playlistFiles.Writes);
        Assert.Equal(["All/Artist a1 - Song a1.mp3", "All/Artist a3 - Song a3.mp3"], PathsIn(_playlistFiles.Files["Road Trip.m3u8"]));

        // Q4: utwór bez playlisty zostaje w All i w indeksie (bez kasowania, bez playlisty „Inne”).
        Assert.True(_library.Files.ContainsKey("Artist a2 - Song a2.mp3"));
        var index = await _store.LoadAsync();
        Assert.True(index.ContainsTrack(Id("a2")));
        Assert.Equal([Id("a2")], index.GetUnassignedTracks().Select(t => t.TrackId));
        Assert.Equal(1, service.UnassignedTrackCount);
        Assert.Equal((0, 1), (index.Playlists[0].LastAddedCount, index.Playlists[0].LastRemovedCount));
    }

    [Fact]
    public async Task Failure_of_one_playlist_does_not_stop_the_others()
    {
        var a = Url('A');
        var b = Url('B');
        var c = Url('C');
        _server.SetPlaylist(a, "Alpha", Track("a1"));
        _server.SetPlaylist(b, "Beta", Track("b1"));
        _server.SetPlaylist(c, "Gamma", Track("c1"));
        var service = CreateService();
        await service.AddPlaylistAsync(a);
        await service.AddPlaylistAsync(b);
        await service.AddPlaylistAsync(c);
        _playlistFiles.Writes.Clear();

        _server.SetPlaylist(a, "Alpha", Track("a1"), Track("a2"));
        _server.FailSnapshot(b, "Playlista jest prywatna albo nie istnieje.");
        _server.SetPlaylist(c, "Gamma", Track("c2"));
        var results = await service.UpdateAllAsync();

        Assert.Equal(
            [PlaylistUpdateOutcome.Updated, PlaylistUpdateOutcome.Failed, PlaylistUpdateOutcome.Updated],
            results.Select(r => r.Outcome));
        Assert.Equal("Playlista jest prywatna albo nie istnieje.", results[1].Error);
        Assert.Equal("Beta", results[1].Name);
        Assert.Equal(["Alpha.m3u8", "Gamma.m3u8"], _playlistFiles.Writes);

        var index = await _store.LoadAsync();
        Assert.Equal([Id("a1"), Id("a2")], index.FindPlaylistByUrl(a)!.TrackIds);
        Assert.Equal([Id("b1")], index.FindPlaylistByUrl(b)!.TrackIds);
        Assert.Equal([Id("c2")], index.FindPlaylistByUrl(c)!.TrackIds);
        Assert.Contains("2/3", service.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("Beta", service.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(results, service.LastResults);
    }

    [Fact]
    public async Task Failure_while_writing_one_m3u8_keeps_the_downloaded_tracks_and_continues()
    {
        var a = Url('A');
        var b = Url('B');
        _server.SetPlaylist(a, "Alpha", Track("a1"));
        _server.SetPlaylist(b, "Beta", Track("b1"));
        var service = CreateService();
        await service.AddPlaylistAsync(a);
        await service.AddPlaylistAsync(b);

        _server.SetPlaylist(a, "Alpha", Track("a1"), Track("a2"));
        _server.SetPlaylist(b, "Beta", Track("b1"), Track("b2"));
        _playlistFiles.FailingFileNames.Add("Alpha.m3u8");
        var results = await service.UpdateAllAsync();

        Assert.Equal([PlaylistUpdateOutcome.Failed, PlaylistUpdateOutcome.Updated], results.Select(r => r.Outcome));
        var index = await _store.LoadAsync();
        // a2 już leży w All, więc następna aktualizacja nie pobierze go drugi raz; skład Alpha zostaje stary.
        Assert.True(index.ContainsTrack(Id("a2")));
        Assert.Equal([Id("a1")], index.FindPlaylistByUrl(a)!.TrackIds);
        Assert.Equal([Id("b1"), Id("b2")], index.FindPlaylistByUrl(b)!.TrackIds);

        _playlistFiles.FailingFileNames.Clear();
        _server.CreatedJobs.Clear();
        var retry = await service.UpdateAllAsync();
        Assert.Equal(PlaylistUpdateOutcome.Updated, retry[0].Outcome);
        Assert.Empty(_server.CreatedJobs);
        Assert.Equal(["All/Artist a1 - Song a1.mp3", "All/Artist a2 - Song a2.mp3"], PathsIn(_playlistFiles.Files["Alpha.m3u8"]));
    }

    [Fact]
    public async Task Tracks_downloaded_before_a_failure_of_the_only_playlist_are_kept_in_the_saved_index()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a2"));
        _playlistFiles.FailingFileNames.Add("Road Trip.m3u8");
        var service = CreateService();

        var failed = await service.AddPlaylistAsync(url);

        Assert.Equal(PlaylistUpdateOutcome.Failed, failed.Outcome);
        var index = await _store.LoadAsync();
        Assert.True(index.ContainsTrack(Id("a1")));
        Assert.True(index.ContainsTrack(Id("a2")));
        Assert.Empty(index.Playlists);

        _playlistFiles.FailingFileNames.Clear();
        _server.CreatedJobs.Clear();
        var retry = await service.AddPlaylistAsync(url);

        Assert.Equal((PlaylistUpdateOutcome.Updated, 0), (retry.Outcome, retry.DownloadedCount));
        Assert.Empty(_server.CreatedJobs);
        Assert.Equal(["All/Artist a1 - Song a1.mp3", "All/Artist a2 - Song a2.mp3"], PathsIn(_playlistFiles.Files["Road Trip.m3u8"]));
    }

    [Fact]
    public async Task Unchanged_playlist_is_not_rewritten_and_nothing_is_ordered()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"));
        var service = CreateService();
        await service.AddPlaylistAsync(url);
        _server.CreatedJobs.Clear();
        _playlistFiles.Writes.Clear();

        var result = Assert.Single(await service.UpdateAllAsync());

        Assert.Equal(PlaylistUpdateOutcome.Unchanged, result.Outcome);
        Assert.Empty(_server.CreatedJobs);
        Assert.Empty(_playlistFiles.Writes);
        Assert.Equal((0, 0), (result.AddedCount, result.RemovedCount));
    }

    [Fact]
    public async Task Track_already_in_All_from_another_playlist_is_reused_without_downloading()
    {
        var a = Url('A');
        var b = Url('B');
        _server.SetPlaylist(a, "Alpha", Track("shared"), Track("a1"));
        _server.SetPlaylist(b, "Beta", Track("b1"), Track("shared"));
        var service = CreateService();
        await service.AddPlaylistAsync(a);
        _server.CreatedJobs.Clear();

        var result = await service.AddPlaylistAsync(b);

        Assert.Equal((2, 1), (result.AddedCount, result.DownloadedCount));
        Assert.Equal([Id("b1")], Assert.Single(_server.CreatedJobs).TrackIds);
        Assert.Equal(["All/Artist b1 - Song b1.mp3", "All/Artist shared - Song shared.mp3"], PathsIn(_playlistFiles.Files["Beta.m3u8"]));
    }

    [Fact]
    public async Task Track_the_PC_could_not_deliver_is_left_out_of_the_m3u8_and_ordered_again_next_time()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a2"));
        _server.UndeliverableTrackIds.Add(Id("a2"));
        _server.AddFileWithoutTrackId = true;
        var service = CreateService();

        var first = await service.AddPlaylistAsync(url);

        Assert.Equal((PlaylistUpdateOutcome.PartiallyUpdated, 1, 1), (first.Outcome, first.DownloadedCount, first.FailedDownloads));
        Assert.Contains("1", first.Error, StringComparison.Ordinal);
        Assert.Equal(["All/Artist a1 - Song a1.mp3"], PathsIn(_playlistFiles.Files["Road Trip.m3u8"]));
        Assert.DoesNotContain("Unknown - Stray.mp3", _library.Files.Keys);
        Assert.Equal([Id("a1"), Id("a2")], (await _store.LoadAsync()).Playlists[0].TrackIds);

        _server.UndeliverableTrackIds.Clear();
        _server.AddFileWithoutTrackId = false;
        _server.CreatedJobs.Clear();
        var second = Assert.Single(await service.UpdateAllAsync());

        Assert.Equal((PlaylistUpdateOutcome.Updated, 0, 1), (second.Outcome, second.AddedCount, second.DownloadedCount));
        Assert.Equal([Id("a2")], Assert.Single(_server.CreatedJobs).TrackIds);
        Assert.Equal(["All/Artist a1 - Song a1.mp3", "All/Artist a2 - Song a2.mp3"], PathsIn(_playlistFiles.Files["Road Trip.m3u8"]));
    }

    [Fact]
    public async Task Library_failure_for_one_file_counts_as_a_failed_download_and_the_rest_is_saved()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a2"));
        _library.FailingFileNames.Add("Artist a1 - Song a1.mp3");
        var service = CreateService();

        var result = await service.AddPlaylistAsync(url);

        Assert.Equal((PlaylistUpdateOutcome.PartiallyUpdated, 1, 1), (result.Outcome, result.DownloadedCount, result.FailedDownloads));
        Assert.Equal(["All/Artist a2 - Song a2.mp3"], PathsIn(_playlistFiles.Files["Road Trip.m3u8"]));
    }

    [Fact]
    public async Task Empty_answer_leaves_a_saved_playlist_and_its_m3u8_unchanged()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a2"));
        var service = CreateService();
        await service.AddPlaylistAsync(url);
        var savedFile = _playlistFiles.Files["Road Trip.m3u8"];

        // What servers up to 1.4.0 send when spotDL gives an empty list.
        _server.SetPlaylist(url, "Playlista");
        var result = Assert.Single(await service.UpdateAllAsync());

        Assert.Equal(PlaylistUpdateOutcome.Failed, result.Outcome);
        Assert.Equal(("Road Trip", 0, Sync.EmptySnapshotKept), (result.Name, result.RemovedCount, result.Error));
        var playlist = Assert.Single((await _store.LoadAsync()).Playlists);
        Assert.Equal(("Road Trip", "Road Trip.m3u8"), (playlist.Name, playlist.FileName));
        Assert.Equal([Id("a1"), Id("a2")], playlist.TrackIds);
        Assert.Equal(["Road Trip.m3u8"], _playlistFiles.Writes);
        Assert.Equal(savedFile, Assert.Single(_playlistFiles.Files).Value);
        Assert.Empty(_playlistFiles.Deletes);
    }

    [Fact]
    public async Task New_playlist_without_tracks_is_not_added_and_says_so()
    {
        _server.SetPlaylist(Url('A'), "Nothing yet");

        var result = await CreateService().AddPlaylistAsync(Url('A'));

        Assert.Equal((PlaylistUpdateOutcome.Failed, Sync.EmptySnapshotNew), (result.Outcome, result.Error));
        Assert.Empty((await _store.LoadAsync()).Playlists);
        Assert.Empty(_playlistFiles.Writes);
    }

    [Fact]
    public async Task Answer_without_a_name_keeps_the_saved_name()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"));
        var service = CreateService();
        await service.AddPlaylistAsync(url);

        _server.SetPlaylist(url, string.Empty, Track("a1"), Track("a2"));
        var result = Assert.Single(await service.UpdateAllAsync());

        Assert.Equal((PlaylistUpdateOutcome.Updated, "Road Trip", 1), (result.Outcome, result.Name, result.AddedCount));
        Assert.Equal(["Road Trip.m3u8"], _playlistFiles.Files.Keys);
    }

    [Fact]
    public async Task Renamed_playlist_gets_a_new_m3u8_and_the_old_file_is_deleted()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"));
        var service = CreateService();
        await service.AddPlaylistAsync(url);
        _playlistFiles.Writes.Clear();

        _server.SetPlaylist(url, "Road Trip 2027", Track("a1"));
        var result = Assert.Single(await service.UpdateAllAsync());

        Assert.Equal(PlaylistUpdateOutcome.Updated, result.Outcome);
        Assert.Equal(["Road Trip 2027.m3u8"], _playlistFiles.Writes);
        Assert.Equal(["Road Trip.m3u8"], _playlistFiles.Deletes);
        Assert.Equal(["Road Trip 2027.m3u8"], _playlistFiles.Files.Keys);
        Assert.Equal("Road Trip 2027.m3u8", (await _store.LoadAsync()).Playlists[0].FileName);
    }

    [Fact]
    public async Task Two_playlists_with_the_same_name_get_separate_m3u8_files()
    {
        var a = Url('A');
        var b = Url('B');
        _server.SetPlaylist(a, "Chill", Track("a1"));
        _server.SetPlaylist(b, "Chill", Track("b1"));
        var service = CreateService();

        await service.AddPlaylistAsync(a);
        await service.AddPlaylistAsync(b);

        Assert.Equal(["Chill (BBBBBB).m3u8", "Chill.m3u8"], _playlistFiles.Files.Keys.Order());
        Assert.Equal(["All/Artist b1 - Song b1.mp3"], PathsIn(_playlistFiles.Files["Chill (BBBBBB).m3u8"]));
    }

    [Fact]
    public async Task Snapshot_in_progress_is_polled_after_Retry_After_until_ready()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"));
        _server.SetPendingPolls(url, 3);
        var service = CreateService();

        var result = await service.AddPlaylistAsync(url);

        Assert.Equal(PlaylistUpdateOutcome.Updated, result.Outcome);
        Assert.Equal(4, _server.SnapshotRequests.Count);
        Assert.Equal(3, _delays.Count(d => d == TimeSpan.FromSeconds(7)));
    }

    [Fact]
    public async Task Snapshot_that_never_becomes_ready_fails_the_playlist_after_the_timeout()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"));
        _server.SetPendingPolls(url, int.MaxValue);
        var service = CreateService(new PlaylistUpdateOptions { TempDirectory = _tempDir, SnapshotTimeout = TimeSpan.FromSeconds(30) });

        var result = await service.AddPlaylistAsync(url);

        Assert.Equal(PlaylistUpdateOutcome.Failed, result.Outcome);
        Assert.Contains("did not read", result.Error, StringComparison.Ordinal);
        Assert.Equal(6, _server.SnapshotRequests.Count); // zapytania po 0, 7, 14, 21, 28 i 35 s; po 35 s ≥ 30 s koniec
        Assert.Empty(_server.CreatedJobs);
        Assert.Empty((await _store.LoadAsync()).Playlists);
    }

    [Fact]
    public async Task Large_set_of_new_tracks_is_ordered_in_chunks_within_the_server_limit()
    {
        var url = Url('A');
        var tracks = Enumerable.Range(0, 5).Select(i => Track("t" + i)).ToArray();
        _server.SetPlaylist(url, "Big", tracks);
        var service = CreateService(new PlaylistUpdateOptions { TempDirectory = _tempDir, MaxTrackIdsPerJob = 2 });

        var result = await service.AddPlaylistAsync(url);

        Assert.Equal(5, result.DownloadedCount);
        Assert.Equal([2, 2, 1], _server.CreatedJobs.Select(j => j.TrackIds!.Count));
        Assert.Equal(3, _server.DeletedJobs.Count);
    }

    [Fact]
    public async Task Update_with_no_playlists_says_how_to_add_one()
    {
        var service = CreateService();

        var results = await service.UpdateAllAsync();

        Assert.Empty(results);
        Assert.Contains("Share a playlist", service.StatusMessage, StringComparison.Ordinal);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task Corrupted_index_stops_the_update_instead_of_downloading_everything_again()
    {
        Directory.CreateDirectory(_tempDir);
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "library-index.json"), "{ not json");
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"));
        var service = CreateService();

        var result = await service.AddPlaylistAsync(url);

        Assert.Equal(PlaylistUpdateOutcome.Failed, result.Outcome);
        Assert.Contains("library index", service.StatusMessage, StringComparison.Ordinal);
        Assert.Empty(_server.SnapshotRequests);
        Assert.Empty(_server.CreatedJobs);
    }

    [Fact]
    public async Task Load_shows_saved_playlists_without_contacting_the_PC()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"));
        await CreateService().AddPlaylistAsync(url);
        _server.SnapshotRequests.Clear();
        var fresh = CreateService();
        var changes = 0;
        fresh.Changed += (_, _) => changes++;

        await fresh.LoadAsync();

        Assert.Equal("Road Trip", Assert.Single(fresh.Playlists).Name);
        Assert.Empty(_server.SnapshotRequests);
        Assert.True(changes > 0);
    }

    [Fact]
    public async Task Second_run_waits_for_the_first_and_IsRunning_covers_both()
    {
        var a = Url('A');
        var b = Url('B');
        _server.SetPlaylist(a, "Alpha", Track("a1"));
        _server.SetPlaylist(b, "Beta", Track("b1"));
        _server.HoldJobs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = CreateService();

        var first = service.AddPlaylistAsync(a);
        var second = service.AddPlaylistAsync(b);
        Assert.True(service.IsRunning);
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);

        _server.HoldJobs.SetResult();
        await Task.WhenAll(first, second);

        Assert.False(service.IsRunning);
        Assert.Equal(["Alpha", "Beta"], (await _store.LoadAsync()).Playlists.Select(p => p.Name));
    }

    [Fact]
    public async Task Run_cancelled_while_waiting_in_the_queue_does_not_leave_the_service_running()
    {
        var a = Url('A');
        var b = Url('B');
        _server.SetPlaylist(a, "Alpha", Track("a1"));
        _server.SetPlaylist(b, "Beta", Track("b1"));
        _server.HoldJobs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = CreateService();
        using var cancelQueued = new CancellationTokenSource();

        var first = service.AddPlaylistAsync(a);
        var queued = service.AddPlaylistAsync(b, cancelQueued.Token);
        cancelQueued.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        Assert.True(service.IsRunning); // pierwsza praca nadal trwa

        _server.HoldJobs.SetResult();
        await first;

        Assert.False(service.IsRunning);
        Assert.Equal("stop", _foreground.Calls[^1]);
        Assert.Equal(["Alpha"], (await _store.LoadAsync()).Playlists.Select(p => p.Name));

        // Kolejka nie została zablokowana: następne uruchomienie przechodzi normalnie.
        _server.HoldJobs = null;
        var next = await service.AddPlaylistAsync(b);
        Assert.Equal(PlaylistUpdateOutcome.Updated, next.Outcome);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task Name_assigned_by_the_store_is_saved_and_reused_instead_of_creating_new_files()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Chill", Track("a1"));
        _playlistFiles.ForeignFileNames.Add("Chill.m3u8"); // np. plik z poprzedniej instalacji aplikacji
        var service = CreateService();

        await service.AddPlaylistAsync(url);

        Assert.Equal("Chill (1).m3u8", (await _store.LoadAsync()).Playlists[0].FileName);

        _playlistFiles.Writes.Clear();
        _server.SetPlaylist(url, "Chill", Track("a1"), Track("a2"));
        var result = Assert.Single(await service.UpdateAllAsync());

        Assert.Equal(PlaylistUpdateOutcome.Updated, result.Outcome);
        Assert.Equal(["Chill (1).m3u8"], _playlistFiles.Writes);
        Assert.Empty(_playlistFiles.Deletes);
        Assert.Equal(["Chill (1).m3u8"], _playlistFiles.Files.Keys);
        Assert.Equal(["All/Artist a1 - Song a1.mp3", "All/Artist a2 - Song a2.mp3"], PathsIn(_playlistFiles.Files["Chill (1).m3u8"]));
        Assert.Equal("Chill (1).m3u8", (await _store.LoadAsync()).Playlists[0].FileName);
    }

    [Theory]
    [InlineData("http://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M", false)]
    [InlineData("https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M", true)]
    [InlineData("https://open.spotify.com/intl-pl/playlist/37i9dQZF1DXcBWIGoYBM5M?si=abc", true)]
    [InlineData("https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy", false)]
    [InlineData("https://open.spotify.com/track/4uLU6hMCjMI75M1A2tKUQC", false)]
    [InlineData("https://open.spotify.com/playlist/", false)]
    [InlineData("https://example.com/playlist/37i9dQZF1DXcBWIGoYBM5M", false)]
    [InlineData("not a url", false)]
    public void IsPlaylistUrl_recognizes_only_spotify_playlists(string url, bool expected) =>
        Assert.Equal(expected, PlaylistUpdateService.IsPlaylistUrl(url));

    private PlaylistUpdateService CreateService(PlaylistUpdateOptions? options = null) =>
        new(
            _server,
            _store,
            _library,
            _playlistFiles,
            options ?? new PlaylistUpdateOptions { TempDirectory = _tempDir, JobPollInterval = TimeSpan.FromSeconds(1) },
            (delay, _) =>
            {
                lock (_delays)
                {
                    _delays.Add(delay);
                }

                return Task.CompletedTask;
            },
            _foreground,
            new FixedTime(Now));

    private static string[] PathsIn(string m3u8) =>
        m3u8.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !line.StartsWith('#')).ToArray();

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
