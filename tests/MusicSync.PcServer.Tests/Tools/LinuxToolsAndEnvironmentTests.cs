using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Tests.Tools;

/// <summary>
/// The server on Linux (home server, container): tools from the system instead of Windows downloads, one data folder
/// and the port from the environment; on Windows nothing changes when those variables are not set.
/// </summary>
public sealed class LinuxToolsAndEnvironmentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "musicsync-linux-" + Guid.NewGuid().ToString("N"));

    public LinuxToolsAndEnvironmentTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Windows_downloads_and_the_automatic_update_are_on_only_on_windows_by_default()
    {
        Assert.Equal(OperatingSystem.IsWindows(), new ToolBootstrapperOptions().DownloadMissingBinaries);
        Assert.Equal(OperatingSystem.IsWindows(), new ToolBootstrapperOptions().SpotDlStandaloneDownload);
        Assert.Equal(OperatingSystem.IsWindows(), new ToolAutoUpdateOptions().Enabled);
    }

    [Fact]
    public async Task Without_downloads_missing_tools_are_reported_and_nothing_is_fetched()
    {
        var handler = new CountingHandler();
        var options = new ToolBootstrapperOptions
        {
            ToolsDirectory = Path.Combine(_root, "tools"),
            SearchPath = true,
            PathDirectories = [Path.Combine(_root, "empty-path")],
            DownloadMissingBinaries = false,
            SpotDlStandaloneDownload = false
        };

        var report = await new ToolBootstrapper(new HttpClient(handler), options, new VersionRunner()).EnsureToolsAsync();

        Assert.False(report.YtDlp.IsAvailable);
        Assert.False(report.Ffmpeg.IsAvailable);
        Assert.False(report.SpotDl.IsAvailable);
        Assert.Equal(0, handler.Requests);
        Assert.Empty(Directory.EnumerateFileSystemEntries(options.ToolsDirectory));
    }

    [Fact]
    public async Task Tools_installed_in_the_system_without_exe_extensions_are_found_on_path()
    {
        var bin = Path.Combine(_root, "usr-bin");
        Directory.CreateDirectory(bin);
        foreach (var name in new[] { "yt-dlp", "ffmpeg", "spotdl" })
        {
            File.WriteAllText(Path.Combine(bin, name), "#!/bin/sh");
        }

        var handler = new CountingHandler();
        var options = new ToolBootstrapperOptions
        {
            ToolsDirectory = Path.Combine(_root, "tools"),
            PathDirectories = [bin],
            DownloadMissingBinaries = false,
            SpotDlStandaloneDownload = false
        };

        var report = await new ToolBootstrapper(new HttpClient(handler), options, new VersionRunner()).EnsureToolsAsync();

        Assert.All([report.YtDlp, report.Ffmpeg, report.SpotDl], tool =>
        {
            Assert.True(tool.IsAvailable, tool.Name);
            Assert.Equal(ToolSource.SystemPath, tool.Source);
            Assert.Equal(bin, Path.GetDirectoryName(tool.ExecutablePath));
        });
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public void The_data_folder_holds_settings_downloads_and_tools_and_the_config_folder_variable_still_wins()
    {
        var data = Path.Combine(_root, "data");
        var env = Env((ServerPaths.DataDirectoryEnvVar, data));

        Assert.Equal(data, ServerPaths.GetConfigDirectory(environment: env));
        Assert.Equal(Path.Combine(data, "downloads"), ServerPaths.ResolveDefaultWorkDirectory(_root, isWritable: _ => true, dataDirectory: data));
        Assert.Equal(Path.Combine(data, "tools"), ServerPaths.ResolveDefaultToolsDirectory(_root, isWritable: _ => false, dataDirectory: data));

        var config = Path.Combine(_root, "config");
        Assert.Equal(config, ServerPaths.GetConfigDirectory(environment: Env((ServerPaths.DataDirectoryEnvVar, data), (ServerPaths.ConfigDirectoryEnvVar, config))));
    }

    [Fact]
    public void Without_the_variables_the_windows_paths_stay_as_before()
    {
        var env = Env();
        var localAppData = Path.Combine(_root, "localappdata");

        Assert.Null(ServerPaths.GetDataDirectory(env));
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ServerPaths.AppFolderName),
            ServerPaths.GetConfigDirectory(environment: env));
        Assert.Equal(Path.Combine(_root, "downloads"), ServerPaths.ResolveDefaultWorkDirectory(_root, localAppData, _ => true));
        Assert.Equal(
            Path.Combine(localAppData, ServerPaths.AppFolderName, "tools"),
            ServerPaths.ResolveDefaultToolsDirectory(_root, localAppData, _ => false));
        Assert.Empty(ServerPaths.GetEnvironmentOverrides(env));
        Assert.Null(ServerPaths.GetUrlsOverride(env));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("70000")]
    [InlineData("abc")]
    [InlineData("-5")]
    public void A_wrong_port_in_the_environment_stops_the_start_with_a_clear_message(string port)
    {
        var error = Assert.Throws<InvalidOperationException>(() => ServerPaths.GetEnvironmentOverrides(Env((ServerPaths.PortEnvVar, port))));
        Assert.Contains(ServerPaths.PortEnvVar, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_server_built_with_the_variables_uses_the_data_folder_port_and_addresses()
    {
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(
            Path.Combine(data, ServerPaths.LocalSettingsFileName),
            """{ "Server": { "ApiKey": "DATA-DIR-KEY", "Port": 5222 } }""");
        var exe = Path.Combine(_root, "app");
        Directory.CreateDirectory(exe);

        await using var app = BuildApp(exe, Env((ServerPaths.DataDirectoryEnvVar, data), (ServerPaths.PortEnvVar, "8099")));

        Assert.Equal("DATA-DIR-KEY", app.Services.GetRequiredService<IOptions<ServerOptions>>().Value.ApiKey);
        Assert.Equal(8099, app.Services.GetRequiredService<IOptions<ServerOptions>>().Value.Port);
        Assert.Equal(Path.Combine(data, "downloads"), app.Services.GetRequiredService<IOptions<ServerOptions>>().Value.WorkDirectory);
        Assert.Equal(Path.Combine(data, "tools"), app.Services.GetRequiredService<IOptions<ToolBootstrapperOptions>>().Value.ToolsDirectory);

        await using var withUrls = BuildApp(exe, Env((ServerPaths.DataDirectoryEnvVar, data), (ServerPaths.UrlsEnvVar, "http://0.0.0.0:8100")));
        Assert.Equal("http://0.0.0.0:8100", withUrls.Configuration[WebHostDefaults.ServerUrlsKey]);
    }

    private static WebApplication BuildApp(string exe, Func<string, string?> environment) =>
        Program.BuildApp(
            [],
            new WebApplicationOptions { ContentRootPath = exe },
            builder => builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Server:Discovery:Enabled"] = "false",
                ["Tools:SearchPath"] = "false",
                ["Tools:DownloadMissingOnStartup"] = "false",
                ["Tools:SpotDlStandaloneDownload"] = "false",
                ["Tools:AutoUpdate:Enabled"] = "false"
            }),
            exeDirectory: exe,
            isDirectoryWritable: _ => true,
            environment: environment);

    private static Func<string, string?> Env(params (string Name, string Value)[] values)
    {
        var map = values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);
        return name => map.GetValueOrDefault(name);
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }

    private sealed class VersionRunner : IToolProcessRunner
    {
        public Task<ToolProcessOutput> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ToolProcessOutput(0, Path.GetFileName(fileName) == "ffmpeg" ? "ffmpeg version 6.1\n" : "2026.11.17\n", string.Empty));
    }
}
