using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using MusicSync.PcServer.Configuration;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.ViewModels;

namespace MusicSync.PcTray.Tests.Config;

/// <summary>
/// Pełny obieg konfiguracji na prawdziwym serwerze Kestrel w folderach tymczasowych:
/// zmiana klucza w modelu widoku → Zapisz → restart hosta → stary klucz dostaje 401, nowy przechodzi.
/// </summary>
public sealed class ConfigurationFlowIntegrationTests : IDisposable
{
    private readonly TempDirectory _root = new("musicsync-tray-config-e2e-");

    private string ContentRoot => _root.Combine("app");
    private string UserConfig => _root.Combine("appdata");
    private string LogsDir => _root.Combine("logs");

    public ConfigurationFlowIntegrationTests()
    {
        Directory.CreateDirectory(ContentRoot);
        Directory.CreateDirectory(UserConfig);
    }

    public void Dispose() => _root.Dispose();

    [Fact]
    public async Task Changing_key_and_saving_restarts_server_so_old_key_gets_401_and_new_key_works()
    {
        var port = FreePort();
        var store = ServerSettingsStore.CreateDefault(UserConfig);
        const string initialKey = "OLDK-EYAA-AAAA-AAAA-AAAA-AAAA";
        store.Save(new ServerSettings(initialKey, port));

        using var log = new FileLoggerProvider(LogsDir);
        var factory = new WebServerInstanceFactory(
            log,
            contentRoot: ContentRoot,
            userConfigDirectory: UserConfig,
            configure: builder =>
            {
                builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Server:WorkDirectory"] = _root.Combine("work"),
                    ["Server:Discovery:Enabled"] = "false",
                    ["Tools:SearchPath"] = "false",
                    ["Tools:ToolsDirectory"] = _root.Combine("tools"),
                    ["Tools:DownloadMissingOnStartup"] = "false",
                    ["Tools:SpotDlStandaloneDownload"] = "false",
                    ["Tools:AutoUpdate:Enabled"] = "false"
                });
            });

        await using var controller = new ServerHostController(factory);
        await controller.StartAsync();
        Assert.Equal(ServerHostState.Running, controller.Status.State);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, await GetJobsStatusAsync(port, initialKey));

        using var diagnostics = new LocalServerDiagnosticsClient();
        var health = await diagnostics.GetHealthAsync(new Uri($"http://127.0.0.1:{port}/"));
        Assert.False(string.IsNullOrWhiteSpace(health.ServerVersion));

        var autostart = new AutostartManager(new InMemoryRunKeyStore(), @"C:\Program Files\MusicSync\MusicSyncServer.exe");
        using var viewModel = new ConfigurationViewModel(
            store,
            autostart,
            new ServerHostControllerStatusSource(controller),
            new StubNetworkProvider(),
            diagnostics);

        viewModel.Load();
        viewModel.GenerateNewKey();
        var newKey = viewModel.ApiKey;
        Assert.NotEqual(initialKey, newKey);

        var save = viewModel.Save();
        Assert.True(save.Saved);
        Assert.True(save.NeedsServerRestart);

        await controller.RestartAsync();
        Assert.Equal(ServerHostState.Running, controller.Status.State);
        Assert.Equal(HttpStatusCode.Unauthorized, await GetJobsStatusAsync(port, initialKey));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, await GetJobsStatusAsync(port, newKey));
    }

    private static async Task<HttpStatusCode> GetJobsStatusAsync(int port, string key)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/api/jobs");
        request.Headers.Add("X-Api-Key", key);
        using var response = await http.SendAsync(request);
        return response.StatusCode;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class InMemoryRunKeyStore : IRunKeyStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

        public string? GetValue(string name) => _values.GetValueOrDefault(name);

        public void SetValue(string name, string value) => _values[name] = value;

        public void DeleteValue(string name) => _values.Remove(name);
    }

    private sealed class StubNetworkProvider : INetworkInterfaceProvider
    {
        public IReadOnlyList<NetworkInterfaceSnapshot> GetInterfaces() =>
        [
            new NetworkInterfaceSnapshot(
                "Wi-Fi",
                "Test Wi-Fi",
                NetworkInterfaceType.Wireless80211,
                OperationalStatus.Up,
                [IPAddress.Parse("192.168.1.99")])
        ];
    }
}
