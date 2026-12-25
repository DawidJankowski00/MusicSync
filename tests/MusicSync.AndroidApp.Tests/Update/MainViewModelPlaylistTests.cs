using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Tests.Localization;
using MusicSync.AndroidApp.ViewModels;
using MusicSync.Shared;
using static MusicSync.AndroidApp.Tests.Update.FakePlaylistServer;

namespace MusicSync.AndroidApp.Tests.Update;

/// <summary>Ekran główny: lista playlist, przycisk „Aktualizuj playlisty” i udostępnienie playlisty.</summary>
public sealed class MainViewModelPlaylistTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-update-vm-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakePlaylistServer _server = new();
    private readonly RecordingPlaylistFiles _playlistFiles = new();
    private readonly FakePlatform _platform = new();
    private readonly ShareLinkInbox _inbox = new();
    private readonly JsonLibraryIndexStore _store;
    private readonly PlaylistUpdateService _updates;
    private readonly SyncOrchestrator _orchestrator;

    public MainViewModelPlaylistTests()
    {
        _store = new JsonLibraryIndexStore(Path.Combine(_tempDir, "library-index.json"));
        _updates = new PlaylistUpdateService(
            _server,
            _store,
            new RecordingTrackLibrary(),
            _playlistFiles,
            new PlaylistUpdateOptions { TempDirectory = _tempDir },
            (_, _) => Task.CompletedTask);
        _orchestrator = new SyncOrchestrator(
            _server,
            new NullTrackLibrary(),
            new SyncOrchestratorOptions { TempDirectory = _tempDir },
            (_, _) => new TaskCompletionSource().Task);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Shared_playlist_becomes_a_live_playlist_instead_of_a_folder_job()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a2"));
        var vm = await CreateConfiguredViewModelAsync();
        vm.Url = url;

        await vm.SubmitAsync();
        await vm.PlaylistWork;

        Assert.Empty(_orchestrator.Jobs);
        Assert.Equal(string.Empty, vm.Url);
        var item = Assert.Single(vm.Playlists);
        Assert.Equal("Road Trip", item.Name);
        Assert.Contains("+2", item.Details, StringComparison.Ordinal);
        Assert.Contains("tracks 2", item.Details, StringComparison.Ordinal);
        Assert.DoesNotContain("not yet", item.Details, StringComparison.Ordinal);
        using (new UiCultureScope("pl-PL"))
        {
            Assert.Contains("utworów 2", item.Details, StringComparison.Ordinal);
        }
        Assert.False(item.HasProblem);
        Assert.True(_playlistFiles.Files.ContainsKey("Road Trip.m3u8"));
        Assert.False(vm.IsUpdatingPlaylists);
        Assert.True(vm.CanUpdatePlaylists);
    }

    [Fact]
    public async Task First_appearance_moves_old_folders_once_even_without_PC_settings()
    {
        var mediaStore = new FakeMigrationMediaStore(_playlistFiles);
        mediaStore.AddLegacyFile("Road Trip", "Artist a1 - Song a1.mp3");
        var updates = new PlaylistUpdateService(
            _server,
            _store,
            new RecordingTrackLibrary(),
            _playlistFiles,
            new PlaylistUpdateOptions { TempDirectory = _tempDir },
            (_, _) => Task.CompletedTask,
            legacyMigration: mediaStore);
        var vm = new MainViewModel(
            new FakeSettings(new SettingsValues(string.Empty, string.Empty)),
            _server,
            _orchestrator,
            _inbox,
            _platform,
            updates);

        await vm.OnAppearingAsync();
        await vm.PlaylistWork;
        await vm.OnAppearingAsync();
        await vm.PlaylistWork;

        Assert.Equal(1, mediaStore.QueryCount);
        Assert.Equal("Road Trip", Assert.Single(vm.Playlists).Name);
        Assert.Contains("Moved from old folders", vm.PlaylistStatus, StringComparison.Ordinal);
        Assert.False(vm.IsUpdatingPlaylists);
    }

    [Fact]
    public async Task Album_link_still_goes_to_a_normal_folder_job()
    {
        var vm = await CreateConfiguredViewModelAsync();
        vm.Url = "https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy";

        await vm.SubmitAsync();

        Assert.Equal("https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy", Assert.Single(_server.CreatedJobs).Url);
        Assert.Null(_server.CreatedJobs[0].TrackIds);
        Assert.Empty(vm.Playlists);
    }

    [Theory]
    [InlineData("en-US", true, "Spotify Direct applies only to albums and tracks.")]
    [InlineData("pl-PL", true, "Spotify Direct działa tylko dla albumów i utworów.")]
    [InlineData("en-US", false, null)]
    public async Task A_playlist_says_that_it_uses_spotDL_when_Spotify_Direct_is_on(string culture, bool direct, string? expected)
    {
        using var language = new UiCultureScope(culture);
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"));
        _server.SpotifyDirectAvailable = true;
        var vm = await CreateConfiguredViewModelAsync();
        vm.UseSpotifyDirect = direct;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.Url = $"Listen: {url}?si=abc";
        Assert.True(vm.IsPlaylistLink);
        Assert.Contains(nameof(vm.IsPlaylistLink), changed);

        await vm.SubmitAsync();
        await vm.PlaylistWork;

        Assert.False(vm.IsPlaylistLink);
        if (expected is null)
        {
            Assert.DoesNotContain("Spotify Direct", vm.StatusMessage, StringComparison.Ordinal);
        }
        else
        {
            Assert.EndsWith(expected, vm.StatusMessage, StringComparison.Ordinal);
        }

        Assert.Equal(DownloadEngine.SpotDl, Assert.Single(_server.CreatedJobs).Engine);
    }

    [Theory]
    [InlineData("album", true, DownloadEngine.SpotifyDirect)]
    [InlineData("album", false, DownloadEngine.SpotDl)]
    [InlineData("track", true, DownloadEngine.SpotifyDirect)]
    [InlineData("track", false, DownloadEngine.SpotDl)]
    public async Task Albums_and_tracks_use_the_chosen_engine_and_show_no_note(string kind, bool direct, DownloadEngine expected)
    {
        _server.SpotifyDirectAvailable = true;
        var vm = await CreateConfiguredViewModelAsync();
        vm.UseSpotifyDirect = direct;
        vm.Url = $"https://open.spotify.com/{kind}/4aawyAB9vmqN3uQ7FjRGTy";
        Assert.False(vm.IsPlaylistLink);

        await vm.SubmitAsync();

        Assert.Equal(expected, Assert.Single(_server.CreatedJobs).Engine);
        Assert.DoesNotContain("Spotify Direct", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_button_refreshes_counts_and_shows_a_failed_playlist()
    {
        var a = Url('A');
        var b = Url('B');
        _server.SetPlaylist(a, "Alpha", Track("a1"), Track("a2"));
        _server.SetPlaylist(b, "Beta", Track("b1"));
        await _updates.AddPlaylistAsync(a);
        await _updates.AddPlaylistAsync(b);
        var vm = await CreateConfiguredViewModelAsync();
        Assert.Equal(["Alpha", "Beta"], vm.Playlists.Select(p => p.Name));

        _server.SetPlaylist(a, "Alpha", Track("a2"), Track("a3"));
        _server.FailSnapshot(b, "Playlista jest prywatna.");
        await vm.UpdatePlaylistsAsync();

        Assert.Contains("added +1 / removed −1", vm.Playlists[0].Details, StringComparison.Ordinal);
        Assert.False(vm.Playlists[0].HasProblem);
        Assert.True(vm.Playlists[1].HasProblem);
        Assert.Equal("Playlista jest prywatna.", vm.Playlists[1].Problem);
        Assert.Contains("1/2", vm.PlaylistStatus, StringComparison.Ordinal);
        Assert.Contains("Tracks outside playlists: 1", vm.UnassignedTracksText, StringComparison.Ordinal);

        using (new UiCultureScope("pl-PL"))
        {
            Assert.Contains("+1 / usunięte −1", vm.Playlists[0].Details, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Button_is_disabled_while_the_update_runs_and_the_screen_stays_on()
    {
        var url = Url('A');
        _server.SetPlaylist(url, "Road Trip", Track("a1"));
        await _updates.AddPlaylistAsync(url);
        _server.SetPlaylist(url, "Road Trip", Track("a1"), Track("a2"));
        var vm = await CreateConfiguredViewModelAsync();
        _server.HoldJobs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var work = vm.UpdatePlaylistsAsync();

        Assert.True(vm.IsUpdatingPlaylists);
        Assert.False(vm.CanUpdatePlaylists);
        Assert.True(_platform.KeepScreenOnCalls.LastOrDefault());
        Assert.Same(work, vm.UpdatePlaylistsAsync());

        _server.HoldJobs.SetResult();
        await work;

        Assert.False(vm.IsUpdatingPlaylists);
        Assert.True(vm.CanUpdatePlaylists);
        Assert.False(_platform.KeepScreenOnCalls.LastOrDefault());
    }

    [Fact]
    public async Task Without_settings_the_update_asks_for_configuration()
    {
        var vm = new MainViewModel(new FakeSettings(new SettingsValues(string.Empty, string.Empty)), _server, _orchestrator, _inbox, _platform, _updates);
        await vm.OnAppearingAsync();

        await vm.UpdatePlaylistsAsync();

        Assert.False(vm.CanUpdatePlaylists);
        Assert.Contains("Settings", vm.PlaylistStatus, StringComparison.Ordinal);
        Assert.Empty(_server.SnapshotRequests);
    }

    private async Task<MainViewModel> CreateConfiguredViewModelAsync()
    {
        var vm = new MainViewModel(
            new FakeSettings(new SettingsValues("http://192.168.1.10:5000", "phone-key")),
            _server,
            _orchestrator,
            _inbox,
            _platform,
            _updates);
        await vm.OnAppearingAsync();
        return vm;
    }

    private sealed class FakeSettings(SettingsValues values) : ISettingsStore
    {
        public Task<SettingsValues> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(values);

        public Task SaveAsync(SettingsValues values, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakePlatform : IMainPlatform
    {
        public List<bool> KeepScreenOnCalls { get; } = [];

        public Task<string?> ReadClipboardAsync() => Task.FromResult<string?>(null);

        public void SetKeepScreenOn(bool keepOn)
        {
            lock (KeepScreenOnCalls)
            {
                KeepScreenOnCalls.Add(keepOn);
            }
        }

        public void RunOnUiThread(Action action)
        {
            lock (this)
            {
                action();
            }
        }
    }

    private sealed class NullTrackLibrary : ITrackLibrary
    {
        public Task<bool> ContainsAsync(string? folderName, string fileName, long sizeBytes, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> SaveAsync(Stream content, string? folderName, string fileName, string mimeType, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }
}
