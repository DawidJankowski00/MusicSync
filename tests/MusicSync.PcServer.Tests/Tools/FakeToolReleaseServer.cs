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
/// Lokalny serwer HTTP Kestrel symulujący oficjalne wydania yt-dlp i FFmpeg (BtbN) wraz z sumami SHA-256.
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
        FfmpegZipSha256 = Convert.ToHexStringLower(SHA256.HashData(ffmpegZipPayload));
    }

    public Uri BaseUri { get; }
    public byte[] YtDlpPayload { get; }
    public byte[] FfmpegZipPayload { get; }
    public byte[] FfmpegExePayload { get; }
    public string YtDlpSha256 { get; }
    public string FfmpegZipSha256 { get; }

    public string? YtDlpChecksumsOverride { get; set; }
    public string? FfmpegChecksumsOverride { get; set; }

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
