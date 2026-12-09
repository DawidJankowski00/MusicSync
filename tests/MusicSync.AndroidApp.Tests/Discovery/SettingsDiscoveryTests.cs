using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.ViewModels;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests.Discovery;

public sealed class SettingsDiscoveryTests
{
    private static readonly DiscoveredServer Desktop = new("DESKTOP-ABC", "http://192.168.1.10:5222", "1.4.0");
    private static readonly DiscoveredServer Laptop = new("LAPTOP", "http://192.168.1.20:5222", "1.4.0");

    [Fact]
    public async Task Found_servers_are_listed_with_a_hint_to_tap_one()
    {
        var viewModel = Create(new StubDiscovery(Desktop, Laptop));

        await viewModel.FindServersAsync();

        Assert.Equal(new[] { Desktop, Laptop }, viewModel.DiscoveredServers);
        Assert.Contains("2", viewModel.DiscoveryMessage, StringComparison.Ordinal);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Nothing_found_explains_wifi_pc_and_firewall()
    {
        var viewModel = Create(new StubDiscovery());

        await viewModel.FindServersAsync();

        Assert.Empty(viewModel.DiscoveredServers);
        Assert.Equal(SettingsViewModel.NothingFoundMessage, viewModel.DiscoveryMessage);
        Assert.Contains("Wi-Fi", viewModel.DiscoveryMessage, StringComparison.Ordinal);
        Assert.Contains("Firewall", viewModel.DiscoveryMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_search_replaces_the_previous_results()
    {
        var discovery = new StubDiscovery(Desktop, Laptop);
        var viewModel = Create(discovery);
        await viewModel.FindServersAsync();

        discovery.Result = new[] { Laptop };
        await viewModel.FindServersAsync();

        Assert.Equal(new[] { Laptop }, viewModel.DiscoveredServers);
    }

    [Fact]
    public async Task Network_error_is_shown_and_the_screen_is_usable_again()
    {
        var viewModel = Create(new StubDiscovery { Error = new System.Net.Sockets.SocketException(10051) });

        await viewModel.FindServersAsync();

        Assert.StartsWith("Could not search for the computer", viewModel.DiscoveryMessage, StringComparison.Ordinal);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Tapping_a_server_fills_the_address_and_moves_focus_to_the_key_without_saving()
    {
        var store = new RecordingStore();
        var viewModel = new SettingsViewModel(store, new UnusedClient(), discovery: new StubDiscovery(Desktop));
        await viewModel.LoadAsync();
        viewModel.ServerUrl = "http://old:1";
        var focusRequests = 0;
        viewModel.ApiKeyFocusRequested += (_, _) => focusRequests++;

        viewModel.SelectDiscoveredServer(Desktop);

        Assert.Equal("http://192.168.1.10:5222", viewModel.ServerUrl);
        Assert.Equal(1, focusRequests);
        Assert.Contains("Key from the MusicSync window on the computer".ToLowerInvariant(), viewModel.StatusMessage.ToLowerInvariant(), StringComparison.Ordinal);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task Search_does_nothing_without_a_discovery_service()
    {
        var viewModel = new SettingsViewModel(new RecordingStore(), new UnusedClient());

        await viewModel.FindServersAsync();

        Assert.Empty(viewModel.DiscoveredServers);
        Assert.Equal(string.Empty, viewModel.DiscoveryMessage);
    }

    private static SettingsViewModel Create(IServerDiscovery discovery) =>
        new(new RecordingStore(), new UnusedClient(), discovery: discovery);

    private sealed class StubDiscovery : IServerDiscovery
    {
        public StubDiscovery(params DiscoveredServer[] result) => Result = result;

        public IReadOnlyList<DiscoveredServer> Result { get; set; }

        public Exception? Error { get; init; }

        public Task<IReadOnlyList<DiscoveredServer>> FindAsync(CancellationToken cancellationToken = default) =>
            Error is null ? Task.FromResult(Result) : Task.FromException<IReadOnlyList<DiscoveredServer>>(Error);
    }

    private sealed class RecordingStore : ISettingsStore
    {
        public int Saves { get; private set; }

        public Task<SettingsValues> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SettingsValues(string.Empty, string.Empty));

        public Task SaveAsync(SettingsValues values, CancellationToken cancellationToken = default)
        {
            Saves++;
            return Task.CompletedTask;
        }
    }

    private sealed class UnusedClient : ISyncApiClient
    {
        public void Configure(string baseUrl, string apiKey)
        {
        }

        public Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Guid> CreateJobAsync(CreateJobRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<JobStatusResponse> GetJobStatusAsync(Guid jobId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteJobAsync(Guid jobId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string> UpdateToolsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string> DownloadFileAsync(
            Guid jobId,
            string fileName,
            Stream destination,
            string? expectedSha256 = null,
            IProgress<long>? bytesDownloadedProgress = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
