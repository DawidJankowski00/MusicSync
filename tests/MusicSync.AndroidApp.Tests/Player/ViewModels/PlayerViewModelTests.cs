using MusicSync.AndroidApp.Services.Player;
using MusicSync.AndroidApp.Tests.Localization;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Tests.Player.ViewModels;

public sealed class PlayerHomeViewModelTests
{
    private readonly FakeLibraryProvider _provider = new(VmFixtures.Library());
    private readonly FakeHistory _history = new();
    private readonly FakePlaybackController _controller;
    private readonly FakeNavigator _navigator = new();

    public PlayerHomeViewModelTests() => _controller = new FakePlaybackController(_history);

    private PlayerHomeViewModel Create(int hour = 8) =>
        new(_provider, _controller, _history, _navigator, new PlayerCovers(new FallbackCoverArtSource()), new FixedLocalTime(hour));

    [Theory]
    [InlineData(7, "Good morning")]
    [InlineData(14, "Good afternoon")]
    [InlineData(21, "Good evening")]
    [InlineData(2, "Good evening")]
    public void Greeting_depends_on_the_time_of_day(int hour, string expected)
    {
        Assert.Equal(expected, Create(hour).Greeting);
    }

    [Theory]
    [InlineData(7, "Dzień dobry")]
    [InlineData(14, "Miłego dnia")]
    [InlineData(21, "Dobry wieczór")]
    [InlineData(2, "Dobry wieczór")]
    public void Greeting_uses_polish_in_polish_culture(int hour, string expected)
    {
        using var _ = new UiCultureScope("pl-PL");
        Assert.Equal(expected, Create(hour).Greeting);
    }

    [Theory]
    [InlineData(1, "1 track")]
    [InlineData(2, "2 tracks")]
    [InlineData(5, "5 tracks")]
    [InlineData(12, "12 tracks")]
    [InlineData(22, "22 tracks")]
    [InlineData(112, "112 tracks")]
    public void Track_count_uses_english_plural(int count, string expected)
    {
        Assert.Equal(expected, PlayerFormat.TrackCount(count));
    }

    [Theory]
    [InlineData(1, "1 utwór")]
    [InlineData(2, "2 utwory")]
    [InlineData(5, "5 utworów")]
    [InlineData(12, "12 utworów")]
    [InlineData(22, "22 utwory")]
    [InlineData(112, "112 utworów")]
    public void Track_count_uses_polish_plural(int count, string expected)
    {
        using var _ = new UiCultureScope("pl-PL");
        Assert.Equal(expected, PlayerFormat.TrackCount(count));
    }

    [Fact]
    public async Task Refresh_builds_tiles_with_all_tracks_first_and_playlists_with_track_counts()
    {
        var vm = Create();
        await vm.RefreshAsync();

        Assert.Equal(["All tracks", "Pop", "Rock"], vm.Tiles.Select(t => t.Name));
        Assert.Equal(["Pop", "Rock"], vm.Playlists.Select(p => p.Name));
        // Rock has 3 entries, but one lacks a file — only playable tracks count.
        Assert.Equal("2 tracks", vm.Playlists.Single(p => p.Name == "Rock").CountText);
        Assert.True(vm.HasContent);
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task Tiles_are_limited_to_six_and_recently_played_playlists_come_first()
    {
        _provider.Library = VmFixtures.Library(extraPlaylists: 10);
        await _history.RecordPlaylistAsync(_provider.Library.FindPlaylist(VmFixtures.P1)!);
        var vm = Create();
        await vm.RefreshAsync();

        Assert.Equal(PlayerHomeViewModel.TileCount, vm.Tiles.Count);
        Assert.Equal("All tracks", vm.Tiles[0].Name);
        Assert.Equal("Rock", vm.Tiles[1].Name);
    }

    [Fact]
    public async Task Recent_row_resolves_history_and_skips_items_missing_from_the_library()
    {
        var library = _provider.Library;
        await _history.RecordTrackAsync(library.FindTrack("t4")!);
        await _history.RecordAsync(new PlaybackHistoryEntry(PlaybackHistoryItemKind.Track, "nie-ma", "Duch", null, DateTimeOffset.UtcNow));
        await _history.RecordPlaylistAsync(library.FindPlaylist(VmFixtures.P2)!);
        var vm = Create();
        await vm.RefreshAsync();

        Assert.Equal(["Pop", "Dancing"], vm.Recent.Select(r => r.Title));
        Assert.True(vm.HasRecent);
    }

    [Fact]
    public async Task Tapping_a_tile_plays_the_playlist_and_it_appears_in_recent()
    {
        var vm = Create();
        await vm.RefreshAsync();
        Assert.Empty(vm.Recent);

        await vm.PlayTileAsync(vm.Tiles.Single(t => t.Name == "Rock"));

        Assert.Equal([$"playlist:{VmFixtures.P1}:"], _controller.Calls);
        Assert.Equal(["Rock"], vm.Recent.Select(r => r.Title));
    }

    [Fact]
    public async Task Tapping_a_recent_track_plays_just_that_track()
    {
        await _history.RecordTrackAsync(_provider.Library.FindTrack("t4")!);
        var vm = Create();
        await vm.RefreshAsync();

        await vm.PlayRecentAsync(vm.Recent.Single());

        Assert.Equal(["track:t4"], _controller.Calls);
    }

    [Fact]
    public async Task Refresh_picks_up_a_library_changed_by_a_playlist_update()
    {
        var vm = Create();
        await vm.RefreshAsync();
        Assert.Equal(2, vm.Playlists.Count);

        _provider.Library = VmFixtures.Library(extraPlaylists: 1);
        await vm.RefreshAsync();

        Assert.Equal(3, vm.Playlists.Count);
        Assert.Contains(vm.Playlists, p => p.Name == "Extra 00");
    }

    [Fact]
    public async Task Empty_library_shows_the_empty_state()
    {
        _provider.Library = VmFixtures.EmptyLibrary();
        var vm = Create();
        Assert.False(vm.IsEmpty); // przed wczytaniem nie pokazujemy pustego stanu

        await vm.RefreshAsync();

        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasContent);
        Assert.Empty(vm.Tiles);
    }

