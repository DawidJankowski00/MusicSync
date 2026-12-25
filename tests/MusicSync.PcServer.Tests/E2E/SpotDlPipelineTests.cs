using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
        Assert.EndsWith(Path.Combine(jobId.ToString("N"), "{artist} - {title} [ms-{track-id}].{output-ext}"), args[3]);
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
        Assert.Equal(["download", PlaylistUrl, "--output", Path.Combine("x", "{artist} - {title} [ms-{track-id}].{output-ext}"), "--format", "mp3"],
            spotDl.BuildArguments(PlaylistUrl, "x", "mp3"));
    }

    [Fact]
    public async Task Tools_added_after_the_first_job_are_used_by_the_next_job_without_restart()
    {
        var runner = new RecordingStreamingProcessRunner();
        await using var baseFactory = new MusicSyncServerFactory(extraSettings: new Dictionary<string, string?>
        {
            ["Tools:ToolsDirectory"] = ToolsDir,
            ["Server:WorkDirectory"] = Path.Combine(_root, "downloads")
        });
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IStreamingProcessRunner>();
                services.AddSingleton<IStreamingProcessRunner>(runner);
            }));
        using var client = JobApi.CreateClient(factory);

        var firstJobId = await JobApi.PostSpotDlJobAsync(client, PlaylistUrl);
        var firstStatus = await JobApi.WaitForFinishAsync(client, firstJobId, TimeSpan.FromSeconds(30));

        Assert.Equal(JobStatus.Completed, firstStatus.Status);
        var firstRun = Assert.Single(runner.Runs);
        Assert.Equal("spotdl", firstRun.FileName);
        Assert.DoesNotContain("--ffmpeg", firstRun.Arguments);

        // Symulujemy zakończone pobieranie w tle: pliki pojawiają się po pierwszym zadaniu.
        var spotDl = Path.Combine(ToolsDir, "spotdl.exe");
        File.WriteAllText(spotDl, string.Empty);
        var ffmpeg = Path.Combine(ToolsDir, "ffmpeg.exe");
        File.WriteAllText(ffmpeg, string.Empty);

        var secondJobId = await JobApi.PostSpotDlJobAsync(client, PlaylistUrl);
        var secondStatus = await JobApi.WaitForFinishAsync(client, secondJobId, TimeSpan.FromSeconds(30));

        Assert.Equal(JobStatus.Completed, secondStatus.Status);
        var runs = runner.Runs;
        Assert.Equal(2, runs.Count);
        Assert.Equal(spotDl, runs[1].FileName);

        var ffmpegIndex = Array.IndexOf(runs[1].Arguments.ToArray(), "--ffmpeg");
        Assert.True(ffmpegIndex >= 0, "spotdl nie dostał --ffmpeg: " + string.Join(' ', runs[1].Arguments));
        Assert.Equal(ffmpeg, runs[1].Arguments[ffmpegIndex + 1]);
    }

    [Fact]
    public async Task Explicit_spotdl_path_from_config_wins_over_the_tools_copy()
    {
        var toolsSpotDl = Path.Combine(ToolsDir, "spotdl.exe");
        File.WriteAllText(toolsSpotDl, string.Empty);
        var runner = new RecordingStreamingProcessRunner();
        await using var baseFactory = new MusicSyncServerFactory(extraSettings: new Dictionary<string, string?>
        {
            ["Tools:ToolsDirectory"] = ToolsDir,
            ["Server:WorkDirectory"] = Path.Combine(_root, "downloads"),
            ["SpotDl:ExecutablePath"] = "spotdl"
        });
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IStreamingProcessRunner>();
                services.AddSingleton<IStreamingProcessRunner>(runner);
            }));
        using var client = JobApi.CreateClient(factory);

        var jobId = await JobApi.PostSpotDlJobAsync(client, PlaylistUrl);
        var status = await JobApi.WaitForFinishAsync(client, jobId, TimeSpan.FromSeconds(30));

        Assert.Equal(JobStatus.Completed, status.Status);
        Assert.Equal("spotdl", Assert.Single(runner.Runs).FileName);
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

    private sealed record ProcessRun(string FileName, IReadOnlyList<string> Arguments);

    private sealed class RecordingStreamingProcessRunner : IStreamingProcessRunner
    {
        private readonly ConcurrentQueue<ProcessRun> _runs = new();

        public IReadOnlyList<ProcessRun> Runs => _runs.ToArray();

        public Task<ProcessRunResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            Action<string>? onOutputLine = null,
            CancellationToken cancellationToken = default)
        {
            _runs.Enqueue(new ProcessRun(fileName, arguments.ToArray()));

            var outputIndex = -1;
            for (var i = 0; i + 1 < arguments.Count; i++)
            {
                if (arguments[i] == "--output")
                {
                    outputIndex = i;
                    break;
                }
            }

            if (outputIndex >= 0)
            {
                var outputPath = arguments[outputIndex + 1];
                var outputDirectory = Path.GetDirectoryName(outputPath) ?? workingDirectory;
                if (!string.IsNullOrWhiteSpace(outputDirectory))
                {
                    Directory.CreateDirectory(outputDirectory);
                    File.WriteAllText(Path.Combine(outputDirectory, "Track.mp3"), "audio");
                }
            }

            onOutputLine?.Invoke("Found 1 songs in Test");
            onOutputLine?.Invoke("Downloaded 1 songs");
            return Task.FromResult(new ProcessRunResult(0, "Downloaded 1 songs", null));
        }
    }
}
