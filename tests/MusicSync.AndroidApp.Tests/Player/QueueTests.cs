using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Services.Player;

namespace MusicSync.AndroidApp.Tests.Player;

public sealed class QueueTests
{
    private static PlayerTrack Track(string id, bool missing = false, int seconds = 180) =>
        new(id, "Tytuł " + id, ["Wykonawca"], null, TimeSpan.FromSeconds(seconds), id + ".mp3",
            missing ? string.Empty : "/music/" + id + ".mp3", missing);

    private static PlayerPlaylist Playlist(params PlayerTrack[] tracks) =>
        new("https://open.spotify.com/playlist/PL1", "Playlista", "https://open.spotify.com/playlist/PL1", tracks);

    [Fact]
    public void Queue_from_playlist_skips_missing_files_and_starts_at_requested_track()
    {
        var playlist = Playlist(Track("a"), Track("b", missing: true), Track("c"), Track("d"));

        var queue = PlaybackQueue.FromPlaylist(playlist, startTrackId: "c");

        Assert.Equal(["a", "c", "d"], queue.Tracks.Select(t => t.TrackId));
        Assert.Equal("c", queue.CurrentTrack!.TrackId);
        Assert.Equal(playlist.Id, queue.SourcePlaylistId);
    }

    [Fact]
    public void Start_at_missing_or_unknown_track_falls_back_to_first_playable_and_all_missing_gives_empty_queue()
    {
        var playlist = Playlist(Track("a", missing: true), Track("b"), Track("c"));

        Assert.Equal("b", PlaybackQueue.FromPlaylist(playlist, "a").CurrentTrack!.TrackId);
        Assert.Equal("b", PlaybackQueue.FromPlaylist(playlist, "nie-ma").CurrentTrack!.TrackId);

        var empty = PlaybackQueue.FromPlaylist(Playlist(Track("x", missing: true)));
        Assert.True(empty.IsEmpty);
        Assert.Null(empty.CurrentTrack);
        Assert.Null(empty.GetNextIndex(userInitiated: true));
        Assert.Null(empty.GetPreviousIndex());
        Assert.True(PlaybackQueue.FromTrack(Track("y", missing: true)).IsEmpty);
    }

    [Fact]
    public void Repeat_off_stops_at_the_end_and_repeat_playlist_wraps_both_ways()
    {
        var queue = PlaybackQueue.FromPlaylist(Playlist(Track("a"), Track("b"), Track("c")), "c");

        Assert.Null(queue.GetNextIndex(userInitiated: false));
        Assert.Equal(1, queue.GetPreviousIndex());

        var repeating = queue.WithRepeat(PlaybackRepeatMode.Playlist);
        Assert.Equal(0, repeating.GetNextIndex(userInitiated: false));
        Assert.Equal(2, repeating.WithCurrentIndex(0).GetPreviousIndex());
        Assert.Null(queue.WithCurrentIndex(0).GetPreviousIndex());
    }

    [Fact]
    public void Repeat_track_replays_at_end_of_track_but_next_button_moves_on_without_wrapping()
    {
        var queue = PlaybackQueue.FromPlaylist(Playlist(Track("a"), Track("b")), "a")
            .WithRepeat(PlaybackRepeatMode.Track);

        Assert.Equal(0, queue.GetNextIndex(userInitiated: false));
        Assert.Equal(1, queue.GetNextIndex(userInitiated: true));

        var last = queue.WithCurrentIndex(1);
        Assert.Equal(1, last.GetNextIndex(userInitiated: false));
        Assert.Null(last.GetNextIndex(userInitiated: true));
    }

