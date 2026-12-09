using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Tests.Tools;

/// <summary>
/// Samodzielny spotDL (exe z wydań spotDL, bez Pythona): pobranie z weryfikacją SHA-256 z API GitHub,
/// aktualizacja tylko na nowszą wersję i czytelne błędy przy braku sieci lub limicie GitHub.
/// Wszystko na atrapie serwera wydań i w katalogu tymczasowym.
/// </summary>
public sealed class StandaloneSpotDlTests : IAsyncLifetime
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "musicsync-spotdl-standalone-tests-" + Guid.NewGuid().ToString("N"));

    private string ToolsDir => Path.Combine(_tempRoot, "tools");
    private string FakePathDir => Path.Combine(_tempRoot, "path");
    private string SpotDlExe => Path.Combine(ToolsDir, "spotdl.exe");
    private string VersionMarker => Path.Combine(ToolsDir, "spotdl.version");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(ToolsDir);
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
    public async Task EnsureToolsAsync_downloads_windows_spotdl_exe_with_verified_checksum_when_missing()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        await WriteLocalYtDlpAndFfmpegAsync();
        var runner = new SpotDlProcessRunner();

        var report = await CreateBootstrapper(server, runner).EnsureToolsAsync();

        Assert.True(report.SpotDl.IsAvailable);
        Assert.Equal(ToolSource.Downloaded, report.SpotDl.Source);
        Assert.Equal(Path.GetFullPath(SpotDlExe), report.SpotDl.ExecutablePath);
        Assert.Equal("4.6.0", report.SpotDl.Version);
        Assert.True(report.IsSpotDlReady);
        Assert.Equal(server.SpotDlPayload, await File.ReadAllBytesAsync(SpotDlExe));
        Assert.Equal("4.6.0", await File.ReadAllTextAsync(VersionMarker));

        // Tylko plik dla Windows, nigdy wersja linuksowa; API wołane z nagłówkiem User-Agent (wymóg GitHub).
        Assert.Equal(1, server.GetRequestCount(server.SpotDlWindowsAssetPath));
        Assert.Equal(0, server.GetRequestCount(FakeToolReleaseServer.SpotDlLinuxAssetPath));
        Assert.Equal("MusicSync-PcServer", server.LastSpotDlApiUserAgent);
        Assert.Empty(Directory.GetFiles(ToolsDir, "*.tmp*"));
    }

    [Fact]
    public async Task EnsureToolsAsync_rejects_spotdl_with_bad_checksum_and_leaves_no_file()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        server.SpotDlDigestOverride = "sha256:" + new string('0', 64);
        await WriteLocalYtDlpAndFfmpegAsync();

        var report = await CreateBootstrapper(server, new SpotDlProcessRunner()).EnsureToolsAsync();

        Assert.False(report.SpotDl.IsAvailable);
        Assert.Contains("uszkodzony", report.SpotDl.Message);
        Assert.Equal(1, server.GetRequestCount(server.SpotDlWindowsAssetPath));
        Assert.False(File.Exists(SpotDlExe));
        Assert.False(File.Exists(VersionMarker));
        Assert.Empty(Directory.GetFiles(ToolsDir, "*.tmp*"));
    }

    [Fact]
    public async Task EnsureToolsAsync_does_not_download_spotdl_without_sha256_digest_in_release()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        server.SpotDlDigestOverride = string.Empty;
        await WriteLocalYtDlpAndFfmpegAsync();

        var report = await CreateBootstrapper(server, new SpotDlProcessRunner()).EnsureToolsAsync();

        Assert.False(report.SpotDl.IsAvailable);
        Assert.Contains("SHA-256", report.SpotDl.Message);
        Assert.Equal(0, server.GetRequestCount(server.SpotDlWindowsAssetPath));
        Assert.False(File.Exists(SpotDlExe));
    }

    [Fact]
    public async Task EnsureToolsAsync_reports_readable_error_without_network_and_does_not_throw()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        await WriteLocalYtDlpAndFfmpegAsync();
        var options = CreateOptions(server);
        options.SpotDlLatestReleaseApiUrl = ClosedLocalPortUrl();

        var report = await new ToolBootstrapper(new HttpClient(), options, new SpotDlProcessRunner()).EnsureToolsAsync();

        Assert.False(report.SpotDl.IsAvailable);
        Assert.Contains("brak połączenia z internetem", report.SpotDl.Message);
        Assert.True(report.YtDlp.IsAvailable);
        Assert.True(report.Ffmpeg.IsAvailable);
        Assert.False(File.Exists(SpotDlExe));
    }

    [Fact]
    public async Task EnsureToolsAsync_reports_github_rate_limit_in_plain_words()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        server.SpotDlApiStatusOverride = 403;
        server.SpotDlApiRateLimitRemaining = "0";
        await WriteLocalYtDlpAndFfmpegAsync();

        var report = await CreateBootstrapper(server, new SpotDlProcessRunner()).EnsureToolsAsync();

        Assert.False(report.SpotDl.IsAvailable);
        Assert.Contains("ogranicza liczbę pobrań", report.SpotDl.Message);
        Assert.Equal(0, server.GetRequestCount(server.SpotDlWindowsAssetPath));
    }

    [Fact]
    public async Task EnsureToolsAsync_keeps_pip_hint_and_skips_github_when_standalone_download_is_disabled()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        await WriteLocalYtDlpAndFfmpegAsync();
        var options = CreateOptions(server);
        options.SpotDlStandaloneDownload = false;

        var report = await new ToolBootstrapper(new HttpClient(), options, new SpotDlProcessRunner()).EnsureToolsAsync();

        Assert.False(report.SpotDl.IsAvailable);
        Assert.Contains("pip install spotdl", report.SpotDl.Message);
        Assert.Equal(0, server.GetRequestCount(FakeToolReleaseServer.SpotDlApiPath));
    }

    [Fact]
    public async Task DetectAsync_message_for_missing_spotdl_needs_no_python_when_standalone_download_is_enabled()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();

        var report = await CreateBootstrapper(server, new SpotDlProcessRunner()).DetectAsync();

        Assert.False(report.SpotDl.IsAvailable);
        Assert.Contains("pobiera go sam", report.SpotDl.Message);
        Assert.DoesNotContain("pip", report.SpotDl.Message);
        Assert.Equal(0, server.TotalRequests);
    }

    [Fact]
    public async Task UpdateToolsAsync_does_not_download_when_installed_standalone_spotdl_is_current()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        await WriteLocalYtDlpAndFfmpegAsync();
        await File.WriteAllTextAsync(SpotDlExe, "installed-spotdl-4.6.0");
        await File.WriteAllTextAsync(VersionMarker, "4.6.0");
        var runner = new SpotDlProcessRunner();

        var report = await CreateBootstrapper(server, runner).UpdateToolsAsync();

        Assert.True(report.SpotDl.Succeeded);
        Assert.Contains("aktualny (4.6.0)", report.SpotDl.Output);
        Assert.Equal(1, server.GetRequestCount(FakeToolReleaseServer.SpotDlApiPath));
        Assert.Equal(0, server.GetRequestCount(server.SpotDlWindowsAssetPath));
        Assert.Equal("installed-spotdl-4.6.0", await File.ReadAllTextAsync(SpotDlExe));
        Assert.DoesNotContain(runner.Invocations, call => Path.GetFileName(call.FileName).StartsWith("pip", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UpdateToolsAsync_replaces_older_standalone_spotdl_with_newer_release()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        server.SpotDlReleaseVersion = "4.7.1";
        await WriteLocalYtDlpAndFfmpegAsync();
        await File.WriteAllTextAsync(SpotDlExe, "installed-spotdl-4.6.0");
        await File.WriteAllTextAsync(VersionMarker, "4.6.0");

        var report = await CreateBootstrapper(server, new SpotDlProcessRunner()).UpdateToolsAsync();

        Assert.True(report.SpotDl.Succeeded);
        Assert.Equal("Zaktualizowano spotDL z 4.6.0 do 4.7.1.", report.SpotDl.Output);
        Assert.Equal(server.SpotDlPayload, await File.ReadAllBytesAsync(SpotDlExe));
        Assert.Equal("4.7.1", await File.ReadAllTextAsync(VersionMarker));
        Assert.Empty(Directory.GetFiles(ToolsDir, "*.tmp*"));
    }

    [Fact]
    public async Task UpdateToolsAsync_uses_version_reported_by_spotdl_when_marker_file_is_missing()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        await WriteLocalYtDlpAndFfmpegAsync();
        await File.WriteAllTextAsync(SpotDlExe, "installed-spotdl");
        var runner = new SpotDlProcessRunner { SpotDlVersionOutput = "4.6.0\n" };

        var report = await CreateBootstrapper(server, runner).UpdateToolsAsync();

        Assert.True(report.SpotDl.Succeeded);
        Assert.Equal(0, server.GetRequestCount(server.SpotDlWindowsAssetPath));
        Assert.Equal("installed-spotdl", await File.ReadAllTextAsync(SpotDlExe));
    }

    [Fact]
    public async Task UpdateToolsAsync_keeps_using_pip_for_spotdl_installed_on_path()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        await WriteLocalYtDlpAndFfmpegAsync();
        await File.WriteAllTextAsync(Path.Combine(FakePathDir, "spotdl.exe"), "pip-installed-spotdl");
        await File.WriteAllTextAsync(Path.Combine(FakePathDir, "pip.exe"), "pip");
        var runner = new SpotDlProcessRunner();
        var options = CreateOptions(server);
        options.PathDirectories = [FakePathDir];

        var report = await new ToolBootstrapper(new HttpClient(), options, runner).UpdateToolsAsync();

        Assert.True(report.SpotDl.Succeeded);
        Assert.Contains(runner.Invocations, call =>
            Path.GetFileName(call.FileName) == "pip.exe" && call.Arguments.SequenceEqual(["install", "-U", "spotdl"]));
        Assert.Equal(0, server.GetRequestCount(FakeToolReleaseServer.SpotDlApiPath));
        Assert.False(File.Exists(SpotDlExe));
    }

    [Fact]
    public async Task UpdateToolsAsync_without_network_fails_readably_and_keeps_installed_spotdl()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        await WriteLocalYtDlpAndFfmpegAsync();
        await File.WriteAllTextAsync(SpotDlExe, "installed-spotdl-4.5.0");
        await File.WriteAllTextAsync(VersionMarker, "4.5.0");
        var options = CreateOptions(server);
        options.SpotDlLatestReleaseApiUrl = ClosedLocalPortUrl();

        var report = await new ToolBootstrapper(new HttpClient(), options, new SpotDlProcessRunner()).UpdateToolsAsync();

        Assert.False(report.SpotDl.Succeeded);
        Assert.Equal(-1, report.SpotDl.ExitCode);
        Assert.Contains("brak połączenia z internetem", report.SpotDl.ErrorMessage);
        Assert.Equal("installed-spotdl-4.5.0", await File.ReadAllTextAsync(SpotDlExe));
    }

    [Fact]
    public async Task UpdateToolsAsync_reports_spotdl_in_use_and_leaves_running_file_untouched()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        server.SpotDlReleaseVersion = "4.7.0";
        await WriteLocalYtDlpAndFfmpegAsync();
        await File.WriteAllTextAsync(SpotDlExe, "running-spotdl-4.6.0");
        await File.WriteAllTextAsync(VersionMarker, "4.6.0");

        ToolUpdateReport report;
        // Działające pobieranie muzyki trzyma spotdl.exe otwarty; podmiana musi się nie udać bez szkody.
        await using (new FileStream(SpotDlExe, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            report = await CreateBootstrapper(server, new SpotDlProcessRunner()).UpdateToolsAsync();
        }

        Assert.False(report.SpotDl.Succeeded);
        Assert.Contains("używany", report.SpotDl.ErrorMessage);
        Assert.Equal("running-spotdl-4.6.0", await File.ReadAllTextAsync(SpotDlExe));
        Assert.Equal("4.6.0", await File.ReadAllTextAsync(VersionMarker));
        Assert.Empty(Directory.GetFiles(ToolsDir, "*.tmp*"));
    }

    [Fact]
    public async Task DetectAsync_runs_slow_spotdl_exe_once_and_probes_again_only_after_the_file_changes()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        await WriteLocalYtDlpAndFfmpegAsync();
        await File.WriteAllTextAsync(SpotDlExe, "installed-spotdl-4.6.0");
        var runner = new SpotDlProcessRunner();
        var bootstrapper = CreateBootstrapper(server, runner);

        var first = await bootstrapper.DetectAsync();
        var second = await bootstrapper.DetectAsync();

        Assert.True(first.IsSpotDlReady);
        Assert.True(second.IsSpotDlReady);
        Assert.Equal("4.6.0", second.SpotDl.Version);
        Assert.Equal(1, runner.Invocations.Count(call => Path.GetFileName(call.FileName) == "spotdl.exe"));

        // Podmieniony plik (aktualizacja) musi zostać sprawdzony od nowa, z nową wersją.
        await File.WriteAllTextAsync(SpotDlExe, "installed-spotdl-4.7.0-longer");
        File.SetLastWriteTimeUtc(SpotDlExe, DateTime.UtcNow.AddMinutes(1));
        runner.SpotDlVersionOutput = "4.7.0\n";

        var third = await bootstrapper.DetectAsync();

        Assert.Equal("4.7.0", third.SpotDl.Version);
        Assert.Equal(2, runner.Invocations.Count(call => Path.GetFileName(call.FileName) == "spotdl.exe"));
    }

    [Fact]
    public async Task DetectAsync_reports_spotdl_missing_after_the_cached_file_is_deleted()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        await WriteLocalYtDlpAndFfmpegAsync();
        await File.WriteAllTextAsync(SpotDlExe, "installed-spotdl-4.6.0");
        var bootstrapper = CreateBootstrapper(server, new SpotDlProcessRunner());

        Assert.True((await bootstrapper.DetectAsync()).SpotDl.IsAvailable);
        File.Delete(SpotDlExe);

        Assert.False((await bootstrapper.DetectAsync()).SpotDl.IsAvailable);
    }

    [Fact]
    public async Task StartupService_downloads_missing_spotdl_in_background_when_enabled()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        await WriteLocalYtDlpAndFfmpegAsync();
        var options = CreateOptions(server);
        var service = new ToolBootstrapperStartupService(
            new ToolBootstrapper(new HttpClient(), options, new SpotDlProcessRunner()),
            options);

        await service.StartAsync(CancellationToken.None);
        await service.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(server.SpotDlPayload, await File.ReadAllBytesAsync(SpotDlExe));
    }

    [Fact]
    public async Task StartupService_does_nothing_when_disabled()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        var options = CreateOptions(server);
        options.DownloadMissingOnStartup = false;
        var service = new ToolBootstrapperStartupService(
            new ToolBootstrapper(new HttpClient(), options, new SpotDlProcessRunner()),
            options);

        await service.StartAsync(CancellationToken.None);
        await service.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(0, server.TotalRequests);
        Assert.False(File.Exists(SpotDlExe));
    }

    private ToolBootstrapper CreateBootstrapper(FakeToolReleaseServer server, SpotDlProcessRunner runner) =>
        new(new HttpClient(), CreateOptions(server), runner);

    private ToolBootstrapperOptions CreateOptions(FakeToolReleaseServer server) => new()
    {
        ToolsDirectory = ToolsDir,
        SearchPath = true,
        PathDirectories = [],
        YtDlpDownloadUrl = server.YtDlpUrl,
        YtDlpChecksumsUrl = server.YtDlpChecksumsUrl,
        FfmpegDownloadUrl = server.FfmpegUrl,
        FfmpegChecksumsUrl = server.FfmpegChecksumsUrl,
        SpotDlStandaloneDownload = true,
        SpotDlLatestReleaseApiUrl = server.SpotDlApiUrl
    };

    private async Task WriteLocalYtDlpAndFfmpegAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(ToolsDir, "yt-dlp.exe"), "local-ytdlp");
        await File.WriteAllTextAsync(Path.Combine(ToolsDir, "ffmpeg.exe"), "local-ffmpeg");
    }

    /// <summary>Adres na porcie lokalnym, na którym nic nie słucha — symulacja braku internetu.</summary>
    private static string ClosedLocalPortUrl()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return $"http://127.0.0.1:{port}/repos/spotDL/spotify-downloader/releases/latest";
    }

    private sealed class SpotDlProcessRunner : IToolProcessRunner
    {
        public List<(string FileName, IReadOnlyList<string> Arguments)> Invocations { get; } = [];

        public string SpotDlVersionOutput { get; set; } = "4.6.0\n";

        public Task<ToolProcessOutput> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default)
        {
            Invocations.Add((fileName, arguments));
            var exeName = Path.GetFileName(fileName);

            var output = exeName switch
            {
                _ when exeName.StartsWith("yt-dlp", StringComparison.OrdinalIgnoreCase) => "2026.11.17\n",
                _ when exeName.StartsWith("ffmpeg", StringComparison.OrdinalIgnoreCase) => "ffmpeg version 9.0.2\n",
                _ when exeName.StartsWith("spotdl", StringComparison.OrdinalIgnoreCase) => SpotDlVersionOutput,
                _ when exeName.StartsWith("pip", StringComparison.OrdinalIgnoreCase) => "Requirement already satisfied: spotdl\n",
                _ => null
            };

            return Task.FromResult(output is null
                ? new ToolProcessOutput(1, string.Empty, "Unexpected command")
                : new ToolProcessOutput(0, output, string.Empty));
        }
    }
}
