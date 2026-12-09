using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Tests.Tools;

/// <summary>
/// Domyślny katalog narzędzi (yt-dlp, FFmpeg, spotDL): <c>&lt;exe&gt;\tools</c>, gdy folder programu jest zapisywalny,
/// albo <c>%LOCALAPPDATA%\MusicSync\tools</c>, gdy folder programu nie ma prawa zapisu (MS-66).
/// Testy używają katalogów tymczasowych i podstawionego sprawdzania zapisywalności (Reguła 5).
/// </summary>
public sealed class ToolsDirectoryFallbackTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "musicsync-tools-fallback-" + Guid.NewGuid().ToString("N"));

    private string ExeDir => Path.Combine(_tempRoot, "program-files");
    private string LocalAppDataDir => Path.Combine(_tempRoot, "localappdata");
    private string UserConfigDir => Path.Combine(_tempRoot, "appdata", "MusicSync");

    public ToolsDirectoryFallbackTests()
    {
        Directory.CreateDirectory(ExeDir);
        Directory.CreateDirectory(LocalAppDataDir);
        Directory.CreateDirectory(UserConfigDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ResolveDefaultToolsDirectory_uses_exe_tools_when_writable_and_local_appdata_when_not_writable()
    {
        var readOnlyResolved = ServerPaths.ResolveDefaultToolsDirectory(
            @"C:\Program Files\MusicSync",
            LocalAppDataDir,
            isWritable: _ => false);

        Assert.Equal(Path.Combine(LocalAppDataDir, "MusicSync", "tools"), readOnlyResolved);

        var writableResolved = ServerPaths.ResolveDefaultToolsDirectory(
            ExeDir,
            LocalAppDataDir,
            isWritable: _ => true);

        Assert.Equal(Path.Combine(ExeDir, "tools"), writableResolved);
    }

    [Fact]
    public async Task BuildApp_falls_back_to_local_appdata_tools_and_downloads_and_resolves_tools_there_when_exe_dir_is_not_writable()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        await using var app = BuildServerApp(server, isWritable: false);

        var expectedToolsDir = Path.Combine(LocalAppDataDir, "MusicSync", "tools");
        var options = app.Services.GetRequiredService<IOptions<ToolBootstrapperOptions>>().Value;
        Assert.Equal(expectedToolsDir, options.ToolsDirectory);

        var report = await app.Services.GetRequiredService<ToolBootstrapper>().EnsureToolsAsync();

        var expectedYtDlp = Path.Combine(expectedToolsDir, "yt-dlp.exe");
        var expectedFfmpeg = Path.Combine(expectedToolsDir, "ffmpeg", "bin", "ffmpeg.exe");
        var expectedSpotDl = Path.Combine(expectedToolsDir, "spotdl.exe");
        Assert.Equal(expectedYtDlp, report.YtDlp.ExecutablePath);
        Assert.Equal(expectedFfmpeg, report.Ffmpeg.ExecutablePath);
        Assert.True(File.Exists(expectedYtDlp));
        Assert.True(File.Exists(expectedFfmpeg));
        Assert.Empty(Directory.EnumerateFileSystemEntries(ExeDir));

        // Resolver zadań widzi pobrane narzędzia (FFmpeg + spotdl.exe) w wyliczonym folderze %LOCALAPPDATA%\MusicSync\tools.
        File.WriteAllText(expectedSpotDl, "downloaded-spotdl");
        var resolved = app.Services.GetRequiredService<SpotDlToolPathResolver>().Resolve();
        Assert.Equal(expectedSpotDl, resolved.ExecutablePath);
        Assert.Equal(expectedFfmpeg, resolved.FfmpegPath);
    }

    [Fact]
    public async Task BuildApp_uses_exe_tools_directory_when_exe_dir_is_writable()
    {
        await using var server = await FakeToolReleaseServer.StartAsync();
        await using var app = BuildServerApp(server, isWritable: true);

        var options = app.Services.GetRequiredService<IOptions<ToolBootstrapperOptions>>().Value;

        Assert.Equal(Path.Combine(ExeDir, "tools"), options.ToolsDirectory);
    }

    [Fact]
    public async Task BuildApp_explicit_tools_directory_wins_even_when_exe_dir_is_not_writable()
    {
        var explicitToolsDir = Path.Combine(_tempRoot, "custom-tools");
        Directory.CreateDirectory(explicitToolsDir);
        File.WriteAllText(Path.Combine(explicitToolsDir, "spotdl.exe"), "custom-spotdl");
        await using var server = await FakeToolReleaseServer.StartAsync();
        await using var app = BuildServerApp(server, isWritable: false, explicitToolsDirectory: explicitToolsDir);

        var options = app.Services.GetRequiredService<IOptions<ToolBootstrapperOptions>>().Value;
        var resolved = app.Services.GetRequiredService<SpotDlToolPathResolver>().Resolve();

        Assert.Equal(explicitToolsDir, options.ToolsDirectory);
        Assert.Equal(Path.Combine(explicitToolsDir, "spotdl.exe"), resolved.ExecutablePath);
    }

    private WebApplication BuildServerApp(
        FakeToolReleaseServer releaseServer,
        bool isWritable,
        string? explicitToolsDirectory = null)
    {
        var configValues = new Dictionary<string, string?>
        {
            ["Server:ApiKey"] = "TOOLS-FALLBACK-TEST-KEY",
            ["Server:Discovery:Enabled"] = "false",
            ["Tools:SearchPath"] = "false",
            ["Tools:DownloadMissingOnStartup"] = "false",
            ["Tools:SpotDlStandaloneDownload"] = "false",
            ["Tools:AutoUpdate:Enabled"] = "false",
            ["Tools:YtDlpDownloadUrl"] = releaseServer.YtDlpUrl,
            ["Tools:YtDlpChecksumsUrl"] = releaseServer.YtDlpChecksumsUrl,
            ["Tools:FfmpegDownloadUrl"] = releaseServer.FfmpegUrl,
            ["Tools:FfmpegChecksumsUrl"] = releaseServer.FfmpegChecksumsUrl
        };
        if (explicitToolsDirectory is not null)
        {
            configValues["Tools:ToolsDirectory"] = explicitToolsDirectory;
        }

        return Program.BuildApp(
            [],
            new WebApplicationOptions { ContentRootPath = ExeDir },
            builder =>
            {
                builder.WebHost.UseUrls("http://127.0.0.1:0");
                builder.Configuration.AddInMemoryCollection(configValues);
                builder.Services.AddSingleton<IToolProcessRunner, VersionOnlyRunner>();
            },
            userConfigDirectory: UserConfigDir,
            exeDirectory: ExeDir,
            localAppDataDirectory: LocalAppDataDir,
            isDirectoryWritable: _ => isWritable);
    }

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
                    : name.StartsWith("spotdl", StringComparison.OrdinalIgnoreCase)
                        ? "4.6.0\n"
                        : string.Empty;
            return Task.FromResult(new ToolProcessOutput(0, output, string.Empty));
        }
    }
}