    [Fact]
    public async Task Tracks_filter_lists_only_playable_tracks_and_tap_plays_from_the_whole_library()
    {
        var vm = Create();
        await vm.RefreshAsync();
        Assert.Empty(vm.Tracks);

        vm.SetFilter(PlayerHomeFilter.Tracks);

        Assert.True(vm.IsTracksFilter);
        Assert.Equal(4, vm.Tracks.Count);
        Assert.DoesNotContain(vm.Tracks, t => t.Track.TrackId == "t5");

        await vm.PlayTrackItemAsync(vm.Tracks.First(t => t.Track.TrackId == "t3"));
        Assert.Equal(["playlist:all-tracks:t3"], _controller.Calls);
    }

    [Fact]
    public async Task Playlist_without_playable_files_is_not_started()
    {
        var index = new MusicSync.AndroidApp.Services.LibraryIndex();
        index.UpsertTrack(new MusicSync.AndroidApp.Services.LibraryTrackEntry("m", "missing.mp3", "Brak", ["X"]));
        index.UpsertPlaylist(new MusicSync.AndroidApp.Services.SyncedPlaylistEntry(VmFixtures.P1, "Puste", ["m"]));
        _provider.Library = PlayerLibraryBuilder.Build(index, new AllExistResolver());
        var vm = Create();
        await vm.RefreshAsync();

        await vm.PlayTileAsync(vm.Playlists.Single());

        Assert.Empty(_controller.Calls);
        Assert.NotEmpty(vm.StatusMessage);
    }

    [Fact]
    public async Task Search_icon_and_playlist_rows_navigate()
    {
        var vm = Create();
        await vm.RefreshAsync();

        await vm.OpenSearchAsync();
        await vm.OpenPlaylistAsync(vm.Playlists.Single(p => p.Name == "Pop"));

        Assert.Equal(["search", $"playlist:{VmFixtures.P2}"], _navigator.Calls);
    }
}

public sealed class SearchViewModelTests
{
    private readonly FakeLibraryProvider _provider = new(VmFixtures.Library());
    private readonly FakePlaybackController _controller = new();
    private readonly FakeNavigator _navigator = new();

    private async Task<SearchViewModel> CreateAsync()
    {
        var vm = new SearchViewModel(_provider, _controller, _navigator, new PlayerCovers(new FallbackCoverArtSource()));
        await vm.LoadAsync();
        return vm;
    }

    [Fact]
    public async Task Results_update_live_with_playlists_and_tracks()
    {
        var vm = await CreateAsync();
        Assert.False(vm.HasQuery);
        Assert.False(vm.ShowNoResults);

        vm.Query = "call";
        Assert.Equal(["Call Me Maybe", "Calling You"], vm.Tracks.Select(t => t.Title));
        Assert.Empty(vm.Playlists);

        vm.Query = "ro";
        Assert.Equal(["Rock"], vm.Playlists.Select(p => p.Name));

        vm.Query = "";
        Assert.False(vm.HasResults);
        Assert.Empty(vm.Tracks);
    }

    [Fact]
    public async Task Query_without_matches_reports_no_results_and_hides_missing_files()
    {
        var vm = await CreateAsync();

        vm.Query = "zaginiony";

        Assert.True(vm.ShowNoResults);
        Assert.Empty(vm.Tracks);
    }