    [Fact]
    public void Shuffle_order_is_a_permutation_starting_with_current_track_and_navigation_follows_it()
    {
        var tracks = Enumerable.Range(0, 20).Select(i => Track("t" + i)).ToArray();
        var queue = PlaybackQueue.FromPlaylist(Playlist(tracks), "t7").WithShuffle(true, new Random(1234));

        Assert.True(queue.Shuffle);
        Assert.Equal(7, queue.ShuffleOrder[0]);
        Assert.Equal(Enumerable.Range(0, 20), queue.ShuffleOrder.Order());
        Assert.NotEqual(Enumerable.Range(0, 20), queue.ShuffleOrder);
        Assert.Equal(queue.ShuffleOrder, queue.PlayOrder);

        // Następny i poprzedni idą po kolejności losowej, nie po kolejności playlisty.
        Assert.Equal(queue.ShuffleOrder[1], queue.GetNextIndex(userInitiated: true));
        var second = queue.WithCurrentIndex(queue.ShuffleOrder[1]);
        Assert.Equal(7, second.GetPreviousIndex());
        Assert.Equal(queue.ShuffleOrder[2], second.GetNextIndex(userInitiated: false));

        // Wyłączenie losowania wraca do kolejności playlisty od bieżącego utworu.
        var ordered = second.WithShuffle(false);
        Assert.Equal(Enumerable.Range(0, 20), ordered.PlayOrder);
        Assert.Equal(queue.ShuffleOrder[1] + 1, ordered.GetNextIndex(userInitiated: true));
    }

    [Fact]
    public void Shuffled_playlist_without_start_track_starts_on_a_random_track_first_in_order()
    {
        var tracks = Enumerable.Range(0, 10).Select(i => Track("t" + i)).ToArray();

        var queue = PlaybackQueue.FromPlaylist(Playlist(tracks), shuffle: true, random: new Random(42));

        Assert.Equal(queue.CurrentIndex, queue.ShuffleOrder[0]);
        Assert.Equal(Enumerable.Range(0, 10), queue.ShuffleOrder.Order());
    }

    [Fact]
    public void Player_state_changes_are_taken_over_and_invalid_values_are_ignored()
    {
        var queue = PlaybackQueue.FromPlaylist(Playlist(Track("a"), Track("b"), Track("c")), "a");

        var synced = queue.WithPlayerState(2, shuffle: true, [2, 0, 1], PlaybackRepeatMode.Playlist);
        Assert.Equal(2, synced.CurrentIndex);
        Assert.True(synced.Shuffle);
        Assert.Equal([2, 0, 1], synced.ShuffleOrder);
        Assert.Equal(PlaybackRepeatMode.Playlist, synced.Repeat);
        Assert.Equal(0, synced.GetNextIndex(userInitiated: true));

        var ignored = synced.WithPlayerState(7, shuffle: false, [0, 0, 1], (PlaybackRepeatMode)9);
        Assert.Equal(2, ignored.CurrentIndex);
        Assert.False(ignored.Shuffle);
        Assert.Equal([2, 0, 1], ignored.ShuffleOrder);
        Assert.Equal(PlaybackRepeatMode.Playlist, ignored.Repeat);
    }

    [Fact]
    public void Snapshot_restores_queue_position_shuffle_and_repeat_against_the_library()
    {
        var library = BuildLibrary(missingFiles: [], "a", "b", "c", "d");
        var queue = PlaybackQueue.FromPlaylist(library.AllTracks, "c")
            .WithShuffle(true, new Random(7))
            .WithRepeat(PlaybackRepeatMode.Playlist);

        var restored = PlaybackQueue.Restore(queue.ToSnapshot(TimeSpan.FromSeconds(42.5)), library);

        Assert.NotNull(restored);
        Assert.Equal(queue.Tracks.Select(t => t.TrackId), restored.Queue.Tracks.Select(t => t.TrackId));
        Assert.Equal("c", restored.Queue.CurrentTrack!.TrackId);
        Assert.Equal(TimeSpan.FromSeconds(42.5), restored.Position);
        Assert.True(restored.Queue.Shuffle);
        Assert.Equal(queue.ShuffleOrder, restored.Queue.ShuffleOrder);
        Assert.Equal(PlaybackRepeatMode.Playlist, restored.Queue.Repeat);
        Assert.Equal(PlayerLibrary.AllTracksPlaylistId, restored.Queue.SourcePlaylistId);
    }

