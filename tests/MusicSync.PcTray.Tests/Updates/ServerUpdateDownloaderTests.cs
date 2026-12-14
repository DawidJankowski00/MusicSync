using System.Net;
using System.Text;
using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray.Tests.Updates;

public sealed class ServerUpdateDownloaderTests : IDisposable
{
    private readonly TempDirectory _dir = new("musicsync-update-tests-");

    public void Dispose() => _dir.Dispose();

    private string UpdatesDirectory => _dir.Combine("updates");

    private async Task<UpdateDownloadResult> DownloadAsync(FakeReleaseHttp http, ServerRelease? release = null)
    {
        using var client = new HttpClient(http);
        return await new ServerUpdateDownloader(client, UpdatesDirectory).DownloadAsync(release ?? ReleaseSamples.Release());
    }

    private static FakeReleaseHttp ServerWith(byte[] installer, string checksums) =>
        new FakeReleaseHttp()
            .Respond(ReleaseSamples.ChecksumsUrl, HttpStatusCode.OK, checksums)
            .Respond(ReleaseSamples.InstallerUrl, HttpStatusCode.OK, installer);

    private string[] FilesLeft() =>
        Directory.Exists(UpdatesDirectory) ? Directory.GetFiles(UpdatesDirectory).Select(f => Path.GetFileName(f)).ToArray() : [];

    [Fact]
    public async Task A_matching_installer_is_kept_under_its_final_name()
    {
        var http = ServerWith(ReleaseSamples.InstallerBytes, ReleaseSamples.ChecksumsFor(ReleaseSamples.InstallerBytes));

        var result = await DownloadAsync(http);

        Assert.Equal(UpdateDownloadStatus.Verified, result.Status);
        Assert.Equal(Path.Combine(UpdatesDirectory, "MusicSync-Server-Setup-1.3.0.exe"), result.InstallerPath);
        Assert.Equal(ReleaseSamples.InstallerBytes, File.ReadAllBytes(result.InstallerPath!));
        Assert.Equal(["MusicSync-Server-Setup-1.3.0.exe"], FilesLeft());
    }

    [Fact]
    public async Task A_checksum_mismatch_deletes_the_file()
    {
        var tampered = ReleaseSamples.InstallerBytes.ToArray();
        tampered[^1] ^= 0xFF;
        var http = ServerWith(tampered, ReleaseSamples.ChecksumsFor(ReleaseSamples.InstallerBytes));

        var result = await DownloadAsync(http);

        Assert.Equal(UpdateDownloadStatus.ChecksumMismatch, result.Status);
        Assert.Null(result.InstallerPath);
        Assert.Empty(FilesLeft());
    }

    [Fact]
    public async Task A_size_mismatch_deletes_the_file()
    {
        var longer = ReleaseSamples.InstallerBytes.Concat(Encoding.ASCII.GetBytes("extra")).ToArray();
        var http = ServerWith(longer, ReleaseSamples.ChecksumsFor(longer));

        var result = await DownloadAsync(http);

        Assert.Equal(UpdateDownloadStatus.SizeMismatch, result.Status);
        Assert.Empty(FilesLeft());
    }

    [Fact]
    public async Task Without_a_checksum_entry_nothing_is_downloaded()
    {
        var http = ServerWith(ReleaseSamples.InstallerBytes, $"{new string('a', 64)}  MusicSync.apk\n");

        var result = await DownloadAsync(http);

        Assert.Equal(UpdateDownloadStatus.MissingChecksum, result.Status);
        Assert.DoesNotContain(http.Requests, r => r.RequestUri!.ToString() == ReleaseSamples.InstallerUrl);
        Assert.Empty(FilesLeft());
    }

    [Theory]
    [InlineData("http://github.com/DawidJankowski00/MusicSync/releases/download/v1.3.0/MusicSync-Server-Setup.exe")]
    [InlineData("https://example.com/MusicSync-Server-Setup.exe")]
    [InlineData("https://github.com.evil.example/MusicSync-Server-Setup.exe")]
    public async Task A_download_host_that_is_not_allowed_is_never_contacted(string installerUrl)
    {
        var http = ServerWith(ReleaseSamples.InstallerBytes, ReleaseSamples.ChecksumsFor(ReleaseSamples.InstallerBytes));

        var result = await DownloadAsync(http, ReleaseSamples.Release(installerUrl: installerUrl));

        Assert.Equal(UpdateDownloadStatus.HostNotAllowed, result.Status);
        Assert.Empty(http.Requests);
        Assert.Empty(FilesLeft());
    }

