using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MusicSync.PcServer.Endpoints.Health;
using MusicSync.PcServer.Services;
using MusicSync.PcServer.Tests.Auth;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Discovery;

/// <summary>Wyszukiwanie wpięte w prawdziwy serwer (Program.BuildApp / WebApplicationFactory), losowe porty na localhost.</summary>
public sealed class DiscoveryHostWiringTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "musicsync-discovery-host-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Real_server_answers_with_this_pc_name_its_real_http_port_and_version()
    {
        await using var app = BuildRealServer(new Dictionary<string, string?>
        {
            ["Server:Discovery:Enabled"] = "true",
            ["Server:Discovery:Port"] = "0"
        });
        await app.StartAsync();
        var httpPort = new Uri(app.Urls.Single()).Port;
        var udpPort = await Responder(app.Services).Listening.WaitAsync(Timeout);
        Assert.NotEqual(0, udpPort);

        using var phone = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await phone.SendAsync(DiscoveryProtocol.BuildQuery(), new IPEndPoint(IPAddress.Loopback, udpPort));
        using var cts = new CancellationTokenSource(Timeout);
        var reply = DiscoveryProtocol.TryParseResponse((await phone.ReceiveAsync(cts.Token)).Buffer);

        Assert.Equal(new DiscoveryResponse(Environment.MachineName, httpPort, ServerVersionInfo.Current), reply);
        await app.StopAsync();
    }

    [Fact]
    public async Task Discovery_switched_off_in_settings_opens_no_socket()
    {
        await using var app = BuildRealServer(new Dictionary<string, string?>
        {
            ["Server:Discovery:Enabled"] = "false",
            ["Server:Discovery:Port"] = "0"
        });
        await app.StartAsync();

        Assert.Equal(0, await Responder(app.Services).Listening.WaitAsync(Timeout));
        await app.StopAsync();
    }

    [Fact]
    public async Task Settings_added_by_the_test_host_are_used_not_read_too_early()
    {
        // WebApplicationFactory dokłada ustawienia dopiero przy budowaniu hosta. Gdyby opcje były czytane
        // z builder.Configuration przy rejestracji, wygrałoby wyłączenie ze zmiennej środowiskowej testów.
        await using var factory = new MusicSyncServerFactory(extraSettings: new Dictionary<string, string?>
        {
            ["Server:Discovery:Enabled"] = "true",
            ["Server:Discovery:Port"] = "0"
        });
        _ = factory.CreateClient();

        Assert.NotEqual(0, await Responder(factory.Services).Listening.WaitAsync(Timeout));
    }

    [Fact]
    public async Task Test_hosts_do_not_listen_on_udp_unless_a_test_asks()
    {
        Assert.Equal("false", Environment.GetEnvironmentVariable(DiscoveryTestHostIsolation.EnabledVariable));
        await using var factory = new MusicSyncServerFactory();
        _ = factory.CreateClient();

        Assert.Equal(0, await Responder(factory.Services).Listening.WaitAsync(Timeout));
    }

    private static DiscoveryResponder Responder(IServiceProvider services) =>
        services.GetServices<IHostedService>().OfType<DiscoveryResponder>().Single();

    private WebApplication BuildRealServer(Dictionary<string, string?> discovery)
    {
        Directory.CreateDirectory(_tempRoot);
        return Program.BuildApp(
            [],
            new WebApplicationOptions { ContentRootPath = _tempRoot },
            builder =>
            {
                builder.WebHost.UseUrls("http://127.0.0.1:0");
                var settings = new Dictionary<string, string?>
                {
                    ["Server:ApiKey"] = "discovery-test-key-1234",
                    ["Server:WorkDirectory"] = Path.Combine(_tempRoot, "work"),
                    ["Tools:SearchPath"] = "false",
                    ["Tools:DownloadMissingOnStartup"] = "false",
                    ["Tools:SpotDlStandaloneDownload"] = "false",
                    ["Tools:AutoUpdate:Enabled"] = "false",
                    ["Tools:ToolsDirectory"] = Path.Combine(_tempRoot, "tools")
                };
                foreach (var (key, value) in discovery)
                {
                    settings[key] = value;
                }

                builder.Configuration.AddInMemoryCollection(settings);
            },
            userConfigDirectory: Path.Combine(_tempRoot, "appdata"));
    }
}
