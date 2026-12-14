using System.Net;
using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray.Tests.Updates;

public sealed class ServerReleaseClientTests
{
    private static async Task<ReleaseLookup> LookupAsync(FakeReleaseHttp http)
    {
        using var client = new HttpClient(http);
        return await new GitHubServerReleaseClient(client).GetLatestAsync();
    }

    [Fact]
    public async Task A_stable_release_gives_the_version_installer_and_checksums()
    {
        var http = new FakeReleaseHttp().Respond(ReleaseSamples.LatestUrl, HttpStatusCode.OK, ReleaseSamples.LatestJson());

        var lookup = await LookupAsync(http);

        Assert.Equal(ReleaseLookupStatus.Found, lookup.Status);
        Assert.Equal(new ReleaseVersion(1, 3, 0), lookup.Release!.Version);
        Assert.Equal(ReleaseSamples.InstallerUrl, lookup.Release.Installer.DownloadUrl.ToString());
        Assert.Equal(ReleaseSamples.ChecksumsUrl, lookup.Release.Checksums.DownloadUrl.ToString());
    }

    [Fact]
    public async Task The_request_is_anonymous_and_names_a_generic_client()
    {
        var http = new FakeReleaseHttp().Respond(ReleaseSamples.LatestUrl, HttpStatusCode.OK, ReleaseSamples.LatestJson());

        await LookupAsync(http);

        var request = Assert.Single(http.Requests);
        Assert.Equal(ReleaseSamples.LatestUrl, request.RequestUri!.ToString());
        Assert.Equal("MusicSync-Server", request.Headers.UserAgent.ToString());
        Assert.Null(request.Headers.Authorization);
    }

    [Theory]
    [InlineData("v1.3.0", true, false)]
    [InlineData("v1.3.0", false, true)]
    [InlineData("v1.3.0-rc1", false, false)]
    public async Task Pre_releases_and_drafts_are_never_offered(string tag, bool prerelease, bool draft)
    {
        var http = new FakeReleaseHttp().Respond(
            ReleaseSamples.LatestUrl,
            HttpStatusCode.OK,
            ReleaseSamples.LatestJson(tag, prerelease, draft));

        var lookup = await LookupAsync(http);

        Assert.Equal(ReleaseLookupStatus.NoStableRelease, lookup.Status);
        Assert.Null(lookup.Release);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, ReleaseLookupStatus.NotFound)]
    [InlineData(HttpStatusCode.Forbidden, ReleaseLookupStatus.RateLimited)]
    [InlineData(HttpStatusCode.TooManyRequests, ReleaseLookupStatus.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, ReleaseLookupStatus.NetworkError)]
    public async Task Http_errors_become_clear_results(HttpStatusCode status, ReleaseLookupStatus expected)
    {
        var http = new FakeReleaseHttp().Respond(ReleaseSamples.LatestUrl, status, "{}");

        var lookup = await LookupAsync(http);

        Assert.Equal(expected, lookup.Status);
    }

    [Fact]
    public async Task Being_offline_is_a_result_not_an_exception()
    {
        var http = new FakeReleaseHttp().Fail(ReleaseSamples.LatestUrl, new HttpRequestException("No such host is known."));

        var lookup = await LookupAsync(http);

        Assert.Equal(ReleaseLookupStatus.NetworkError, lookup.Status);
        Assert.Contains("No such host", lookup.Detail);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task A_release_without_the_installer_or_checksums_is_invalid(bool withInstaller, bool withChecksums)
    {
        var http = new FakeReleaseHttp().Respond(
            ReleaseSamples.LatestUrl,
            HttpStatusCode.OK,
            ReleaseSamples.LatestJson(withInstaller: withInstaller, withChecksums: withChecksums));

        var lookup = await LookupAsync(http);

        Assert.Equal(ReleaseLookupStatus.InvalidRelease, lookup.Status);
        Assert.Contains("MusicSync-Server-Setup.exe", lookup.Detail);
    }

    [Theory]
    [InlineData("""{"tag_name":"latest","assets":[]}""")]
    [InlineData("not json")]
    [InlineData("[]")]
    public void Malformed_answers_are_invalid(string json)
    {
        Assert.Equal(ReleaseLookupStatus.InvalidRelease, GitHubServerReleaseClient.ParseLatest(json).Status);
    }
}