    [Fact]
    public async Task A_redirect_to_a_github_asset_host_is_followed()
    {
        var http = new FakeReleaseHttp()
            .Respond(ReleaseSamples.ChecksumsUrl, HttpStatusCode.OK, Encoding.UTF8.GetBytes(ReleaseSamples.ChecksumsFor(ReleaseSamples.InstallerBytes)))
            .Respond(ReleaseSamples.InstallerUrl, HttpStatusCode.OK, ReleaseSamples.InstallerBytes,
                redirectedTo: "https://release-assets.githubusercontent.com/github-production-release-asset/1/abc");

        var result = await DownloadAsync(http);

        Assert.Equal(UpdateDownloadStatus.Verified, result.Status);
    }

    [Fact]
    public async Task A_redirect_to_another_host_is_rejected_and_nothing_is_kept()
    {
        var http = new FakeReleaseHttp()
            .Respond(ReleaseSamples.ChecksumsUrl, HttpStatusCode.OK, Encoding.UTF8.GetBytes(ReleaseSamples.ChecksumsFor(ReleaseSamples.InstallerBytes)))
            .Respond(ReleaseSamples.InstallerUrl, HttpStatusCode.OK, ReleaseSamples.InstallerBytes,
                redirectedTo: "https://downloads.example.com/MusicSync-Server-Setup.exe");

        var result = await DownloadAsync(http);

        Assert.Equal(UpdateDownloadStatus.HostNotAllowed, result.Status);
        Assert.Empty(FilesLeft());
    }

    [Fact]
    public async Task A_server_error_during_the_download_leaves_nothing_behind()
    {
        var http = new FakeReleaseHttp()
            .Respond(ReleaseSamples.ChecksumsUrl, HttpStatusCode.OK, ReleaseSamples.ChecksumsFor(ReleaseSamples.InstallerBytes))
            .Respond(ReleaseSamples.InstallerUrl, HttpStatusCode.BadGateway, "bad gateway");

        var result = await DownloadAsync(http);

        Assert.Equal(UpdateDownloadStatus.NetworkError, result.Status);
        Assert.Empty(FilesLeft());
    }

    [Fact]
    public async Task Older_downloads_are_removed_before_a_new_one()
    {
        Directory.CreateDirectory(UpdatesDirectory);
        File.WriteAllText(Path.Combine(UpdatesDirectory, "MusicSync-Server-Setup-1.2.5.exe"), "old");
        File.WriteAllText(Path.Combine(UpdatesDirectory, "MusicSync-Server-Setup-1.2.6.exe.part"), "half");
        var http = ServerWith(ReleaseSamples.InstallerBytes, ReleaseSamples.ChecksumsFor(ReleaseSamples.InstallerBytes));

        await DownloadAsync(http);

        Assert.Equal(["MusicSync-Server-Setup-1.3.0.exe"], FilesLeft());
    }

    [Fact]
    public void Checksum_lines_parse_in_both_sha256sum_forms()
    {
        var hash = new string('A', 64);
        var parsed = ReleaseChecksums.Parse($"{hash}  MusicSync-Server-Setup.exe\r\n{hash} *PcServer-win-x64.zip\nnot a checksum line\n");

        Assert.Equal(new string('a', 64), parsed["MusicSync-Server-Setup.exe"]);
        Assert.Equal(new string('a', 64), parsed["PcServer-win-x64.zip"]);
        Assert.Equal(2, parsed.Count);
    }

    [Fact]
    public void The_default_folder_is_under_local_app_data()
    {
        Assert.Equal(
            Path.Combine(_dir.Path, "MusicSync", "updates"),
            ServerUpdateDownloader.DefaultDirectory(_dir.Path));
    }
}