    [Fact]
    public async Task Tapping_a_track_plays_it_and_tapping_a_playlist_opens_it()
    {
        var vm = await CreateAsync();
        vm.Query = "calling";
        await vm.PlayTrackAsync(vm.Tracks.Single());
        vm.Query = "pop";
        await vm.OpenPlaylistAsync(vm.Playlists.Single());

        Assert.Equal(["track:t3"], _controller.Calls);
        Assert.Equal([$"playlist:{VmFixtures.P2}"], _navigator.Calls);
    }

    [Fact]
    public async Task Results_are_applied_through_the_dispatcher_after_a_background_library_load()
    {
        var pending = new List<Action>();
        var provider = new DelegatePlayerLibraryProvider(async _ =>
        {
            await Task.Delay(10).ConfigureAwait(false); // kończy się na wątku puli, jak odczyt indeksu na telefonie
            return VmFixtures.Library();
        });
        var vm = new SearchViewModel(provider, _controller, _navigator, new PlayerCovers(new FallbackCoverArtSource()), pending.Add)
        {
            Query = "dancing"
        };

        await vm.LoadAsync();

        // Nic nie zmienia kolekcji widoku, dopóki wątek UI nie wykona zakolejkowanej pracy.
        Assert.Empty(vm.Tracks);
        Assert.NotEmpty(pending);

        foreach (var action in pending.ToList())
        {
            action();
        }

        Assert.Single(vm.Tracks);
    }

    [Fact]
    public async Task Query_typed_before_the_library_loaded_is_applied_after_loading()
    {
        var vm = new SearchViewModel(_provider, _controller, _navigator, new PlayerCovers(new FallbackCoverArtSource()))
        {
            Query = "dancing"
        };
        Assert.Empty(vm.Tracks);

        await vm.LoadAsync();

        Assert.Single(vm.Tracks);
    }
}

public sealed class PlaylistDetailViewModelTests
{
    private readonly FakeLibraryProvider _provider = new(VmFixtures.Library());
    private readonly FakePlaybackController _controller = new();

    private async Task<PlaylistDetailViewModel> CreateAsync(string id = VmFixtures.P1)
    {
        var vm = new PlaylistDetailViewModel(_provider, _controller, new PlayerCovers(new FallbackCoverArtSource()));
        await vm.LoadAsync(id);
        return vm;
    }

    [Fact]
    public async Task Shows_name_count_and_duration_of_playable_tracks()
    {
        var vm = await CreateAsync();

        Assert.True(vm.IsFound);
        Assert.Equal("Rock", vm.Title);
        // Bohemian 355 s + Call Me Maybe 200 s = 555 s ≈ 9 min; missing-file track is skipped.
        Assert.Equal("2 tracks · 9 min", vm.Subtitle);
        Assert.Equal(["Bohemian", "Call Me Maybe"], vm.Tracks.Select(t => t.Title));
        Assert.Equal("5:55", vm.Tracks[0].DurationText);
    }

    [Fact]
    public async Task Unknown_playlist_is_reported_as_not_found()
    {
        var vm = await CreateAsync("https://open.spotify.com/playlist/NOPE");

        Assert.False(vm.IsFound);
        Assert.True(vm.IsNotFound);
        Assert.False(vm.CanPlay);
    }

    [Fact]
    public async Task Play_turns_shuffle_off_and_Shuffle_turns_it_on_before_starting()
    {
        var vm = await CreateAsync();

        await vm.PlayAsync();
        await vm.ShuffleAsync();

        Assert.Equal(
            ["shuffle:False", $"playlist:{VmFixtures.P1}:", "shuffle:True", $"playlist:{VmFixtures.P1}:"],
            _controller.Calls);
    }

    [Fact]
    public async Task Tapping_a_track_starts_the_playlist_from_that_track()
    {
        var vm = await CreateAsync();

        await vm.PlayTrackAsync(vm.Tracks.Single(t => t.Track.TrackId == "t1"));

        Assert.Equal([$"playlist:{VmFixtures.P1}:t1"], _controller.Calls);
    }

    [Fact]
    public async Task Currently_playing_track_is_highlighted_only_for_its_own_playlist()
    {
        var vm = await CreateAsync();
        vm.Attach();
        var bohemian = _provider.Library.FindTrack("t2")!;

        _controller.SetStatus(FakePlaybackController.StatusOf(bohemian, VmFixtures.P1));
        Assert.Equal(["Bohemian"], vm.Tracks.Where(t => t.IsCurrent).Select(t => t.Title));

        // Ten sam utwór grany z innej playlisty nie wyróżnia go tutaj.
        _controller.SetStatus(FakePlaybackController.StatusOf(bohemian, VmFixtures.P2));
        Assert.DoesNotContain(vm.Tracks, t => t.IsCurrent);

        vm.Detach();
        _controller.SetStatus(FakePlaybackController.StatusOf(bohemian, VmFixtures.P1));
        Assert.DoesNotContain(vm.Tracks, t => t.IsCurrent);
    }

