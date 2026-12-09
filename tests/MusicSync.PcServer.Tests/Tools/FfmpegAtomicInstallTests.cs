using System.Collections.Concurrent;
using System.Text;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Tests.Tools;

/// <summary>
/// FFmpeg pojawia się w tools/ffmpeg/bin dopiero w całości (MS-67). Zadania pobierania sprawdzają ten plik
/// przy każdym starcie (SpotDlToolPathResolver), więc nie mogą trafić na plik w trakcie rozpakowywania.
/// Wszystko na lokalnym serwerze i w folderze tymczasowym.
/// </summary>
public sealed class FfmpegAtomicInstallTests : IAsyncLifetime
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "musicsync-ffmpeg-atomic-" + Guid.NewGuid().ToString("N"));

    private string ToolsDir => Path.Combine(_tempRoot, "tools");
    private string BinDir => Path.Combine(ToolsDir, "ffmpeg", "bin");
    private string TargetFfmpeg => Path.Combine(BinDir, "ffmpeg.exe");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(ToolsDir);
        // yt-dlp już jest, więc EnsureToolsAsync pobiera tylko FFmpeg.
        File.WriteAllText(Path.Combine(ToolsDir, "yt-dlp.exe"), "existing-ytdlp");
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task Ffmpeg_is_written_outside_bin_first_and_appears_in_bin_only_when_complete()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        var events = new ConcurrentQueue<string>();
        using var watcher = new FileSystemWatcher(ToolsDir)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
        };
        watcher.Created += (_, e) => events.Enqueue(e.FullPath);
        watcher.Renamed += (_, e) => events.Enqueue(e.FullPath);
        watcher.EnableRaisingEvents = true;

        // Przed instalacją zadanie nie dostałoby FFmpeg z tools/.
        Assert.Null(Resolver().Resolve().FfmpegPath);

        var report = await CreateBootstrapper(server).EnsureToolsAsync();

        Assert.Equal(Path.GetFullPath(TargetFfmpeg), Path.GetFullPath(report.Ffmpeg.ExecutablePath!));
        Assert.Equal(server.FfmpegExePayload, await File.ReadAllBytesAsync(TargetFfmpeg));
        Assert.Equal(TargetFfmpeg, Resolver().Resolve().FfmpegPath);

        // Zdarzenia systemu plików przychodzą w kolejności operacji: najpierw ffmpeg.exe powstaje
        // w folderze tymczasowym, a w bin/ pojawia się dopiero przeniesiony gotowy plik.
        var ordered = await WaitForAsync(events, path => SamePath(path, TargetFfmpeg));
        var firstAtTarget = ordered.FindIndex(path => SamePath(path, TargetFfmpeg));
        var firstStaged = ordered.FindIndex(path =>
            string.Equals(Path.GetFileName(path), "ffmpeg.exe", StringComparison.OrdinalIgnoreCase) &&
            !SamePath(Path.GetDirectoryName(path)!, BinDir));
        Assert.True(
            firstStaged >= 0 && firstStaged < firstAtTarget,
            "ffmpeg.exe powstał od razu w tools/ffmpeg/bin zamiast w folderze tymczasowym:" +
            Environment.NewLine + string.Join(Environment.NewLine, ordered));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Failure_while_installing_leaves_no_ffmpeg_that_a_job_would_use()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        // Coś blokuje miejsce na ffprobe.exe (folder o tej nazwie), więc instalacja przerywa się w połowie.
        Directory.CreateDirectory(Path.Combine(BinDir, "ffprobe.exe"));

        await Assert.ThrowsAnyAsync<Exception>(() => CreateBootstrapper(server).EnsureToolsAsync());

        Assert.False(File.Exists(TargetFfmpeg), "Po nieudanej instalacji został plik tools/ffmpeg/bin/ffmpeg.exe.");
        Assert.Null(Resolver().Resolve().FfmpegPath);
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Archive_without_ffmpeg_installs_nothing_and_cleans_up()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        server.UseFfmpegZip(
            ("ffmpeg-master-latest-win64-gpl/bin/ffprobe.exe", Encoding.UTF8.GetBytes("ffprobe-only")),
            ("ffmpeg-master-latest-win64-gpl/LICENSE.txt", Encoding.UTF8.GetBytes("GPL")));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => CreateBootstrapper(server).EnsureToolsAsync());

        Assert.Contains("did not contain an ffmpeg executable", ex.Message);
        Assert.False(Directory.Exists(BinDir) && Directory.EnumerateFileSystemEntries(BinDir).Any(),
            "Z niepełnego archiwum trafiły pliki do tools/ffmpeg/bin.");
        Assert.Null(Resolver().Resolve().FfmpegPath);
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Bad_checksum_leaves_no_staging_folder()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        server.FfmpegChecksumsOverride = $"{new string('f', 64)}  ffmpeg-master-latest-win64-gpl.zip\n";

        await Assert.ThrowsAsync<ToolChecksumMismatchException>(() => CreateBootstrapper(server).EnsureToolsAsync());

        Assert.False(File.Exists(TargetFfmpeg));
        AssertNoLeftovers();
    }

    private void AssertNoLeftovers()
    {
        Assert.Empty(Directory.GetFiles(ToolsDir, "*.tmp*"));
        Assert.Empty(Directory.GetDirectories(ToolsDir, "*.tmp*"));
    }

    private SpotDlToolPathResolver Resolver() => new(new SpotDlProviderOptions(), ToolsDir);

    private ToolBootstrapper CreateBootstrapper(FakeToolReleaseServer server) => new(
        new HttpClient(),
        new ToolBootstrapperOptions
        {
            ToolsDirectory = ToolsDir,
            SearchPath = false,
            PathDirectories = [],
            YtDlpDownloadUrl = server.YtDlpUrl,
            YtDlpChecksumsUrl = server.YtDlpChecksumsUrl,
            FfmpegDownloadUrl = server.FfmpegUrl,
            FfmpegChecksumsUrl = server.FfmpegChecksumsUrl,
            SpotDlStandaloneDownload = false,
            SpotDlLatestReleaseApiUrl = server.SpotDlApiUrl
        },
        new VersionOnlyRunner());

    private static bool SamePath(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private static async Task<List<string>> WaitForAsync(ConcurrentQueue<string> events, Func<string, bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!events.Any(condition) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        return [.. events];
    }

    /// <summary>Odpowiada na sprawdzanie wersji; nie uruchamia żadnych programów.</summary>
    private sealed class VersionOnlyRunner : IToolProcessRunner
    {
        public Task<ToolProcessOutput> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default)
        {
            var name = Path.GetFileName(fileName);
            var output = name.StartsWith("ffmpeg", StringComparison.OrdinalIgnoreCase)
                ? "ffmpeg version 9.0.2\n"
                : name.StartsWith("yt-dlp", StringComparison.OrdinalIgnoreCase)
                    ? "2026.11.17\n"
                    : string.Empty;
            return Task.FromResult(new ToolProcessOutput(0, output, string.Empty));
        }
    }
}
