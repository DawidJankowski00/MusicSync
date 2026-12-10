using MusicSync.AndroidApp.Services.Player;
using MusicSync.AndroidApp.Tests.Localization;
using MusicSync.AndroidApp.Tests.Player.ViewModels;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Tests.Player;

public sealed class NowPlayingViewModelTests
{
    private readonly PlayerLibrary _library = VmFixtures.Library();
    private readonly RecordingPlaybackController _controller = new();
    private readonly FakeLibraryProvider _provider;

    public NowPlayingViewModelTests() => _provider = new FakeLibraryProvider(_library);

    private NowPlayingViewModel Create(IPlayerLibraryProvider? libraryProvider = null, Action<Action>? dispatch = null) =>
        new(_controller, new PlayerCovers(new FallbackCoverArtSource()), libraryProvider ?? _provider, dispatch);

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(5, "0:05")]
    [InlineData(98, "1:38")]
    [InlineData(3724, "62:04")]
    [InlineData(-12, "0:00")]
    public void Format_time_formats_minutes_and_seconds_and_clamps_negative(int seconds, string expected)
    {
        Assert.Equal(expected, NowPlayingViewModel.FormatTime(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void Format_duration_handles_unknown_and_positive_durations()
    {
        Assert.Equal("--:--", NowPlayingViewModel.FormatDuration(null));
        Assert.Equal("--:--", NowPlayingViewModel.FormatDuration(TimeSpan.Zero));
        Assert.Equal("3:20", NowPlayingViewModel.FormatDuration(TimeSpan.FromSeconds(200)));
    }

    [Fact]
    public void Attach_shows_track_info_source_label_and_reuses_cover_for_same_track()
    {
        var rock = _library.FindPlaylist(VmFixtures.P1)!;
        var bohemian = _library.FindTrack("t2")!;
        _controller.SetStatus(new PlaybackStatus(
            rock.PlayableTracks.ToList(),
            0,
            [0, 1],
            TimeSpan.FromSeconds(45),
            TimeSpan.FromSeconds(355),
            IsPlaying: true,
            IsBuffering: false,
            Shuffle: false,
            PlaybackRepeatMode.Off,
            rock.Id));

        var vm = Create();
        vm.Attach();

        Assert.True(vm.HasTrack);
        Assert.Equal("Playing from playlist Rock", vm.SourceLabel);
        Assert.Equal("Bohemian", vm.Title);
        Assert.Equal("Queen", vm.Artists);
        Assert.Equal("0:45", vm.PositionText);
        Assert.Equal("5:55", vm.DurationText);
        Assert.Equal(45d / 355d, vm.Progress, 3);
        Assert.True(vm.CanSeek);
        Assert.Equal("Queue (2)", vm.QueueButtonText);
        var cover = vm.Cover;

        // Kolejna sekunda odtwarzania nie tworzy nowej okładki.
        _controller.SetStatus(_controller.Status with { Position = TimeSpan.FromSeconds(90) });
        Assert.Same(cover, vm.Cover);
        Assert.Equal("1:30", vm.PositionText);

        // Zmiana utworu tworzy nową okładkę.
        _controller.SetStatus(_controller.Status with { CurrentIndex = 1, Position = TimeSpan.Zero });
        Assert.NotSame(cover, vm.Cover);
        Assert.Equal("Call Me Maybe", vm.Title);
    }

    [Fact]
    public void Source_label_distinguishes_all_tracks_and_single_track()
    {
        var track = _library.FindTrack("t4")!;
        _controller.SetStatus(FakePlaybackController.StatusOf(track, PlayerLibrary.AllTracksPlaylistId));
        var vm = Create();
        vm.Attach();
        Assert.Equal("Playing from: All tracks", vm.SourceLabel);

        _controller.SetStatus(FakePlaybackController.StatusOf(track, null));
        Assert.Equal("Playing track", vm.SourceLabel);

        _controller.SetStatus(PlaybackStatus.Empty);
        Assert.False(vm.HasTrack);
        Assert.False(vm.CanSeek);
        Assert.Equal("--:--", vm.DurationText);
        Assert.Equal("Queue", vm.QueueButtonText);

        using (new UiCultureScope("pl-PL"))
        {
            _controller.SetStatus(FakePlaybackController.StatusOf(track, PlayerLibrary.AllTracksPlaylistId));
            Assert.Equal("Odtwarzanie z: Wszystkie utwory", vm.SourceLabel);

            _controller.SetStatus(FakePlaybackController.StatusOf(track, null));
            Assert.Equal("Odtwarzanie utworu", vm.SourceLabel);
        }
    }

    [Fact]
    public async Task Transport_buttons_delegate_and_repeat_cycles_through_all_three_modes()
    {
        var vm = Create();
        var track = _library.FindTrack("t1")!;
        _controller.SetStatus(FakePlaybackController.StatusOf(track, VmFixtures.P1, playing: true));
        vm.Attach();

        Assert.False(vm.IsShuffle);
        Assert.False(vm.IsRepeatActive);
        Assert.False(vm.IsRepeatTrack);

        await vm.TogglePlayPauseAsync();
        await vm.PreviousAsync();
        await vm.NextAsync();
        await vm.ToggleShuffleAsync();
        await vm.CycleRepeatAsync(); // Off -> Playlist
        _controller.SetStatus(_controller.Status with { Shuffle = true, Repeat = PlaybackRepeatMode.Playlist });
        Assert.True(vm.IsShuffle);
        Assert.True(vm.IsRepeatActive);
        Assert.False(vm.IsRepeatTrack);
        Assert.Equal("\u21BB", vm.RepeatGlyph);

        await vm.CycleRepeatAsync(); // Playlist -> Track
        _controller.SetStatus(_controller.Status with { Repeat = PlaybackRepeatMode.Track });
        Assert.True(vm.IsRepeatActive);
        Assert.True(vm.IsRepeatTrack);
        Assert.Equal("\u21BB1", vm.RepeatGlyph);

        await vm.CycleRepeatAsync(); // Track -> Off
        _controller.SetStatus(_controller.Status with { Repeat = PlaybackRepeatMode.Off });
        Assert.False(vm.IsRepeatActive);
        Assert.False(vm.IsRepeatTrack);

        Assert.Equal(
            [
                "toggle",
                "previous",
                "next",
                "shuffle:True",
                "repeat:Playlist",
                "repeat:Track",
                "repeat:Off"
            ],
            _controller.Calls);
    }

    [Fact]
    public async Task Seek_preview_ignores_status_ticks_while_dragging_and_commits_clamped_position()
    {
        var track = _library.FindTrack("t1")!; // 200 s
        _controller.SetStatus(FakePlaybackController.StatusOf(
            track,
            VmFixtures.P1,
            position: TimeSpan.FromSeconds(20),
            duration: TimeSpan.FromSeconds(200)));
        var vm = Create();
        vm.Attach();

        vm.BeginSeek();
        vm.PreviewSeek(0.75);
        Assert.Equal(0.75, vm.Progress, 3);
        Assert.Equal("2:30", vm.PositionText);
        Assert.Empty(_controller.Calls);

        // Tyknięcie z odtwarzacza w trakcie przeciągania nie może cofnąć suwaka.
        _controller.SetStatus(_controller.Status with { Position = TimeSpan.FromSeconds(21) });
        Assert.Equal(0.75, vm.Progress, 3);
        Assert.Equal("2:30", vm.PositionText);

        await vm.CommitSeekAsync(0.5);
        Assert.Equal(0.5, vm.Progress, 3);
        Assert.Equal("1:40", vm.PositionText);
        Assert.Equal(["seek:100000"], _controller.Calls);

        // Poza zakresem [0, 1] jest przycinane.
        await vm.CommitSeekAsync(1.5);
        Assert.Equal("seek:200000", _controller.Calls[^1]);
    }

    [Fact]
    public async Task Seek_is_ignored_when_duration_is_unknown()
    {
        var track = _library.FindTrack("t1")!;
        _controller.SetStatus(FakePlaybackController.StatusOf(track, null) with { Duration = null });
        var vm = Create();
        vm.Attach();

        Assert.False(vm.CanSeek);
        await vm.CommitSeekAsync(0.5);
        Assert.Empty(_controller.Calls);
    }

    [Fact]
    public void Status_changes_are_marshalled_through_dispatcher_and_stop_after_detach()
    {
        var dispatched = new List<Action>();
        var vm = Create(dispatch: dispatched.Add);
        vm.Attach();
        dispatched.Clear();

        _controller.SetStatus(FakePlaybackController.StatusOf(_library.FindTrack("t1")!, null));
        Assert.False(vm.HasTrack);
        Assert.Single(dispatched);

        dispatched[0]();
        Assert.True(vm.HasTrack);

        vm.Detach();
        dispatched.Clear();
        _controller.SetStatus(PlaybackStatus.Empty);
        Assert.Empty(dispatched);
    }
}

public sealed class QueueViewModelTests
{
    private readonly PlayerLibrary _library = VmFixtures.Library();
    private readonly RecordingPlaybackController _controller = new();

    private QueueViewModel Create(Action<Action>? dispatch = null) =>
        new(_controller, new PlayerCovers(new FallbackCoverArtSource()), dispatch);

    private IReadOnlyList<PlayerTrack> PlayableTracks() =>
        [_library.FindTrack("t1")!, _library.FindTrack("t2")!, _library.FindTrack("t3")!, _library.FindTrack("t4")!];

    [Fact]
    public async Task Shows_current_track_upcoming_in_order_and_skips_by_queue_index()
    {
        var tracks = PlayableTracks(); // Call Me Maybe (0), Bohemian (1), Calling You (2), Dancing (3)
        _controller.SetStatus(new PlaybackStatus(
            tracks,
            CurrentIndex: 1,
            PlayOrder: [0, 1, 2, 3],
            Position: TimeSpan.FromSeconds(10),
            Duration: TimeSpan.FromSeconds(355),
            IsPlaying: true,
            IsBuffering: false,
            Shuffle: false,
            PlaybackRepeatMode.Off,
            PlayerLibrary.AllTracksPlaylistId));

        var vm = Create();
        vm.Attach();

        Assert.True(vm.HasCurrent);
        Assert.False(vm.IsEmpty);
        Assert.Equal("Bohemian", vm.CurrentItem!.Title);
        Assert.Equal(1, vm.CurrentItem.QueueIndex);
        Assert.Equal(["Calling You", "Dancing"], vm.Upcoming.Select(i => i.Title));
        Assert.Equal("2 more tracks", vm.Subtitle);

        await vm.SkipToAsync(vm.Upcoming[1]);
        Assert.Equal(["skip:3"], _controller.Calls);
    }

    [Fact]
    public async Task Shuffle_shows_upcoming_in_play_order_but_preserves_original_queue_index_when_skipping()
    {
        var tracks = PlayableTracks();
        _controller.SetStatus(new PlaybackStatus(
            tracks,
            CurrentIndex: 2,
            PlayOrder: [2, 0, 3, 1],
            Position: TimeSpan.Zero,
            Duration: TimeSpan.FromSeconds(240),
            IsPlaying: true,
            IsBuffering: false,
            Shuffle: true,
            PlaybackRepeatMode.Playlist,
            PlayerLibrary.AllTracksPlaylistId));

        var vm = Create();
        vm.Attach();

        Assert.Equal("Calling You", vm.CurrentItem!.Title);
        Assert.Equal(["Call Me Maybe", "Dancing", "Bohemian"], vm.Upcoming.Select(i => i.Title));
        Assert.Equal([0, 3, 1], vm.Upcoming.Select(i => i.QueueIndex));
        Assert.StartsWith("Shuffle", vm.Subtitle, StringComparison.Ordinal);

        await vm.SkipToAsync(vm.Upcoming[2]); // Bohemian jest 3. na liście następnych, ale ma QueueIndex = 1
        Assert.Equal(["skip:1"], _controller.Calls);
    }

    [Fact]
    public void Empty_queue_and_detach_behave_cleanly()
    {
        var dispatched = new List<Action>();
        var vm = Create(dispatched.Add);
        vm.Attach();

        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasCurrent);
        Assert.Empty(vm.Upcoming);

        _controller.SetStatus(FakePlaybackController.StatusOf(_library.FindTrack("t1")!, null));
        Assert.Single(dispatched);
        dispatched[0]();
        Assert.True(vm.HasCurrent);
        Assert.True(vm.HasNoUpcoming);
        Assert.Equal("End of queue", vm.Subtitle);

        vm.Detach();
        dispatched.Clear();
        _controller.SetStatus(PlaybackStatus.Empty);
        Assert.Empty(dispatched);
    }

    [Fact]
    public void Position_ticks_do_not_rebuild_upcoming_or_replace_current_item_but_track_change_rebuilds()
    {
        var tracks = PlayableTracks();
        _controller.SetStatus(new PlaybackStatus(
            tracks,
            CurrentIndex: 1,
            PlayOrder: [0, 1, 2, 3],
            Position: TimeSpan.FromSeconds(10),
            Duration: TimeSpan.FromSeconds(355),
            IsPlaying: true,
            IsBuffering: false,
            Shuffle: false,
            PlaybackRepeatMode.Off,
            PlayerLibrary.AllTracksPlaylistId));

        var vm = Create();
        vm.Attach();

        var initialCurrent = vm.CurrentItem;
        var collectionChanges = 0;
        var propertyChanges = 0;
        vm.Upcoming.CollectionChanged += (_, _) => collectionChanges++;
        vm.PropertyChanged += (_, _) => propertyChanges++;

        // Świeża tablica PlayOrder (jak w PlaybackQueue.PlayOrder bez Shuffle) + tyknięcie pozycji i pauza.
        _controller.SetStatus(_controller.Status with
        {
            Position = TimeSpan.FromSeconds(11),
            PlayOrder = [0, 1, 2, 3]
        });
        _controller.SetStatus(_controller.Status with
        {
            Position = TimeSpan.FromSeconds(12),
            IsPlaying = false
        });

        Assert.Equal(0, collectionChanges);
        Assert.Equal(0, propertyChanges);
        Assert.Same(initialCurrent, vm.CurrentItem);
        Assert.Equal(["Calling You", "Dancing"], vm.Upcoming.Select(i => i.Title));

        // Zmiana bieżącego utworu przebudowuje listę.
        _controller.SetStatus(_controller.Status with { CurrentIndex = 2, Position = TimeSpan.Zero });
        Assert.True(collectionChanges > 0);
        Assert.Equal("Calling You", vm.CurrentItem!.Title);
        Assert.Equal(["Dancing"], vm.Upcoming.Select(i => i.Title));

        // Zmiana kolejności (Shuffle) również przebudowuje listę.
        collectionChanges = 0;
        _controller.SetStatus(_controller.Status with
        {
            Shuffle = true,
            PlayOrder = [2, 0, 3, 1]
        });
        Assert.True(collectionChanges > 0);
        Assert.Equal(["Call Me Maybe", "Dancing", "Bohemian"], vm.Upcoming.Select(i => i.Title));
    }

    [Fact]
    public void Last_track_with_repeat_playlist_does_not_say_end_of_queue()
    {
        var tracks = PlayableTracks();
        _controller.SetStatus(new PlaybackStatus(
            tracks,
            CurrentIndex: 3,
            PlayOrder: [0, 1, 2, 3],
            Position: TimeSpan.FromSeconds(5),
            Duration: TimeSpan.FromSeconds(240),
            IsPlaying: true,
            IsBuffering: false,
            Shuffle: false,
            PlaybackRepeatMode.Off,
            PlayerLibrary.AllTracksPlaylistId));

        var vm = Create();
        vm.Attach();

        Assert.Empty(vm.Upcoming);
        Assert.Equal("End of queue", vm.Subtitle);

        var collectionChanges = 0;
        vm.Upcoming.CollectionChanged += (_, _) => collectionChanges++;

        _controller.SetStatus(_controller.Status with { Repeat = PlaybackRepeatMode.Playlist });
        Assert.Equal(0, collectionChanges);
        Assert.Equal("Repeat playlist", vm.Subtitle);

        using (new UiCultureScope("pl-PL"))
        {
            _controller.SetStatus(_controller.Status with { Repeat = PlaybackRepeatMode.Off });
            Assert.Equal("Koniec kolejki", vm.Subtitle);

            _controller.SetStatus(_controller.Status with { Repeat = PlaybackRepeatMode.Playlist });
            Assert.Equal("Powtarzanie playlisty", vm.Subtitle);
        }
    }
}

internal sealed class RecordingPlaybackController : IPlaybackController
{
    public List<string> Calls { get; } = [];

    public PlaybackStatus Status { get; private set; } = PlaybackStatus.Empty;

    public event EventHandler<PlaybackStatus>? StatusChanged;

    public void SetStatus(PlaybackStatus status)
    {
        Status = status;
        StatusChanged?.Invoke(this, status);
    }

    public Task PlayPlaylistAsync(PlayerPlaylist playlist, string? startTrackId = null, CancellationToken cancellationToken = default) =>
        Record($"playlist:{playlist.Id}:{startTrackId}");

    public Task PlayTrackAsync(PlayerTrack track, CancellationToken cancellationToken = default) =>
        Record($"track:{track.TrackId}");

    public Task PauseAsync() => Record("pause");

    public Task ResumeAsync() => Record("resume");

    public Task TogglePlayPauseAsync() => Record("toggle");

    public Task NextAsync() => Record("next");

    public Task PreviousAsync() => Record("previous");

    public Task SeekAsync(TimeSpan position) => Record($"seek:{(long)position.TotalMilliseconds}");

    public Task SkipToQueueItemAsync(int queueIndex) => Record($"skip:{queueIndex}");

    public Task SetShuffleAsync(bool enabled) => Record($"shuffle:{enabled}");

    public Task SetRepeatAsync(PlaybackRepeatMode mode) => Record($"repeat:{mode}");

    public Task RestoreAsync(CancellationToken cancellationToken = default) => Record("restore");

    private Task Record(string call)
    {
        Calls.Add(call);
        return Task.CompletedTask;
    }
}
