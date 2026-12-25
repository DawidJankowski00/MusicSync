using System.Collections.Concurrent;
using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Tests.Localization;
using MusicSync.AndroidApp.ViewModels;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests;

public sealed class MainViewModelTests : IDisposable
{
    private const string ServerUrl = "http://192.168.1.10:5000";
    private const string ApiKey = "phone-key";
    private const string PlaylistUrl = "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-mainvm-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSettings _settings = new() { Values = new SettingsValues(ServerUrl, ApiKey) };
    private readonly FakeClient _client = new();
    private readonly ShareLinkInbox _inbox = new();
    private readonly FakePlatform _platform = new();
    private readonly SyncOrchestrator _orchestrator;
    private readonly SemaphoreSlim _loopWaiting = new(0);
    private readonly TaskCompletionSource _neverEnding = new();

    public MainViewModelTests()
    {
        _orchestrator = new SyncOrchestrator(
            _client,
            new NullLibrary(),
            new SyncOrchestratorOptions { TempDirectory = _tempDir },
            (_, _) =>
            {
                // Pętla odpytywania z SubmitAsync robi jedno odpytanie i staje tu na zawsze;
                // dalsze odpytania test wywołuje sam przez PollOnceAsync, bez wyścigu z pętlą.
                _loopWaiting.Release();
                return _neverEnding.Task;
            });
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Appearing_configures_the_client_from_settings_and_reads_engine_availability()
    {
        _client.Health = new HealthResponse("1.0.0", SpotDlAvailable: true, SpotifyDirectAvailable: true);
        var vm = CreateViewModel();

        await vm.OnAppearingAsync();

        Assert.Equal((ServerUrl, ApiKey), _client.Configured);
        Assert.True(vm.IsConfigured);
        Assert.True(vm.CanSubmit);
        Assert.True(vm.IsSpotifyDirectAvailable);
        Assert.Equal(string.Empty, vm.StatusMessage);
    }

    [Fact]
    public async Task Spotify_Direct_switch_cannot_be_turned_on_when_the_server_does_not_offer_it()
    {
        _client.Health = new HealthResponse("1.0.0", true, SpotifyDirectAvailable: false);
        var vm = CreateViewModel();
        await vm.OnAppearingAsync();

        vm.UseSpotifyDirect = true;

        Assert.False(vm.IsSpotifyDirectAvailable);
        Assert.False(vm.UseSpotifyDirect);
    }

    [Fact]
    public async Task Spotify_Direct_is_switched_off_when_it_becomes_unavailable()
    {
        _client.Health = new HealthResponse("1.0.0", true, true);
        var vm = CreateViewModel();
        await vm.OnAppearingAsync();
        vm.UseSpotifyDirect = true;
        Assert.True(vm.UseSpotifyDirect);

        _client.Health = new HealthResponse("1.0.0", true, false);
        await vm.OnAppearingAsync();

        Assert.False(vm.UseSpotifyDirect);
    }

    [Fact]
    public async Task Without_settings_submitting_is_blocked_with_a_pointer_to_the_settings_tab()
    {
        _settings.Values = new SettingsValues(string.Empty, string.Empty);
        var vm = CreateViewModel();
        await vm.OnAppearingAsync();
        vm.Url = PlaylistUrl;

        await vm.SubmitAsync();

        Assert.False(vm.IsConfigured);
        Assert.False(vm.CanSubmit);
        Assert.Empty(_client.CreatedJobs);
        Assert.Contains("Settings", vm.StatusMessage, StringComparison.Ordinal);

        using (new UiCultureScope("pl-PL"))
        {
            await vm.SubmitAsync();
            Assert.Contains("Ustawienia", vm.StatusMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Health_failure_still_allows_submitting_with_spotDL()
    {
        _client.HealthError = new SyncApiException(SyncApiErrorKind.NetworkError, "Connection refused");
        var vm = CreateViewModel();
        await vm.OnAppearingAsync();

        Assert.True(vm.CanSubmit);
        Assert.False(vm.IsSpotifyDirectAvailable);
        Assert.Contains("Connection refused", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Submit_starts_a_job_with_the_chosen_engine_and_folder_and_clears_the_link()
    {
        _client.Health = new HealthResponse("1.0.0", true, true);
        var vm = CreateViewModel();
        await vm.OnAppearingAsync();
        vm.Url = $"Posłuchaj: {PlaylistUrl}?si=abc";
        vm.FolderName = "Road Trip";
        vm.UseSpotifyDirect = true;

        await vm.SubmitAsync();

        var request = Assert.Single(_client.CreatedJobs);
        Assert.Equal(DownloadEngine.SpotifyDirect, request.Engine);
        Assert.Equal("Road Trip", request.FolderName);
        Assert.StartsWith(PlaylistUrl, request.Url, StringComparison.Ordinal);
        Assert.Equal(string.Empty, vm.Url);
        var item = Assert.Single(vm.Jobs);
        Assert.Equal("Road Trip", item.Title);
        Assert.StartsWith("Spotify Direct", item.Subtitle, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Submit_defaults_to_spotDL()
    {
        var vm = CreateViewModel();
        await vm.OnAppearingAsync();
        vm.Url = PlaylistUrl;

        await vm.SubmitAsync();

        Assert.Equal(DownloadEngine.SpotDl, Assert.Single(_client.CreatedJobs).Engine);
    }

    [Fact]
    public async Task Submit_rejects_a_link_that_is_not_Spotify()
    {
        var vm = CreateViewModel();
        await vm.OnAppearingAsync();
        vm.Url = "https://www.youtube.com/watch?v=abc";

        await vm.SubmitAsync();

        Assert.Empty(_client.CreatedJobs);
        Assert.Contains("Spotify link", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Server_error_on_submit_is_shown_and_the_link_is_kept()
    {
        _client.CreateError = new SyncApiException(SyncApiErrorKind.Unauthorized, "Zły klucz API.");
        var vm = CreateViewModel();
        await vm.OnAppearingAsync();
        vm.Url = PlaylistUrl;

        await vm.SubmitAsync();

        Assert.Contains("Zły klucz API.", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(PlaylistUrl, vm.Url);
        Assert.Empty(vm.Jobs);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Job_list_shows_progress_and_last_log_line_and_the_screen_stays_on_only_during_work()
    {
        var vm = CreateViewModel();
        await vm.OnAppearingAsync();
        vm.Url = PlaylistUrl;
        await vm.SubmitAsync();
        var jobId = Assert.Single(_client.CreatedJobs).JobId;
        Assert.True(await _loopWaiting.WaitAsync(TimeSpan.FromSeconds(10)), "Pętla odpytywania nie wystartowała.");
        _client.Statuses.Enqueue(new JobStatusResponse(jobId, JobStatus.Running, 4, 2, "Downloaded \"A - 2\"", []));

        await _orchestrator.PollOnceAsync();

        var item = Assert.Single(vm.Jobs);
        Assert.Equal("Downloaded \"A - 2\"", item.LastMessage);
        Assert.Equal(0.25, item.Progress, precision: 6);
        Assert.Contains("PC downloading 2/4", item.Subtitle, StringComparison.Ordinal);
        Assert.Equal([true], _platform.KeepScreenOnCalls);

        _client.Statuses.Enqueue(new JobStatusResponse(jobId, JobStatus.Failed, 4, 0, "spotdl error", []));
        await _orchestrator.PollOnceAsync();

        Assert.Equal("Finished with problems", item.PhaseText);
        using (new UiCultureScope("pl-PL"))
        {
            Assert.Equal("Zakończone z problemami", item.PhaseText);
        }
        Assert.Equal([true, false], _platform.KeepScreenOnCalls);
        Assert.True(_platform.UiCalls > 0);
    }

    [Theory]
    [InlineData("en-US", "Cancelled")]
    [InlineData("pl-PL", "Anulowane")]
    public async Task Cancelling_the_last_job_shows_it_as_cancelled_and_lets_the_screen_turn_off(string culture, string expected)
    {
        using var language = new UiCultureScope(culture);
        var vm = CreateViewModel();
        await vm.OnAppearingAsync();
        vm.Url = "https://open.spotify.com/track/6XrnWzz8pX8GdbAyceGoQC";
        await vm.SubmitAsync();
        var item = Assert.Single(vm.Jobs);
        Assert.True(item.IsActive);
        Assert.True(_platform.KeepScreenOnCalls[^1]);

        await vm.CancelJobAsync(item.JobId);

        Assert.False(item.IsActive);
        Assert.Contains(expected, item.Subtitle, StringComparison.Ordinal);
        Assert.False(_platform.KeepScreenOnCalls[^1]);
    }

    [Fact]
    public async Task Shared_link_fills_the_field_on_appearing_and_while_the_screen_is_open()
    {
        var vm = CreateViewModel();
        _inbox.TryPublishSharedText($"Słuchaj {PlaylistUrl}");

        await vm.OnAppearingAsync();
        Assert.Equal(PlaylistUrl, vm.Url);
        Assert.Null(_inbox.PendingUrl);

        const string album = "https://open.spotify.com/album/1A2GTWGtFfWp7KSQTwWOyo";
        _inbox.TryPublishSharedText(album);

        Assert.Equal(album, vm.Url);
        Assert.Null(_inbox.PendingUrl);
    }

    [Fact]
    public async Task Paste_takes_the_Spotify_link_out_of_the_clipboard_text()
    {
        var vm = CreateViewModel();
        _platform.Clipboard = $"Mój mix: {PlaylistUrl} :)";

        await vm.PasteFromClipboardAsync();
        Assert.Equal(PlaylistUrl, vm.Url);

        _platform.Clipboard = "zwykły tekst";
        await vm.PasteFromClipboardAsync();
        Assert.Equal(PlaylistUrl, vm.Url);
        Assert.Contains("no Spotify link", vm.StatusMessage, StringComparison.Ordinal);
    }

    private MainViewModel CreateViewModel() => new(_settings, _client, _orchestrator, _inbox, _platform);

    private sealed class FakeSettings : ISettingsStore
    {
        public SettingsValues Values { get; set; } = new(string.Empty, string.Empty);

        public Task<SettingsValues> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Values);

        public Task SaveAsync(SettingsValues values, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakePlatform : IMainPlatform
    {
        public string? Clipboard { get; set; }
        public List<bool> KeepScreenOnCalls { get; } = [];
        public int UiCalls;

        public Task<string?> ReadClipboardAsync() => Task.FromResult(Clipboard);

        public void SetKeepScreenOn(bool keepOn) => KeepScreenOnCalls.Add(keepOn);

        public void RunOnUiThread(Action action)
        {
            Interlocked.Increment(ref UiCalls);
            action();
        }
    }

    private sealed class NullLibrary : ITrackLibrary
    {
        public Task<bool> ContainsAsync(string? folderName, string fileName, long sizeBytes, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> SaveAsync(Stream content, string? folderName, string fileName, string mimeType, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class FakeClient : ISyncApiClient
    {
        public (string BaseUrl, string ApiKey)? Configured { get; private set; }
        public HealthResponse Health { get; set; } = new("1.0.0", true, false);
        public Exception? HealthError { get; set; }
        public Exception? CreateError { get; set; }
        public List<(Guid JobId, DownloadEngine Engine, string Url, string? FolderName)> CreatedJobs { get; } = [];
        public ConcurrentQueue<JobStatusResponse> Statuses { get; } = new();

        public void Configure(string baseUrl, string apiKey) => Configured = (baseUrl, apiKey);

        public Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default) =>
            HealthError is null ? Task.FromResult(Health) : Task.FromException<HealthResponse>(HealthError);

        public Task<Guid> CreateJobAsync(CreateJobRequest request, CancellationToken cancellationToken = default)
        {
            if (CreateError is not null)
            {
                return Task.FromException<Guid>(CreateError);
            }

            var id = Guid.NewGuid();
            CreatedJobs.Add((id, request.Engine, request.Url, request.FolderName));
            return Task.FromResult(id);
        }

        public Task<JobStatusResponse> GetJobStatusAsync(Guid jobId, CancellationToken cancellationToken = default) =>
            Statuses.TryDequeue(out var status)
                ? Task.FromResult(status)
                : Task.FromResult(new JobStatusResponse(jobId, JobStatus.Queued, 0, 0, "queued", []));

        public Task DeleteJobAsync(Guid jobId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<string> UpdateToolsAsync(CancellationToken cancellationToken = default) => Task.FromResult("OK");

        public Task<string> DownloadFileAsync(Guid jobId, string fileName, Stream destination, string? expectedSha256 = null,
            IProgress<long>? bytesDownloadedProgress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(expectedSha256 ?? string.Empty);
    }
}
