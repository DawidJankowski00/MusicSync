using System.Drawing;
using System.Net;
using System.Net.NetworkInformation;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Services;
using MusicSync.PcTray.Forms;
using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.ViewModels;
using MusicSync.Shared;

namespace MusicSync.PcTray.Tests.Pairing;

public sealed class PairingQrTests : IDisposable
{
    private readonly TempDirectory _dir = new("musicsync-tray-pairing-qr-");

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("http://192.168.1.10:5222", "ABCD-1234-EFGH-5678", "musicsync://pair?url=http%3A%2F%2F192.168.1.10%3A5222&key=ABCD-1234-EFGH-5678")]
    [InlineData("http://10.0.0.5:5222/", "key+with/chars=1", "musicsync://pair?url=http%3A%2F%2F10.0.0.5%3A5222&key=key%2Bwith%2Fchars%3D1")]
    [InlineData("http://172.16.4.8:6000", "MYKEY-1234", "musicsync://pair?url=http%3A%2F%2F172.16.4.8%3A6000&key=MYKEY-1234")]
    [InlineData("http://100.64.12.34:5222", "TS-KEY-01", "musicsync://pair?url=http%3A%2F%2F100.64.12.34%3A5222&key=TS-KEY-01")]
    [InlineData("http://100.127.255.254:5222", "TS-KEY-02", "musicsync://pair?url=http%3A%2F%2F100.127.255.254%3A5222&key=TS-KEY-02")]
    public void TryBuild_accepts_private_lan_and_tailscale_addresses_and_encodes_parameters(
        string serverUrl,
        string apiKey,
        string expectedUri)
    {
        var ok = PairingUriBuilder.TryBuild(serverUrl, apiKey, out var actualUri, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(expectedUri, actualUri);
    }

    [Theory]
    [InlineData(null, "VALID-KEY")]
    [InlineData("", "VALID-KEY")]
    [InlineData("http://8.8.8.8:5222", "VALID-KEY")]
    [InlineData("http://1.1.1.1:5222", "VALID-KEY")]
    [InlineData("http://127.0.0.1:5222", "VALID-KEY")]
    [InlineData("http://169.254.1.10:5222", "VALID-KEY")]
    [InlineData("http://100.63.255.254:5222", "VALID-KEY")]
    [InlineData("http://100.128.0.1:5222", "VALID-KEY")]
    [InlineData("http://172.15.0.1:5222", "VALID-KEY")]
    [InlineData("http://172.32.0.1:5222", "VALID-KEY")]
    [InlineData("http://example.com:5222", "VALID-KEY")]
    [InlineData("https://192.168.1.10:5222", "VALID-KEY")]
    [InlineData("http://192.168.1.10:5222/api", "VALID-KEY")]
    [InlineData("http://user:pass@192.168.1.10:5222", "VALID-KEY")]
    [InlineData("http://192.168.1.10:5222", "")]
    [InlineData("http://192.168.1.10:5222", "   ")]
    [InlineData("http://192.168.1.10:5222", "BAD KEY")]
    public void TryBuild_rejects_public_loopback_non_http_and_invalid_keys(string? serverUrl, string? apiKey)
    {
        var ok = PairingUriBuilder.TryBuild(serverUrl, apiKey, out var uri, out var error);

        Assert.False(ok);
        Assert.Equal(string.Empty, uri);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Render_produces_crisp_qr_bitmap_and_changes_when_key_changes()
    {
        Assert.True(PairingUriBuilder.TryBuild("http://192.168.1.44:5222", "AAAA-BBBB-CCCC", out var firstUri, out _));
        Assert.True(PairingUriBuilder.TryBuild("http://192.168.1.44:5222", "ZZZZ-YYYY-XXXX", out var secondUri, out _));

        using var firstBitmap = PairingQrRenderer.Render(firstUri);
        using var secondBitmap = PairingQrRenderer.Render(secondUri);

        Assert.True(firstBitmap.Width >= 60);
        Assert.Equal(firstBitmap.Width, firstBitmap.Height);
        Assert.Equal(secondBitmap.Size, firstBitmap.Size);
        Assert.True(HasBothBlackAndWhitePixels(firstBitmap));
        Assert.True(HasPixelDifference(firstBitmap, secondBitmap));
    }

    [Fact]
    public void ConfigurationForm_generates_qr_and_refreshes_when_key_changes()
    {
        RunOnSta(() =>
        {
            var store = ServerSettingsStore.CreateDefault(_dir.Combine("appdata"));
            store.Save(new ServerSettings("INIT-1111-2222-3333", 5222));
            var autostart = new AutostartManager(new InMemoryRunKeyStore(), @"C:\Program Files\MusicSync\MusicSyncServer.exe");
            var generatedCount = 0;
            using var vm = new ConfigurationViewModel(
                store,
                autostart,
                new StubHostStatusSource(),
                new StubNetworkProvider(),
                new StubDiagnosticsClient(),
                keyGenerator: () => $"NEWK-EY00-000{++generatedCount}");

            using var form = new ConfigurationForm(vm);

            Assert.True(form.HasQrImage);
            Assert.Equal(
                "musicsync://pair?url=http%3A%2F%2F192.168.1.44%3A5222&key=INIT-1111-2222-3333",
                form.CurrentPairingUri);

            vm.GenerateNewKey();

            Assert.True(form.HasQrImage);
            Assert.Equal(
                "musicsync://pair?url=http%3A%2F%2F192.168.1.44%3A5222&key=NEWK-EY00-0001",
                form.CurrentPairingUri);

            vm.PortText = "5333";

            Assert.Equal(
                "musicsync://pair?url=http%3A%2F%2F192.168.1.44%3A5333&key=NEWK-EY00-0001",
                form.CurrentPairingUri);

            vm.ApiKey = string.Empty;

            Assert.False(form.HasQrImage);
            Assert.Null(form.CurrentPairingUri);
        });
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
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

    private static bool HasBothBlackAndWhitePixels(Bitmap bitmap)
    {
        var hasBlack = false;
        var hasWhite = false;
        for (var y = 0; y < bitmap.Height && !(hasBlack && hasWhite); y += 2)
        {
            for (var x = 0; x < bitmap.Width; x += 2)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.R < 32 && pixel.G < 32 && pixel.B < 32)
                {
                    hasBlack = true;
                }
                else if (pixel.R > 224 && pixel.G > 224 && pixel.B > 224)
                {
                    hasWhite = true;
                }
            }
        }

        return hasBlack && hasWhite;
    }

    private static bool HasPixelDifference(Bitmap left, Bitmap right)
    {
        var width = Math.Min(left.Width, right.Width);
        var height = Math.Min(left.Height, right.Height);
        for (var y = 0; y < height; y += 2)
        {
            for (var x = 0; x < width; x += 2)
            {
                if (left.GetPixel(x, y).ToArgb() != right.GetPixel(x, y).ToArgb())
                {
                    return true;
                }
            }
        }

        return false;
    }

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
            new NetworkInterfaceSnapshot(
                "Wi-Fi",
                "Test Wi-Fi",
                NetworkInterfaceType.Wireless80211,
                OperationalStatus.Up,
                [IPAddress.Parse("192.168.1.44")])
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
