using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Tests.Localization;
using MusicSync.AndroidApp.ViewModels;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests.Pairing;

public sealed class PairingCodeParserTests
{
    [Theory]
    [InlineData("en-US", "This QR code is not from MusicSync (expected the code from the configuration window on the computer).")]
    [InlineData("pl-PL", "Ten kod QR nie pochodzi z MusicSync (oczekiwano kodu z okna konfiguracji na komputerze).")]
    public void Foreign_code_is_explained_in_the_app_language(string culture, string expected)
    {
        using var language = new UiCultureScope(culture);

        Assert.False(PairingCodeParser.TryParse("https://example.com/", out _, out var error));
        Assert.Equal(expected, error);
    }

    [Theory]
    [InlineData("musicsync://pair?url=http%3A%2F%2F192.168.1.10%3A5222&key=ABCD-1234", "http://192.168.1.10:5222", "ABCD-1234")]
    [InlineData("  MUSICSYNC://PAIR?url=http%3A%2F%2F10.0.0.5%3A5222%2F&key=key%2Bwith%2Fplus%3D1  ", "http://10.0.0.5:5222", "key+with/plus=1")]
    [InlineData("musicsync://pair?key=K1&url=http%3A%2F%2F172.16.0.1%3A5000", "http://172.16.0.1:5000", "K1")]
    [InlineData("musicsync://pair?url=http%3A%2F%2F172.31.255.10%3A65535&key=K2", "http://172.31.255.10:65535", "K2")]
    [InlineData("musicsync://pair?url=http%3A%2F%2F100.64.0.1%3A5222&key=TS1", "http://100.64.0.1:5222", "TS1")]
    [InlineData("musicsync://pair?url=http%3A%2F%2F100.127.255.254%3A5222&key=TS2", "http://100.127.255.254:5222", "TS2")]
    public void TryParse_accepts_valid_musicsync_lan_and_tailscale_qr_payloads(
        string rawPayload,
        string expectedUrl,
        string expectedKey)
    {
        var ok = PairingCodeParser.TryParse(rawPayload, out var payload, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.NotNull(payload);
        Assert.Equal(expectedUrl, payload!.ServerUrl);
        Assert.Equal(expectedKey, payload.ApiKey);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://example.com")]
    [InlineData("http://192.168.1.10:5222")]
    [InlineData("https://pair?url=http%3A%2F%2F192.168.1.10%3A5222&key=ABC")]
    [InlineData("http://pair?url=http%3A%2F%2F192.168.1.10%3A5222&key=ABC")]
    [InlineData("WIFI:S:Home;T:WPA;P:secret;;")]
    [InlineData("musicsync://other?url=http%3A%2F%2F192.168.1.10%3A5222&key=ABC")]
    [InlineData("musicsync://pair/extra?url=http%3A%2F%2F192.168.1.10%3A5222&key=ABC")]
    [InlineData("musicsync://user@pair?url=http%3A%2F%2F192.168.1.10%3A5222&key=ABC")]
    [InlineData("musicsync://pair?url=http%3A%2F%2F192.168.1.10%3A5222&key=ABC#frag")]
    [InlineData("musicsync://pair?url=http%3A%2F%2F192.168.1.10%3A5222")]
    [InlineData("musicsync://pair?key=ABC")]
    [InlineData("musicsync://pair?url=http%3A%2F%2F192.168.1.10%3A5222&url=http%3A%2F%2F192.168.1.11%3A5222&key=ABC")]
    [InlineData("musicsync://pair?url=http%3A%2F%2F192.168.1.10%3A5222&key=A&key=B")]
    [InlineData("musicsync://pair?url=http%3A%2F%2F192.168.1.10%3A5222&key=")]
    [InlineData("musicsync://pair?url=http%3A%2F%2F192.168.1.10%3A5222&key=%20%20")]
    [InlineData("musicsync://pair?url=http%3A%2F%2F192.168.1.10%3A5222&key=bad%20key")]
    public void TryParse_rejects_foreign_malformed_or_missing_key_codes(string? rawPayload)
    {
        var ok = PairingCodeParser.TryParse(rawPayload, out var payload, out var error);

        Assert.False(ok);
        Assert.Null(payload);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("http://8.8.8.8:5222")]
    [InlineData("http://1.1.1.1:5222")]
    [InlineData("http://127.0.0.1:5222")]
    [InlineData("http://0.0.0.0:5222")]
    [InlineData("http://169.254.1.10:5222")]
    [InlineData("http://100.63.255.254:5222")]
    [InlineData("http://100.128.0.1:5222")]
    [InlineData("http://172.15.0.1:5222")]
    [InlineData("http://172.32.0.1:5222")]
    [InlineData("http://evil.com:5222")]
    [InlineData("http://localhost:5222")]
    [InlineData("https://192.168.1.10:5222")]
    [InlineData("http://192.168.1.10")]
    [InlineData("http://192.168.1.10:5222/api")]
    [InlineData("http://user:pass@192.168.1.10:5222")]
    [InlineData("http://192.168.1.10:70000")]
    public void TryParse_rejects_public_loopback_apipa_hostname_and_non_http_server_urls(string disallowedUrl)
    {
        var raw = $"musicsync://pair?url={Uri.EscapeDataString(disallowedUrl)}&key=ABCD-1234";

        var ok = PairingCodeParser.TryParse(raw, out var payload, out var error);

        Assert.False(ok);
        Assert.Null(payload);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public async Task ApplyPairingCodeAsync_fills_url_and_key_and_saves_them_after_the_connection_test()
    {
        var client = new RecordingHealthClient();
        var viewModel = new SettingsViewModel(new InMemorySettingsStore(), client);
        const string qr = "musicsync://pair?url=http%3A%2F%2F192.168.1.44%3A5222&key=PAIR-1234-5678";

        var ok = await viewModel.ApplyPairingCodeAsync(qr);

        Assert.True(ok);
        Assert.Equal("http://192.168.1.44:5222", viewModel.ServerUrl);
        Assert.Equal("PAIR-1234-5678", viewModel.ApiKey);
        Assert.Equal(1, client.HealthCalls);
        Assert.Equal("http://192.168.1.44:5222", client.ConfiguredUrl);
        Assert.Equal("PAIR-1234-5678", client.ConfiguredKey);
        Assert.Equal("The phone is connected to the PC server. The address and key are saved.", viewModel.StatusMessage);
        Assert.Contains("1.5.0", viewModel.HealthDetails, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyPairingCodeAsync_rejects_foreign_qr_without_overwriting_existing_settings_or_calling_server()
    {
        var client = new RecordingHealthClient();
        var viewModel = new SettingsViewModel(new InMemorySettingsStore(), client)
        {
            ServerUrl = "http://192.168.1.10:5222",
            ApiKey = "EXISTING-KEY"
        };

        var ok = await viewModel.ApplyPairingCodeAsync("https://malicious.example/phish");

        Assert.False(ok);
        Assert.Equal("http://192.168.1.10:5222", viewModel.ServerUrl);
        Assert.Equal("EXISTING-KEY", viewModel.ApiKey);
        Assert.Equal(0, client.HealthCalls);
        Assert.Equal(PairingCodeParser.WrongCodeError, viewModel.StatusMessage);
        Assert.Equal(string.Empty, viewModel.HealthDetails);
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        public Task<SettingsValues> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SettingsValues(string.Empty, string.Empty));

        public Task SaveAsync(SettingsValues values, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class RecordingHealthClient : ISyncApiClient
    {
        public int HealthCalls { get; private set; }
        public string? ConfiguredUrl { get; private set; }
        public string? ConfiguredKey { get; private set; }

        public void Configure(string serverUrl, string apiKey)
        {
            ConfiguredUrl = serverUrl;
            ConfiguredKey = apiKey;
        }

        public Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default)
        {
            HealthCalls++;
            return Task.FromResult(new HealthResponse("1.5.0", true, false));
        }

        public Task<string> GetToolsUpdateStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult("""{"state":"idle","succeeded":null}""");

        public Task<Guid> CreateJobAsync(CreateJobRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<JobStatusResponse> GetJobStatusAsync(Guid jobId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteJobAsync(Guid jobId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> UpdateToolsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> DownloadFileAsync(
            Guid jobId,
            string fileName,
            Stream destination,
            string? expectedSha256 = null,
            IProgress<long>? bytesDownloadedProgress = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
