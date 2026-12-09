using System.ComponentModel;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Tests.Tools;

public sealed class ToolBootstrapperTests : IAsyncLifetime
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "musicsync-tools-tests-" + Guid.NewGuid().ToString("N"));

    private string ToolsDir => Path.Combine(_tempRoot, "tools");
    private string FakePathDir => Path.Combine(_tempRoot, "path");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(FakePathDir);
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
    public async Task EnsureToolsAsync_downloads_missing_ytdlp_and_ffmpeg_from_fake_server_and_reports_missing_spotdl()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        using var httpClient = new HttpClient();
        var runner = new FakeToolProcessRunner();

        var bootstrapper = new ToolBootstrapper(httpClient, CreateOptions(server, pathDirs: []), runner);
        var report = await bootstrapper.EnsureToolsAsync();

        Assert.True(report.YtDlp.IsAvailable);
        Assert.Equal(ToolSource.Downloaded, report.YtDlp.Source);
        Assert.Equal("2026.11.17", report.YtDlp.Version);
        Assert.Equal(server.YtDlpPayload, await File.ReadAllBytesAsync(report.YtDlp.ExecutablePath!));

        Assert.True(report.Ffmpeg.IsAvailable);
        Assert.Equal(ToolSource.Downloaded, report.Ffmpeg.Source);
        Assert.Equal("ffmpeg version 9.0.2", report.Ffmpeg.Version);
        Assert.Equal(server.FfmpegExePayload, await File.ReadAllBytesAsync(report.Ffmpeg.ExecutablePath!));
        Assert.True(File.Exists(Path.Combine(ToolsDir, "ffmpeg", "bin", "ffprobe.exe")));

        Assert.False(report.SpotDl.IsAvailable);
        Assert.Equal(ToolSource.None, report.SpotDl.Source);
        Assert.Contains("pip install spotdl", report.SpotDl.Message);
        Assert.False(report.IsSpotDlReady);

        Assert.Empty(Directory.GetFiles(ToolsDir, "*.tmp*"));
        Assert.Equal(1, server.GetRequestCount("/yt-dlp.exe"));
        Assert.Equal(1, server.GetRequestCount("/SHA2-256SUMS"));
        Assert.Equal(1, server.GetRequestCount("/ffmpeg-master-latest-win64-gpl.zip"));
        Assert.Equal(1, server.GetRequestCount("/checksums.sha256"));
    }

    [Fact]
    public async Task EnsureToolsAsync_does_not_download_when_tools_already_exist_in_tools_directory()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        using var httpClient = new HttpClient();
        var runner = new FakeToolProcessRunner();

        Directory.CreateDirectory(ToolsDir);
        Directory.CreateDirectory(Path.Combine(ToolsDir, "ffmpeg", "bin"));
        await File.WriteAllTextAsync(Path.Combine(ToolsDir, "yt-dlp.exe"), "existing-ytdlp");
        await File.WriteAllTextAsync(Path.Combine(ToolsDir, "ffmpeg", "bin", "ffmpeg.exe"), "existing-ffmpeg");

        var bootstrapper = new ToolBootstrapper(httpClient, CreateOptions(server, pathDirs: []), runner);
        var report = await bootstrapper.EnsureToolsAsync();

        Assert.Equal(0, server.TotalRequests);
        Assert.True(report.YtDlp.IsAvailable);
        Assert.Equal(ToolSource.LocalTools, report.YtDlp.Source);
        Assert.True(report.Ffmpeg.IsAvailable);
        Assert.Equal(ToolSource.LocalTools, report.Ffmpeg.Source);
        Assert.False(report.SpotDl.IsAvailable);
    }

    [Fact]
    public async Task EnsureToolsAsync_detects_tools_on_path_without_downloading()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        using var httpClient = new HttpClient();
        var runner = new FakeToolProcessRunner();

        await File.WriteAllTextAsync(Path.Combine(FakePathDir, "yt-dlp.exe"), "path-ytdlp");
        await File.WriteAllTextAsync(Path.Combine(FakePathDir, "ffmpeg.exe"), "path-ffmpeg");
        await File.WriteAllTextAsync(Path.Combine(FakePathDir, "spotdl.exe"), "path-spotdl");

        var bootstrapper = new ToolBootstrapper(httpClient, CreateOptions(server, pathDirs: [FakePathDir]), runner);
        var report = await bootstrapper.EnsureToolsAsync();

        Assert.Equal(0, server.TotalRequests);
        Assert.True(report.IsSpotDlReady);
        Assert.Equal(ToolSource.SystemPath, report.YtDlp.Source);
        Assert.Equal(ToolSource.SystemPath, report.Ffmpeg.Source);
        Assert.Equal(ToolSource.SystemPath, report.SpotDl.Source);
        Assert.Equal("4.2.11", report.SpotDl.Version);

        Assert.Contains(runner.Invocations, call =>
            call.FileName.EndsWith("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) &&
            call.Arguments.SequenceEqual(["-version"]));
        Assert.Contains(runner.Invocations, call =>
            call.FileName.EndsWith("yt-dlp.exe", StringComparison.OrdinalIgnoreCase) &&
            call.Arguments.SequenceEqual(["--version"]));
        Assert.Contains(runner.Invocations, call =>
            call.FileName.EndsWith("spotdl.exe", StringComparison.OrdinalIgnoreCase) &&
            call.Arguments.SequenceEqual(["--version"]));
    }

    [Fact]
    public async Task EnsureToolsAsync_rejects_ytdlp_with_bad_checksum_and_leaves_no_file()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        server.YtDlpChecksumsOverride = $"{new string('0', 64)}  yt-dlp.exe\n";

        using var httpClient = new HttpClient();
        var runner = new FakeToolProcessRunner();
        var bootstrapper = new ToolBootstrapper(httpClient, CreateOptions(server, pathDirs: []), runner);

        var ex = await Assert.ThrowsAsync<ToolChecksumMismatchException>(() => bootstrapper.EnsureToolsAsync());

        Assert.Equal("yt-dlp.exe", ex.AssetName);
        Assert.False(File.Exists(Path.Combine(ToolsDir, "yt-dlp.exe")));
        Assert.Empty(Directory.GetFiles(ToolsDir, "*.tmp*"));
    }

    [Fact]
    public async Task EnsureToolsAsync_rejects_ffmpeg_zip_with_bad_checksum_and_extracts_nothing()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        server.FfmpegChecksumsOverride = $"{new string('f', 64)}  ffmpeg-master-latest-win64-gpl.zip\n";

        using var httpClient = new HttpClient();
        var runner = new FakeToolProcessRunner();
        Directory.CreateDirectory(ToolsDir);
        await File.WriteAllTextAsync(Path.Combine(ToolsDir, "yt-dlp.exe"), "existing-ytdlp");

        var bootstrapper = new ToolBootstrapper(httpClient, CreateOptions(server, pathDirs: []), runner);

        var ex = await Assert.ThrowsAsync<ToolChecksumMismatchException>(() => bootstrapper.EnsureToolsAsync());

        Assert.Equal("ffmpeg-master-latest-win64-gpl.zip", ex.AssetName);
        Assert.False(File.Exists(Path.Combine(ToolsDir, "ffmpeg", "bin", "ffmpeg.exe")));
        Assert.Empty(Directory.GetFiles(ToolsDir, "*.tmp*"));
    }

    [Fact]
    public async Task EnsureToolsAsync_rejects_when_checksum_entry_is_missing()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        server.YtDlpChecksumsOverride = $"{new string('a', 64)}  unrelated.zip\n";

        using var httpClient = new HttpClient();
        var runner = new FakeToolProcessRunner();
        var bootstrapper = new ToolBootstrapper(httpClient, CreateOptions(server, pathDirs: []), runner);

        await Assert.ThrowsAsync<InvalidDataException>(() => bootstrapper.EnsureToolsAsync());
        Assert.False(File.Exists(Path.Combine(ToolsDir, "yt-dlp.exe")));
        Assert.Equal(0, server.GetRequestCount("/yt-dlp.exe"));
    }

    [Fact]
    public async Task UpdateToolsAsync_runs_ytdlp_update_and_pip_install_upgrade_spotdl()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        using var httpClient = new HttpClient();
        var runner = new FakeToolProcessRunner();

        Directory.CreateDirectory(ToolsDir);
        var localYtDlp = Path.Combine(ToolsDir, "yt-dlp.exe");
        await File.WriteAllTextAsync(localYtDlp, "local-ytdlp");
        var pathPip = Path.Combine(FakePathDir, "pip.exe");
        await File.WriteAllTextAsync(pathPip, "path-pip");

        var bootstrapper = new ToolBootstrapper(httpClient, CreateOptions(server, pathDirs: [FakePathDir]), runner);
        var report = await bootstrapper.UpdateToolsAsync();

        Assert.True(report.Succeeded);
        Assert.True(report.YtDlp.Succeeded);
        Assert.True(report.SpotDl.Succeeded);

        Assert.Contains(runner.Invocations, call =>
            string.Equals(call.FileName, Path.GetFullPath(localYtDlp), StringComparison.OrdinalIgnoreCase) &&
            call.Arguments.SequenceEqual(["-U"]));
        Assert.Contains(runner.Invocations, call =>
            string.Equals(call.FileName, Path.GetFullPath(pathPip), StringComparison.OrdinalIgnoreCase) &&
            call.Arguments.SequenceEqual(["install", "-U", "spotdl"]));
    }

    [Fact]
    public async Task UpdateToolsAsync_returns_readable_error_when_pip_is_missing()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        using var httpClient = new HttpClient();
        var runner = new FakeToolProcessRunner
        {
            ThrowMissingForPip = true
        };

        Directory.CreateDirectory(ToolsDir);
        await File.WriteAllTextAsync(Path.Combine(ToolsDir, "yt-dlp.exe"), "local-ytdlp");

        var bootstrapper = new ToolBootstrapper(httpClient, CreateOptions(server, pathDirs: []), runner);
        var report = await bootstrapper.UpdateToolsAsync();

        Assert.False(report.Succeeded);
        Assert.True(report.YtDlp.Succeeded);
        Assert.False(report.SpotDl.Succeeded);
        Assert.Equal(-1, report.SpotDl.ExitCode);
        Assert.Contains("pip", report.SpotDl.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("spotdl", report.SpotDl.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SystemToolProcessRunner_executes_real_process_and_captures_version()
    {
        var runner = new SystemToolProcessRunner();
        var output = await runner.RunAsync("dotnet", ["--version"]);

        Assert.Equal(0, output.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(output.StandardOutput));
    }

    private ToolBootstrapperOptions CreateOptions(FakeToolReleaseServer server, IReadOnlyList<string> pathDirs) => new()
    {
        ToolsDirectory = ToolsDir,
        SearchPath = true,
        PathDirectories = pathDirs,
        YtDlpDownloadUrl = server.YtDlpUrl,
        YtDlpChecksumsUrl = server.YtDlpChecksumsUrl,
        FfmpegDownloadUrl = server.FfmpegUrl,
        FfmpegChecksumsUrl = server.FfmpegChecksumsUrl,
        // Te testy sprawdzają ścieżkę pip; samodzielny spotDL ma własne testy (StandaloneSpotDlTests).
        SpotDlStandaloneDownload = false,
        SpotDlLatestReleaseApiUrl = server.SpotDlApiUrl
    };

    private sealed class FakeToolProcessRunner : IToolProcessRunner
    {
        public List<(string FileName, IReadOnlyList<string> Arguments)> Invocations { get; } = [];
        public bool ThrowMissingForPip { get; set; }

        public Task<ToolProcessOutput> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default)
        {
            Invocations.Add((fileName, arguments));

            var exeName = Path.GetFileName(fileName);
            if (ThrowMissingForPip && exeName.StartsWith("pip", StringComparison.OrdinalIgnoreCase))
            {
                throw new Win32Exception(2, "The system cannot find the file specified.");
            }

            if (exeName.StartsWith("yt-dlp", StringComparison.OrdinalIgnoreCase))
            {
                if (arguments.SequenceEqual(["--version"]))
                {
                    return Task.FromResult(new ToolProcessOutput(0, "2026.11.17\n", string.Empty));
                }

                if (arguments.SequenceEqual(["-U"]))
                {
                    return Task.FromResult(new ToolProcessOutput(0, "yt-dlp is up to date (2026.11.17)\n", string.Empty));
                }
            }

            if (exeName.StartsWith("ffmpeg", StringComparison.OrdinalIgnoreCase) && arguments.SequenceEqual(["-version"]))
            {
                return Task.FromResult(new ToolProcessOutput(0, "ffmpeg version 9.0.2\nbuilt with gcc\n", string.Empty));
            }

            if (exeName.StartsWith("spotdl", StringComparison.OrdinalIgnoreCase) && arguments.SequenceEqual(["--version"]))
            {
                return Task.FromResult(new ToolProcessOutput(0, "4.2.11\n", string.Empty));
            }

            if (exeName.StartsWith("pip", StringComparison.OrdinalIgnoreCase) && arguments.SequenceEqual(["install", "-U", "spotdl"]))
            {
                return Task.FromResult(new ToolProcessOutput(0, "Requirement already satisfied: spotdl\n", string.Empty));
            }

            return Task.FromResult(new ToolProcessOutput(1, string.Empty, $"Unexpected command: {fileName} {string.Join(' ', arguments)}"));
        }
    }
}
