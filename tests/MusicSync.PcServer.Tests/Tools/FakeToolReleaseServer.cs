using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace MusicSync.PcServer.Tests.Tools;

/// <summary>
/// Lokalny serwer HTTP Kestrel symulujący oficjalne wydania yt-dlp, FFmpeg (BtbN) i spotDL (API GitHub
/// z sumą SHA-256 każdego pliku) — testy nigdy nie łączą się z prawdziwym GitHubem.
/// </summary>
internal sealed class FakeToolReleaseServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, int> _requestCounts = new(StringComparer.OrdinalIgnoreCase);

    private FakeToolReleaseServer(
        WebApplication app,
        Uri baseUri,
        byte[] ytDlpPayload,
        byte[] ffmpegZipPayload,
        byte[] ffmpegExePayload)
    {
        _app = app;
        BaseUri = baseUri;
        YtDlpPayload = ytDlpPayload;
        FfmpegZipPayload = ffmpegZipPayload;
        FfmpegExePayload = ffmpegExePayload;
        YtDlpSha256 = Convert.ToHexStringLower(SHA256.HashData(ytDlpPayload));
        SpotDlPayload = Encoding.UTF8.GetBytes("fake-spotdl-win32-exe-payload-" + SpotDlReleaseVersion);
    }

    public Uri BaseUri { get; }
    public byte[] YtDlpPayload { get; }
    public byte[] FfmpegZipPayload { get; private set; }
    public byte[] FfmpegExePayload { get; }
    public string YtDlpSha256 { get; }
    public string FfmpegZipSha256 => Convert.ToHexStringLower(SHA256.HashData(FfmpegZipPayload));

    /// <summary>Podmienia archiwum FFmpeg (z poprawną sumą SHA-256) na zip z podanymi plikami.</summary>
    public void UseFfmpegZip(params (string EntryPath, byte[] Bytes)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (entryPath, bytes) in entries)
            {
                WriteEntry(archive, entryPath, bytes);
            }
        }

        FfmpegZipPayload = ms.ToArray();
    }

    public string? YtDlpChecksumsOverride { get; set; }
    public string? FfmpegChecksumsOverride { get; set; }

    /// <summary>Wersja najnowszego wydania spotDL zgłaszana przez atrapę API (zmiana także zmienia plik exe).</summary>
    public string SpotDlReleaseVersion
    {
        get => _spotDlReleaseVersion;
        set
        {
            _spotDlReleaseVersion = value;
            SpotDlPayload = Encoding.UTF8.GetBytes("fake-spotdl-win32-exe-payload-" + value);
        }
    }

    public byte[] SpotDlPayload { get; private set; }
    public string SpotDlSha256 => Convert.ToHexStringLower(SHA256.HashData(SpotDlPayload));

    /// <summary>Gdy ustawione, pole <c>digest</c> pliku exe w API (pusty tekst = brak pola).</summary>
    public string? SpotDlDigestOverride { get; set; }

    /// <summary>Gdy ustawione, API spotDL odpowiada tym kodem (np. 403) zamiast listy plików.</summary>
    public int? SpotDlApiStatusOverride { get; set; }

    /// <summary>Nagłówek <c>X-RateLimit-Remaining</c> dołączany do odpowiedzi API spotDL.</summary>
    public string? SpotDlApiRateLimitRemaining { get; set; }

    public string? LastSpotDlApiUserAgent { get; private set; }

    public string SpotDlApiUrl => new Uri(BaseUri, SpotDlApiPath).ToString();

    public string SpotDlWindowsAssetName => $"spotdl-{SpotDlReleaseVersion}-win32.exe";

    public string SpotDlWindowsAssetPath => "/spotdl/" + SpotDlWindowsAssetName;

    public const string SpotDlApiPath = "/repos/spotDL/spotify-downloader/releases/latest";

    public const string SpotDlLinuxAssetPath = "/spotdl/linux";

    private string _spotDlReleaseVersion = "4.6.0";

    public int TotalRequests => _requestCounts.Values.Sum();

    public string YtDlpUrl => new Uri(BaseUri, "/yt-dlp.exe").ToString();
    public string YtDlpChecksumsUrl => new Uri(BaseUri, "/SHA2-256SUMS").ToString();
    public string FfmpegUrl => new Uri(BaseUri, "/ffmpeg-master-latest-win64-gpl.zip").ToString();
    public string FfmpegChecksumsUrl => new Uri(BaseUri, "/checksums.sha256").ToString();

    public int GetRequestCount(string path) => _requestCounts.GetValueOrDefault(path);

    public static async Task<FakeToolReleaseServer> StartAsync()
    {
        var ytDlpBytes = Encoding.UTF8.GetBytes("fake-yt-dlp-binary-payload-v2026.11");
        var ffmpegExeBytes = Encoding.UTF8.GetBytes("fake-ffmpeg-exe-binary-payload-v9.0.2");
        var ffprobeExeBytes = Encoding.UTF8.GetBytes("fake-ffprobe-exe-binary-payload-v9.0.2");
        var ffmpegZipBytes = BuildFfmpegZip(ffmpegExeBytes, ffprobeExeBytes);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));

        var app = builder.Build();
        FakeToolReleaseServer? instance = null;

        app.MapGet("/yt-dlp.exe", () =>
        {
            instance!.Record("/yt-dlp.exe");
            return Results.Bytes(instance.YtDlpPayload, "application/octet-stream");
        });

        app.MapGet("/SHA2-256SUMS", () =>
        {
            instance!.Record("/SHA2-256SUMS");
            var body = instance.YtDlpChecksumsOverride ??
                       $"{instance.YtDlpSha256}  yt-dlp.exe\n{new string('a', 64)}  yt-dlp\n";
            return Results.Text(body, "text/plain");
        });

        app.MapGet("/ffmpeg-master-latest-win64-gpl.zip", () =>
        {
            instance!.Record("/ffmpeg-master-latest-win64-gpl.zip");
            return Results.Bytes(instance.FfmpegZipPayload, "application/zip");
        });

        app.MapGet("/checksums.sha256", () =>
        {
            instance!.Record("/checksums.sha256");
            var body = instance.FfmpegChecksumsOverride ??
                       $"{instance.FfmpegZipSha256}  ffmpeg-master-latest-win64-gpl.zip\n";
            return Results.Text(body, "text/plain");
        });

        app.MapGet(SpotDlApiPath, (HttpContext context) =>
        {
            instance!.Record(SpotDlApiPath);
            instance.LastSpotDlApiUserAgent = context.Request.Headers.UserAgent.ToString();
            if (instance.SpotDlApiRateLimitRemaining is { } remaining)
            {
                context.Response.Headers["X-RateLimit-Remaining"] = remaining;
            }

            if (instance.SpotDlApiStatusOverride is { } status)
            {
                return Results.StatusCode(status);
            }

            var windowsDigest = instance.SpotDlDigestOverride ?? "sha256:" + instance.SpotDlSha256;
            var windowsAsset = new Dictionary<string, object?>
            {
                ["name"] = instance.SpotDlWindowsAssetName,
                ["browser_download_url"] = new Uri(instance.BaseUri, instance.SpotDlWindowsAssetPath).ToString()
            };
            if (windowsDigest.Length > 0)
            {
                windowsAsset["digest"] = windowsDigest;
            }

            return Results.Json(new
            {
                tag_name = "v" + instance.SpotDlReleaseVersion,
                assets = new object[]
                {
                    new
                    {
                        name = $"spotdl-{instance.SpotDlReleaseVersion}-linux",
                        browser_download_url = new Uri(instance.BaseUri, SpotDlLinuxAssetPath).ToString(),
                        digest = "sha256:" + new string('b', 64)
                    },
                    windowsAsset
                }
            });
        });

        app.MapGet("/spotdl/{name}", (string name) =>
        {
            instance!.Record("/spotdl/" + name);
            return name == instance.SpotDlWindowsAssetName
                ? Results.Bytes(instance.SpotDlPayload, "application/octet-stream")
                : Results.Bytes(Encoding.UTF8.GetBytes("linux-binary"), "application/octet-stream");
        });

        await app.StartAsync().ConfigureAwait(false);

        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        var baseUri = new Uri(addresses.Addresses.Single());

        instance = new FakeToolReleaseServer(app, baseUri, ytDlpBytes, ffmpegZipBytes, ffmpegExeBytes);
        return instance;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private void Record(string path) => _requestCounts.AddOrUpdate(path, 1, static (_, count) => count + 1);

    private static byte[] BuildFfmpegZip(byte[] ffmpegExeBytes, byte[] ffprobeExeBytes)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "ffmpeg-master-latest-win64-gpl/bin/ffmpeg.exe", ffmpegExeBytes);
            WriteEntry(archive, "ffmpeg-master-latest-win64-gpl/bin/ffprobe.exe", ffprobeExeBytes);
            WriteEntry(archive, "ffmpeg-master-latest-win64-gpl/LICENSE.txt", Encoding.UTF8.GetBytes("GPL"));
        }

        return ms.ToArray();
    }

    private static void WriteEntry(ZipArchive archive, string entryPath, byte[] bytes)
    {
        var entry = archive.CreateEntry(entryPath);
        using var stream = entry.Open();
        stream.Write(bytes, 0, bytes.Length);
    }
}
