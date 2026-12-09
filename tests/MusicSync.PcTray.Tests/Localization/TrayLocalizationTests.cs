using System.Net;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Services;
using MusicSync.PcTray.Forms;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.Resources;
using MusicSync.PcTray.ViewModels;
using MusicSync.Shared;

namespace MusicSync.PcTray.Tests.Localization;

public sealed partial class TrayLocalizationTests : IDisposable
{
    private readonly TempDirectory _dir = new("musicsync-tray-i18n-");

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void TrayStrings_pl_resx_contains_every_key_and_matching_format_placeholders()
    {
        var repoRoot = FindRepositoryRoot();
        var resourcesDir = Path.Combine(repoRoot, "src", "MusicSync.PcTray", "Resources");
        var enPath = Path.Combine(resourcesDir, "TrayStrings.resx");
        var plPath = Path.Combine(resourcesDir, "TrayStrings.pl.resx");

        Assert.True(File.Exists(enPath), $"Missing {enPath}");
        Assert.True(File.Exists(plPath), $"Missing {plPath}");

        var enEntries = LoadResxEntries(enPath);
        var plEntries = LoadResxEntries(plPath);

        Assert.NotEmpty(enEntries);

        var missingInPolish = enEntries.Keys.Except(plEntries.Keys, StringComparer.Ordinal).OrderBy(k => k).ToArray();
        Assert.True(missingInPolish.Length == 0, $"Missing Polish keys in TrayStrings.pl.resx: {string.Join(", ", missingInPolish)}");

        var extraInPolish = plEntries.Keys.Except(enEntries.Keys, StringComparer.Ordinal).OrderBy(k => k).ToArray();
        Assert.True(extraInPolish.Length == 0, $"Extra orphan keys in TrayStrings.pl.resx: {string.Join(", ", extraInPolish)}");

        foreach (var (key, enValue) in enEntries)
        {
            Assert.False(string.IsNullOrWhiteSpace(enValue), $"English resource key '{key}' is empty.");
            var plValue = plEntries[key];
            Assert.False(string.IsNullOrWhiteSpace(plValue), $"Polish resource key '{key}' is empty.");

            var enPlaceholders = ExtractPlaceholders(enValue);
            var plPlaceholders = ExtractPlaceholders(plValue);
            Assert.True(
                enPlaceholders.SetEquals(plPlaceholders),
                $"Mismatched placeholders for '{key}': en=[{string.Join(", ", enPlaceholders)}] pl=[{string.Join(", ", plPlaceholders)}]");

            using (new UiCultureScope("en-US"))
            {
                Assert.False(string.IsNullOrWhiteSpace(TrayStrings.Get(key)));
            }

            using (new UiCultureScope("pl-PL"))
            {
                Assert.False(string.IsNullOrWhiteSpace(TrayStrings.Get(key)));
            }
        }
    }

    [Theory]
    [InlineData("en-US", "MusicSync Server — running (port 5222)", "MusicSync Server failed to start", "MusicSync Server: missing key")]
    [InlineData("de-DE", "MusicSync Server — running (port 5222)", "MusicSync Server failed to start", "MusicSync Server: missing key")]
    [InlineData("pl-PL", "MusicSync Server — działa (port 5222)", "MusicSync Server nie działa", "MusicSync Server: brak klucza")]
    public void TrayStatusPresenter_uses_expected_language_with_english_default_fallback(
        string culture,
        string expectedRunningTooltip,
        string expectedFailedBalloonTitle,
        string expectedMissingKeyTitle)
    {
        using var _ = new UiCultureScope(culture);

        var running = TrayStatusPresenter.Present(new ServerHostStatus(ServerHostState.Running, "ok", ["http://0.0.0.0:5222"]));
        var failed = TrayStatusPresenter.Present(new ServerHostStatus(ServerHostState.Failed, "boom"));
        var missingKey = TrayStatusPresenter.Present(new ServerHostStatus(ServerHostState.MissingApiKey, "missing"));

        Assert.Equal(expectedRunningTooltip, running.Tooltip);
        Assert.Equal(expectedFailedBalloonTitle, failed.BalloonTitle);
        Assert.Equal(expectedMissingKeyTitle, missingKey.BalloonTitle);
    }

