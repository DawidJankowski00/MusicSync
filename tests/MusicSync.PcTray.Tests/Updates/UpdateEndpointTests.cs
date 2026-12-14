using System.Net;
using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray.Tests.Updates;

public sealed class UpdateEndpointTests : IDisposable
{
    private readonly TempDirectory _dir = new("musicsync-update-endpoint-");

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("https://example.com")]
    [InlineData("http://192.168.1.10:8765")]
    [InlineData("ftp://127.0.0.1/")]
    public void Only_an_address_on_this_computer_replaces_github(string? value)
    {
        Assert.Equal(UpdateEndpoint.Default, UpdateEndpoint.Parse(value));
    }

    [Fact]
    public void A_loopback_test_server_is_used_for_checks_and_downloads()
    {
        var endpoint = UpdateEndpoint.Parse("http://127.0.0.1:8765/");

        Assert.True(endpoint.IsTest);
        Assert.Equal("http://127.0.0.1:8765", endpoint.ApiBase);
        Assert.Equal(new Uri("http://127.0.0.1:8765/"), endpoint.TestOrigin);
    }

    [Fact]
    public async Task The_downloader_accepts_the_test_origin_but_no_other_plain_http_address()
    {
        const string base_ = "http://127.0.0.1:8765/download/";
        var installer = ReleaseSamples.InstallerBytes;
        var http = new FakeReleaseHttp()
            .Respond(base_ + "SHA256SUMS.txt", HttpStatusCode.OK, ReleaseSamples.ChecksumsFor(installer))
            .Respond(base_ + "MusicSync-Server-Setup.exe", HttpStatusCode.OK, installer);
        using var client = new HttpClient(http);
        var release = ReleaseSamples.Release(base_ + "MusicSync-Server-Setup.exe", base_ + "SHA256SUMS.txt");

        var withOrigin = await new ServerUpdateDownloader(client, _dir.Combine("a"), new Uri("http://127.0.0.1:8765")).DownloadAsync(release);
        var otherPort = await new ServerUpdateDownloader(client, _dir.Combine("b"), new Uri("http://127.0.0.1:9999")).DownloadAsync(release);
        var notLoopback = await new ServerUpdateDownloader(client, _dir.Combine("c"), new Uri("http://example.com:8765")).DownloadAsync(release);
        var none = await new ServerUpdateDownloader(client, _dir.Combine("d")).DownloadAsync(release);

        Assert.Equal(UpdateDownloadStatus.Verified, withOrigin.Status);
        Assert.Equal(UpdateDownloadStatus.HostNotAllowed, otherPort.Status);
        Assert.Equal(UpdateDownloadStatus.HostNotAllowed, notLoopback.Status);
        Assert.Equal(UpdateDownloadStatus.HostNotAllowed, none.Status);
    }
}