    [Fact]
    public void Restore_skips_tracks_removed_or_without_file_and_moves_to_the_next_one_from_the_start()
    {
        var snapshot = new PlaybackQueueSnapshot(
            PlaybackQueueSnapshot.CurrentVersion, null, ["a", "b", "gone", "c", "d"], CurrentIndex: 1,
            PositionMs: 60_000, Shuffle: true, ShuffleOrder: [4, 1, 0, 3, 2], PlaybackRepeatMode.Off);
        // „b” (bieżący) nie ma pliku, „gone” zniknął z biblioteki.
        var library = BuildLibrary(missingFiles: ["b"], "a", "b", "c", "d");

        var restored = PlaybackQueue.Restore(snapshot, library);

        Assert.NotNull(restored);
        Assert.Equal(["a", "c", "d"], restored.Queue.Tracks.Select(t => t.TrackId));
        Assert.Equal("c", restored.Queue.CurrentTrack!.TrackId);
        Assert.Equal(TimeSpan.Zero, restored.Position);
        // Kolejność losowa d, a, c zachowana na nowych indeksach.
        Assert.Equal([2, 0, 1], restored.Queue.ShuffleOrder);
    }

    [Fact]
    public void Restore_when_current_is_last_and_gone_falls_back_to_previous_and_nothing_left_gives_null()
    {
        var library = BuildLibrary(missingFiles: ["c"], "a", "b", "c");
        var snapshot = new PlaybackQueueSnapshot(
            PlaybackQueueSnapshot.CurrentVersion, null, ["a", "b", "c"], 2, 5_000, false, [0, 1, 2], PlaybackRepeatMode.Off);

        Assert.Equal("b", PlaybackQueue.Restore(snapshot, library)!.Queue.CurrentTrack!.TrackId);

        var nothing = snapshot with { TrackIds = ["c", "zzz"], CurrentIndex = 0, ShuffleOrder = [0, 1] };
        Assert.Null(PlaybackQueue.Restore(nothing, library));
        Assert.Null(PlaybackQueue.Restore(null, library));
    }

    [Fact]
    public void Restore_tolerates_bad_values_index_out_of_range_position_past_end_and_broken_shuffle_order()
    {
        var library = BuildLibrary(missingFiles: [], "a", "b");
        var snapshot = new PlaybackQueueSnapshot(
            PlaybackQueueSnapshot.CurrentVersion, null, ["a", "b"], CurrentIndex: 99,
            PositionMs: 10_000_000, Shuffle: true, ShuffleOrder: [0, 0], PlaybackRepeatMode.Track);

        var restored = PlaybackQueue.Restore(snapshot, library, new Random(3));

        Assert.NotNull(restored);
        Assert.Equal("b", restored.Queue.CurrentTrack!.TrackId);
        Assert.Equal(TimeSpan.Zero, restored.Position);
        Assert.Equal([0, 1], restored.Queue.ShuffleOrder.Order());
        Assert.Equal(1, restored.Queue.ShuffleOrder[0]);
        Assert.Equal(PlaybackRepeatMode.Track, restored.Queue.Repeat);
    }

    private static PlayerLibrary BuildLibrary(string[] missingFiles, params string[] ids)
    {
        var index = new LibraryIndex();
        foreach (var id in ids)
        {
            index.UpsertTrack(new LibraryTrackEntry(id, id + ".mp3", "Tytuł " + id, ["Wykonawca"], null, 180));
        }

        return PlayerLibraryBuilder.Build(index, new FakeResolver(missingFiles.Select(f => f + ".mp3").ToHashSet()));
    }

    private sealed class FakeResolver(HashSet<string> missing) : ITrackFileResolver
    {
        public ResolvedTrackFile Resolve(LibraryTrackEntry track) =>
            new("/music/" + track.FileName, !missing.Contains(track.FileName));
    }
}
