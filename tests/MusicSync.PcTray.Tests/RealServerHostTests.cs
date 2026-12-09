using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MusicSync.PcServer.Services;
using MusicSync.PcTray.Hosting;

namespace MusicSync.PcTray.Tests;

/// <summary>
/// Prawdziwy serwer PC uruchomiony w procesie testów tak jak w programie w zasobniku (Kestrel na 127.0.0.1),
/// z konfiguracją w folderze tymczasowym i wyłączonym pobieraniem narzędzi z GitHuba.
/// </summary>
public sealed class RealServerHostTests : IDisposable
{
    private readonly UiCultureScope _culture = new("pl-PL");
    private readonly TempDirectory _root = new("musicsync-tray-host-");

    private string ContentRoot => _root.Combine("app");
    private string UserConfig => _root.Combine("appdata");
    private string LogsDir => _root.Combine("logs");

    public RealServerHostTests()
    {
        Directory.CreateDirectory(ContentRoot);
        Directory.CreateDirectory(UserConfig);
    }

    public void Dispose()
    {
        _root.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task Started_server_answers_health_and_logs_to_file_instead_of_console()
    {
        WriteUserKey("TRAYTESTKEY2345678ABCDEF");
        using var log = new FileLoggerProvider(LogsDir);
        var port = FreePort();
        await using var controller = new ServerHostController(CreateFactory(log, port));

        await controller.StartAsync();

        Assert.Equal(ServerHostState.Running, controller.Status.State);
        using var http = new HttpClient();
        var health = await http.GetAsync($"http://127.0.0.1:{port}/api/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        await controller.StopAsync();
        // Plik logu jest otwarty przez działający program; czytamy go tak jak Notatnik (z udostępnianiem zapisu).
        var logPath = Assert.Single(Directory.GetFiles(LogsDir, "server-*.log"));
        await using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var logText = await new StreamReader(stream).ReadToEndAsync();
        Assert.Contains("Now listening on", logText);
    }

    [Fact]
    public async Task Restart_reads_the_new_key_from_the_user_config_file()
    {
        WriteUserKey("OLDKEYAAAAAAAAAAAAAAAAAA");
        using var log = new FileLoggerProvider(LogsDir);
        var port = FreePort();
        await using var controller = new ServerHostController(CreateFactory(log, port));
        await controller.StartAsync();
        Assert.Equal(HttpStatusCode.MethodNotAllowed, await GetJobsStatusAsync(port, "OLDKEYAAAAAAAAAAAAAAAAAA"));

        // Okno konfiguracji zapisuje nowy klucz i prosi o ponowny start.
        WriteUserKey("NEWKEYBBBBBBBBBBBBBBBBBB");
        await controller.RestartAsync();

        Assert.Equal(ServerHostState.Running, controller.Status.State);
        Assert.Equal(HttpStatusCode.Unauthorized, await GetJobsStatusAsync(port, "OLDKEYAAAAAAAAAAAAAAAAAA"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, await GetJobsStatusAsync(port, "NEWKEYBBBBBBBBBBBBBBBBBB"));
    }

    [Fact]
    public async Task Missing_key_in_real_config_gives_missing_key_state_and_frees_the_port()
    {
        using var log = new FileLoggerProvider(LogsDir);
        var port = FreePort();
        await using var controller = new ServerHostController(CreateFactory(log, port));

        await controller.StartAsync();

        Assert.Equal(ServerHostState.MissingApiKey, controller.Status.State);
        using var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        listener.Stop();
    }

    [Fact]
    public async Task Port_taken_by_another_program_gives_failed_state_with_plain_message()
    {
        WriteUserKey("TRAYTESTKEY2345678ABCDEF");
        using var log = new FileLoggerProvider(LogsDir);
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var port = ((IPEndPoint)other.LocalEndpoint).Port;
        await using var controller = new ServerHostController(CreateFactory(log, port));

        await controller.StartAsync();

        Assert.Equal(ServerHostState.Failed, controller.Status.State);
        Assert.Contains("Port serwera jest zajęty", controller.Status.Message);
    }

    [Fact]
    public async Task Real_server_in_tray_tests_does_not_open_udp_discovery_socket_unless_asked()
    {
        Assert.Equal("false", Environment.GetEnvironmentVariable(TestIsolation.DiscoveryEnabledEnvVar));
        WriteUserKey("TRAYTESTKEY2345678ABCDEF");
        using var log = new FileLoggerProvider(LogsDir);
        var port = FreePort();
        DiscoveryResponder? responder = null;
        await using var controller = new ServerHostController(CreateFactory(
            log,
            port,
            builder =>
            {
                // Port=0 bez nadpisywania Enabled: gdyby izolacja nie działała, serwer otworzyłby losowy port (> 0).
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Server:Discovery:Port"] = "0"
                });
                builder.Services.AddHostedService(sp =>
                    new CaptureResponderService(sp, found => responder = found));
            }));

        await controller.StartAsync();

        Assert.Equal(ServerHostState.Running, controller.Status.State);
        Assert.NotNull(responder);
        Assert.Equal(0, await responder.Listening.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private WebServerInstanceFactory CreateFactory(
        FileLoggerProvider log,
        int port,
        Action<WebApplicationBuilder>? extraConfigure = null) => new(
        log,
        contentRoot: ContentRoot,
        userConfigDirectory: UserConfig,
        configure: builder =>
        {
            builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Server:WorkDirectory"] = _root.Combine("work"),
                ["Tools:SearchPath"] = "false",
                ["Tools:ToolsDirectory"] = _root.Combine("tools"),
                ["Tools:DownloadMissingOnStartup"] = "false",
                ["Tools:SpotDlStandaloneDownload"] = "false",
                ["Tools:AutoUpdate:Enabled"] = "false"
            });
            extraConfigure?.Invoke(builder);
        });

    private void WriteUserKey(string key) => File.WriteAllText(
        Path.Combine(UserConfig, "appsettings.Local.json"),
        $$"""{ "Server": { "ApiKey": "{{key}}" } }""");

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

    private sealed class CaptureResponderService(
        IServiceProvider services,
        Action<DiscoveryResponder> onStart) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            onStart(services.GetServices<IHostedService>().OfType<DiscoveryResponder>().Single());
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