    [Fact]
    public void Host_discovery_and_validation_render_english_under_en_us_and_polish_under_pl_pl()
    {
        using (new UiCultureScope("en-US"))
        {
            var portInUse = ServerHostController.DescribeStartFailure(new AddressInUseException("busy"));
            var missingKey = ServerHostController.DescribeStartFailure(
                new OptionsValidationException("ServerOptions", typeof(ServerOptions), [ServerOptions.MissingApiKeyMessage]));

            Assert.Contains("Server port is already in use", portInUse.Message, StringComparison.Ordinal);
            Assert.Contains("Missing access key", missingKey.Message, StringComparison.Ordinal);

            Assert.Contains("Access key cannot be empty", GroupedApiKey.Validate(string.Empty), StringComparison.Ordinal);
            Assert.False(PairingUriBuilder.TryBuild("http://8.8.8.8:5222", "KEY-1234", out _, out var pairingError));
            Assert.Contains("private LAN or Tailscale", pairingError, StringComparison.Ordinal);

            var options = NetworkAddressDiscovery.Discover(new StubNetworkProvider(), 5222);
            Assert.Equal("Wi-Fi", options[0].Label);
            Assert.Equal("Wired (Ethernet)", options[1].Label);
            Assert.Equal("Tailscale (remote access)", options[2].Label);

            Assert.Contains("already running", TrayStrings.Get("AlreadyRunningMessage"), StringComparison.Ordinal);
            Assert.Equal("Configuration…", TrayStrings.Get("TrayMenu_Configuration"));
            Assert.Equal("Exit", TrayStrings.Get("TrayMenu_Exit"));
        }

        using (new UiCultureScope("pl-PL"))
        {
            var portInUse = ServerHostController.DescribeStartFailure(new AddressInUseException("busy"));
            var missingKey = ServerHostController.DescribeStartFailure(
                new OptionsValidationException("ServerOptions", typeof(ServerOptions), [ServerOptions.MissingApiKeyMessage]));

            Assert.Contains("Port serwera jest zajęty", portInUse.Message, StringComparison.Ordinal);
            Assert.Contains("Brak klucza dostępu", missingKey.Message, StringComparison.Ordinal);

            Assert.Contains("Klucz dostępu nie może być pusty", GroupedApiKey.Validate(string.Empty), StringComparison.Ordinal);
            Assert.False(PairingUriBuilder.TryBuild("http://8.8.8.8:5222", "KEY-1234", out _, out var pairingError));
            Assert.Contains("prywatny adres sieci LAN lub adres Tailscale", pairingError, StringComparison.Ordinal);

            var options = NetworkAddressDiscovery.Discover(new StubNetworkProvider(), 5222);
            Assert.Equal("Wi-Fi", options[0].Label);
            Assert.Equal("Kabel sieciowy (Ethernet)", options[1].Label);
            Assert.Equal("Tailscale (dostęp spoza domu)", options[2].Label);

            Assert.Contains("już działa", TrayStrings.Get("AlreadyRunningMessage"), StringComparison.Ordinal);
            Assert.Equal("Konfiguracja…", TrayStrings.Get("TrayMenu_Configuration"));
            Assert.Equal("Zakończ", TrayStrings.Get("TrayMenu_Exit"));
        }
    }