    [Fact]
    public async Task Highlight_is_applied_on_attach_when_a_track_is_already_playing()
    {
        var vm = await CreateAsync();
        _controller.SetStatus(FakePlaybackController.StatusOf(_provider.Library.FindTrack("t1")!, VmFixtures.P1));

        vm.Attach();

        Assert.Equal(["Call Me Maybe"], vm.Tracks.Where(t => t.IsCurrent).Select(t => t.Title));
    }
}

public sealed class MiniPlayerViewModelTests
{
    private readonly FakePlaybackController _controller = new();
    private readonly FakeNavigator _navigator = new();
    private readonly PlayerTrack _track = VmFixtures.Library().FindTrack("t2")!;

    private MiniPlayerViewModel Create() =>
        new(_controller, _navigator, new PlayerCovers(new FallbackCoverArtSource()));

    [Fact]
    public void Is_hidden_until_a_track_is_in_the_queue()
    {
        var vm = Create();
        Assert.False(vm.IsVisible);

        _controller.SetStatus(FakePlaybackController.StatusOf(_track, null));
        Assert.True(vm.IsVisible);
        Assert.Equal("Bohemian", vm.Title);
        Assert.Equal("Queen", vm.Artists);

        _controller.SetStatus(PlaybackStatus.Empty);
        Assert.False(vm.IsVisible);
    }

    [Fact]
    public void Starts_visible_when_the_player_already_has_a_track()
    {
        _controller.SetStatus(FakePlaybackController.StatusOf(_track, null));

        Assert.True(Create().IsVisible);
    }

    [Fact]
    public void Progress_follows_position_and_glyph_follows_play_state()
    {
        var vm = Create();

        _controller.SetStatus(FakePlaybackController.StatusOf(_track, null, playing: true,
            position: TimeSpan.FromSeconds(100), duration: TimeSpan.FromSeconds(200)));
        Assert.Equal(0.5, vm.Progress, 3);
        Assert.True(vm.IsPlaying);
        var playingGlyph = vm.PlayPauseGlyph;

        _controller.SetStatus(FakePlaybackController.StatusOf(_track, null, playing: false,
            position: TimeSpan.FromSeconds(400), duration: TimeSpan.FromSeconds(200)));
        Assert.Equal(1.0, vm.Progress); // ograniczone do 1
        Assert.NotEqual(playingGlyph, vm.PlayPauseGlyph);
    }

    [Fact]
    public void Unknown_duration_gives_zero_progress()
    {
        var vm = Create();
        var status = FakePlaybackController.StatusOf(_track, null, position: TimeSpan.FromSeconds(30)) with { Duration = null };

        _controller.SetStatus(status);

        Assert.Equal(0, vm.Progress);
    }

    [Fact]
    public async Task Toggle_and_open_delegate_to_player_and_navigator()
    {
        var vm = Create();

        await vm.TogglePlayPauseAsync();
        await vm.OpenAsync();

        Assert.Equal(["toggle"], _controller.Calls);
        Assert.Equal(["nowplaying"], _navigator.Calls);
    }

    [Fact]
    public void Cover_is_replaced_only_when_the_track_changes()
    {
        var vm = Create();
        _controller.SetStatus(FakePlaybackController.StatusOf(_track, null));
        var first = vm.Cover;

        _controller.SetStatus(FakePlaybackController.StatusOf(_track, null, position: TimeSpan.FromSeconds(5)));
        Assert.Same(first, vm.Cover);

        _controller.SetStatus(FakePlaybackController.StatusOf(VmFixtures.Library().FindTrack("t4")!, null));
        Assert.NotSame(first, vm.Cover);
    }
}

public sealed class CoverArtViewModelTests
{
    [Fact]
    public async Task Image_is_loaded_lazily_and_only_once()
    {
        var loads = 0;
        var cover = new CoverArtViewModel("#111111", "AB", _ =>
        {
            loads++;
            return Task.FromResult(new CoverArtResult([1, 2, 3], "image/jpeg", "#222222", "AB"));
        });
        Assert.Equal(0, loads);
        Assert.Null(cover.ImageBytes);

        await cover.EnsureLoadedAsync();
        await cover.EnsureLoadedAsync();

        Assert.Equal(1, loads);
        Assert.Equal([1, 2, 3], cover.ImageBytes);
    }

    [Fact]
    public async Task Loader_failure_keeps_the_fallback_colour_and_monogram()
    {
        var cover = new CoverArtViewModel("#111111", "AB", _ => throw new IOException("brak"));

        await cover.EnsureLoadedAsync();

        Assert.Null(cover.ImageBytes);
        Assert.Equal("#111111", cover.ColorHex);
        Assert.Equal("AB", cover.Monogram);
    }
}
