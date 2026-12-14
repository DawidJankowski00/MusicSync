using System.Net;
using System.Security.Cryptography;
using System.Text;
using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray.Tests.Updates;

/// <summary>An HTTP handler with fixed answers per URL; no request leaves the process.</summary>
internal sealed class FakeReleaseHttp : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    public List<HttpRequestMessage> Requests { get; } = [];

    public FakeReleaseHttp Respond(string url, HttpStatusCode status, string body = "") =>
        Respond(url, status, Encoding.UTF8.GetBytes(body));

    public FakeReleaseHttp Respond(string url, HttpStatusCode status, byte[] body, string? redirectedTo = null)
    {
        _routes[url] = request => new HttpResponseMessage(status)
        {
            Content = new ByteArrayContent(body),
            // HttpClient sets the final address here after following redirects.
            RequestMessage = redirectedTo is null ? request : new HttpRequestMessage(HttpMethod.Get, redirectedTo)
        };
        return this;
    }

    public FakeReleaseHttp Fail(string url, Exception exception)
    {
        _routes[url] = _ => throw exception;
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        var url = request.RequestUri!.ToString();
        return _routes.TryGetValue(url, out var route)
            ? Task.FromResult(route(request))
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
    }
}

internal static class ReleaseSamples
{
    public const string LatestUrl = "https://api.github.com/repos/DawidJankowski00/MusicSync/releases/latest";
    public const string InstallerUrl = "https://github.com/DawidJankowski00/MusicSync/releases/download/v1.3.0/MusicSync-Server-Setup.exe";
    public const string ChecksumsUrl = "https://github.com/DawidJankowski00/MusicSync/releases/download/v1.3.0/SHA256SUMS.txt";

    public static byte[] InstallerBytes { get; } = Encoding.ASCII.GetBytes("MZ fake installer for tests " + new string('x', 200));

    public static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static string ChecksumsFor(byte[] installer) =>
        $"{Sha256(installer)}  MusicSync-Server-Setup.exe\n{new string('a', 64)}  MusicSync.apk\n";

    public static string LatestJson(
        string tag = "v1.3.0",
        bool prerelease = false,
        bool draft = false,
        bool withInstaller = true,
        bool withChecksums = true,
        string installerUrl = InstallerUrl,
        long? installerSize = null)
    {
        var assets = new List<string>
        {
            """{"name":"MusicSync.apk","size":100,"browser_download_url":"https://github.com/DawidJankowski00/MusicSync/releases/download/v1.3.0/MusicSync.apk"}"""
        };
        if (withInstaller)
        {
            assets.Add($$"""{"name":"MusicSync-Server-Setup.exe","size":{{installerSize ?? InstallerBytes.Length}},"browser_download_url":"{{installerUrl}}"}""");
        }

        if (withChecksums)
        {
            assets.Add($$"""{"name":"SHA256SUMS.txt","size":260,"browser_download_url":"{{ChecksumsUrl}}"}""");
        }

        return $$"""
            {"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(prerelease ? "true" : "false")}},
             "assets":[{{string.Join(",", assets)}}]}
            """;
    }

    public static ServerRelease Release(string installerUrl = InstallerUrl, string checksumsUrl = ChecksumsUrl, long? size = null) =>
        new(
            "v1.3.0",
            new ReleaseVersion(1, 3, 0),
            new ReleaseAsset("MusicSync-Server-Setup.exe", size ?? InstallerBytes.Length, new Uri(installerUrl)),
            new ReleaseAsset("SHA256SUMS.txt", 260, new Uri(checksumsUrl)));
}