    [Theory]
    [InlineData("en-US", "MusicSync — Configuration", "Connection", "Save", "Cancel", "Scan on your phone")]
    [InlineData("pl-PL", "MusicSync — konfiguracja", "Połączenie", "Zapisz", "Anuluj", "Zeskanuj w telefonie")]
    public void ConfigurationForm_renders_controls_and_qr_caption_in_selected_culture(
        string culture,
        string expectedTitle,
        string expectedConnectionColumn,
        string expectedSaveText,
        string expectedCancelText,
        string expectedQrCaptionPrefix)
    {
        RunOnSta(culture, () =>
        {
            var store = ServerSettingsStore.CreateDefault(_dir.Combine(culture));
            store.Save(new ServerSettings("ABCD-1234-EFGH-5678", 5222));
            var autostart = new AutostartManager(new InMemoryRunKeyStore(), @"C:\Program Files\MusicSync\MusicSyncServer.exe");
            using var vm = new ConfigurationViewModel(
                store,
                autostart,
                new StubHostStatusSource(),
                new StubNetworkProvider(),
                new StubDiagnosticsClient());

            using var form = new ConfigurationForm(vm);

            Assert.Equal(expectedTitle, form.Text);
            var buttons = CollectControls<Button>(form).Select(b => b.Text).ToList();
            Assert.Contains(expectedSaveText, buttons);
            Assert.Contains(expectedCancelText, buttons);

            var listView = CollectControls<ListView>(form).Single();
            Assert.Equal(expectedConnectionColumn, listView.Columns[0].Text);

            var labels = CollectControls<Label>(form).Select(l => l.Text).ToList();
            Assert.Contains(labels, l => l.StartsWith(expectedQrCaptionPrefix, StringComparison.Ordinal));
        });
    }

    private static Dictionary<string, string> LoadResxEntries(string path)
    {
        var doc = XDocument.Load(path);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var data in doc.Root!.Elements("data"))
        {
            var name = data.Attribute("name")?.Value;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            entries[name] = data.Element("value")?.Value ?? string.Empty;
        }

        return entries;
    }

    private static HashSet<string> ExtractPlaceholders(string value) =>
        PlaceholderRegex().Matches(value).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<T> CollectControls<T>(Control root) where T : Control
    {
        foreach (Control child in root.Controls)
        {
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (var nested in CollectControls<T>(child))
            {
                yield return nested;
            }
        }
    }

    private static void RunOnSta(string cultureName, Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            using var _ = new UiCultureScope(cultureName);
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MusicSync.sln")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("MusicSync.sln not found above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"\{[0-9]+\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    private sealed class InMemoryRunKeyStore : IRunKeyStore
    {
        public string? GetValue(string name) => null;
        public void SetValue(string name, string value) { }
        public void DeleteValue(string name) { }
    }

    private sealed class StubHostStatusSource : IServerHostStatusSource
    {
        public ServerHostStatus Status => ServerHostStatus.Stopped;
        public event Action<ServerHostStatus>? StatusChanged { add { } remove { } }
    }

    private sealed class StubNetworkProvider : INetworkInterfaceProvider
    {
        public IReadOnlyList<NetworkInterfaceSnapshot> GetInterfaces() =>
        [
            new NetworkInterfaceSnapshot("Wi-Fi", "Intel Wi-Fi", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, [IPAddress.Parse("192.168.1.44")]),
            new NetworkInterfaceSnapshot("Ethernet", "Realtek Ethernet", NetworkInterfaceType.Ethernet, OperationalStatus.Up, [IPAddress.Parse("192.168.1.50")]),
            new NetworkInterfaceSnapshot("Tailscale", "Tailscale Tunnel", NetworkInterfaceType.Tunnel, OperationalStatus.Up, [IPAddress.Parse("100.88.12.34")])
        ];
    }

    private sealed class StubDiagnosticsClient : IServerDiagnosticsClient
    {
        public Task<HealthResponse> GetHealthAsync(Uri baseUri, CancellationToken cancellationToken = default) =>
            Task.FromResult(new HealthResponse("1.0.0", true, true));

        public Task<ToolUpdateStatus> StartToolUpdateAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ToolUpdateStatus> GetToolUpdateStatusAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
