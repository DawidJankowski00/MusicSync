using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Tests.Auth;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.E2E;

/// <summary>
/// Przebieg przez prawdziwy serwer (Program.cs, kolejka, SpotDlProvider, endpointy) z udawanym programem
/// spotdl (skrypt PowerShell), który "pobiera" trzy MP3 z tagami ID3. Działa bez spotDL i bez sieci.
/// </summary>
public sealed class SpotDlPipelineTests : IDisposable
{
    private const string PlaylistUrl = "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M?si=e2e&pt=x";

    private static readonly (string Artist, string Title)[] Tracks =
    [
        ("Artysta Pierwszy", "Utwór Łąka"),
        ("Second Artist", "Song Two"),
        ("Third Artist", "Song Three")
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "musicsync-e2e-pipeline-" + Guid.NewGuid().ToString("N"));

    public SpotDlPipelineTests()
    {
        Directory.CreateDirectory(FixturesDir);
        Directory.CreateDirectory(ToolsDir);
        foreach (var (artist, title) in Tracks)
        {
            File.WriteAllBytes(
                Path.Combine(FixturesDir, $"{artist} - {title}.mp3"),
                Id3Tags.CreateTaggedMp3(title, artist, "E2E Playlist"));
        }
    }

    private string FixturesDir => Path.Combine(_root, "fixtures");

    private string ToolsDir => Path.Combine(_root, "tools");

    private string ArgsLog => Path.Combine(_root, "spotdl-args.txt");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Playlist_job_through_real_server_ends_with_three_tagged_mp3_files_downloadable_over_http()
    {
        await using var factory = CreateFactory();
        using var client = JobApi.CreateClient(factory);

        var jobId = await JobApi.PostSpotDlJobAsync(client, PlaylistUrl);
        var status = await JobApi.WaitForFinishAsync(client, jobId, TimeSpan.FromSeconds(60));

        Assert.True(status.Status == JobStatus.Completed, $"{status.Status}: {status.LastMessage}");
        Assert.Equal(3, status.TotalFiles);
        Assert.Equal(3, status.ReadyFiles);
        Assert.Equal(3, status.Files.Count);

        foreach (var (artist, title) in Tracks)
        {
            var fileName = $"{artist} - {title}.mp3";
            var dto = Assert.Single(status.Files, f => f.FileName == fileName);

            var bytes = await JobApi.DownloadFileAsync(client, jobId, fileName);
            Assert.Equal(dto.SizeBytes, bytes.LongLength);
            Assert.Equal(dto.Sha256, Convert.ToHexStringLower(SHA256.HashData(bytes)));

            var tags = Id3Tags.ReadTextFrames(bytes);
            Assert.NotNull(tags);
            Assert.Equal(title, tags["TIT2"]);
            Assert.Equal(artist, tags["TPE1"]);
        }

        // spotdl dostał adres playlisty, szablon nazwy w katalogu zadania i format mp3; bez FFmpeg w tools/ - bez --ffmpeg.
        var args = File.ReadAllLines(ArgsLog);
        Assert.Equal("download", args[0]);
        Assert.Equal(PlaylistUrl, args[1]);
        Assert.Equal("--output", args[2]);
        Assert.EndsWith(Path.Combine(jobId.ToString("N"), "{artist} - {title}.{output-ext}"), args[3]);
        Assert.Equal(["--format", "mp3"], args[4..6]);
        Assert.DoesNotContain("--ffmpeg", args);
    }

    [Fact]
    public async Task Ffmpeg_from_tools_directory_is_passed_to_spotdl()
    {
        var ffmpeg = Path.Combine(ToolsDir, "ffmpeg", "bin", "ffmpeg.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(ffmpeg)!);
        await File.WriteAllTextAsync(ffmpeg, "not a real ffmpeg - only its path is checked");

        await using var factory = CreateFactory();
        using var client = JobApi.CreateClient(factory);

        var jobId = await JobApi.PostSpotDlJobAsync(client, PlaylistUrl);
        await JobApi.WaitForFinishAsync(client, jobId, TimeSpan.FromSeconds(60));

        var args = File.ReadAllLines(ArgsLog);
        var index = Array.IndexOf(args, "--ffmpeg");
        Assert.True(index >= 0, "spotdl nie dostał --ffmpeg: " + string.Join(' ', args));
        Assert.Equal(ffmpeg, args[index + 1]);
    }

    [Fact]
    public async Task Server_registers_SpotDlProvider_as_engine_for_spotDl_jobs_without_any_SpotDl_settings()
    {
        await using var factory = new MusicSyncServerFactory(extraSettings: new Dictionary<string, string?>
        {
            ["Tools:ToolsDirectory"] = ToolsDir,
            ["Server:WorkDirectory"] = Path.Combine(_root, "downloads")
        });

        var provider = factory.Services.GetKeyedService<IDownloadProvider>(DownloadEngine.SpotDl);

        var spotDl = Assert.IsType<SpotDlProvider>(provider);
        Assert.Equal(DownloadEngine.SpotDl, spotDl.Engine);
        // Domyślnie program "spotdl" z PATH (tools/ jest puste), bez wymuszonej ścieżki FFmpeg.
        Assert.Equal(["download", PlaylistUrl, "--output", Path.Combine("x", "{artist} - {title}.{output-ext}"), "--format", "mp3"],
            spotDl.BuildArguments(PlaylistUrl, "x", "mp3"));
    }

    private MusicSyncServerFactory CreateFactory()
    {
        var script = Path.Combine(_root, "fake-spotdl.ps1");
        // Tylko ASCII: Windows PowerShell 5.1 czyta skrypt bez BOM w stronie kodowej ANSI.
        File.WriteAllText(script, $$"""
            $args | Set-Content -LiteralPath '{{ArgsLog}}' -Encoding UTF8
            $outIdx = [Array]::IndexOf($args, '--output')
            $outDir = Split-Path -Parent $args[$outIdx + 1]
            [Console]::Out.WriteLine('Found 3 songs in E2E Playlist (Playlist)')
            [Console]::Out.Flush()
            foreach ($file in Get-ChildItem -LiteralPath '{{FixturesDir}}' -Filter *.mp3) {
                Copy-Item -LiteralPath $file.FullName -Destination $outDir
                [Console]::Out.WriteLine('Downloaded "' + $file.BaseName + '"')
                [Console]::Out.Flush()
            }
            exit 0
            """);

        return new MusicSyncServerFactory(extraSettings: new Dictionary<string, string?>
        {
            ["Tools:ToolsDirectory"] = ToolsDir,
            ["Server:WorkDirectory"] = Path.Combine(_root, "downloads"),
            ["SpotDl:ExecutablePath"] = "powershell.exe",
            ["SpotDl:PrefixArguments:0"] = "-NoProfile",
            ["SpotDl:PrefixArguments:1"] = "-NonInteractive",
            ["SpotDl:PrefixArguments:2"] = "-ExecutionPolicy",
            ["SpotDl:PrefixArguments:3"] = "Bypass",
            ["SpotDl:PrefixArguments:4"] = "-File",
            ["SpotDl:PrefixArguments:5"] = script
        });
    }
}
