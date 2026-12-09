using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Configuration;
using MusicSync.PcServer.Tests.Auth;

namespace MusicSync.PcServer.Tests.Configuration;

public sealed class LocalSettingsPrecedenceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "musicsync-pc-precedence-" + Guid.NewGuid().ToString("N"));

    private readonly string _contentRoot;
    private readonly string _exeDir;
    private readonly string _userConfigDir;
    private readonly string _localAppDataDir;

    public LocalSettingsPrecedenceTests()
    {
        _contentRoot = Path.Combine(_tempRoot, "content");
        _exeDir = Path.Combine(_tempRoot, "exe");
        _userConfigDir = Path.Combine(_tempRoot, "appdata", "MusicSync");
        _localAppDataDir = Path.Combine(_tempRoot, "localappdata");

        Directory.CreateDirectory(_contentRoot);
        Directory.CreateDirectory(_exeDir);
        Directory.CreateDirectory(_userConfigDir);
        Directory.CreateDirectory(_localAppDataDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void User_appdata_settings_are_loaded_when_local_file_is_absent()
    {
        WriteJson(_userConfigDir, LocalSettingsConfiguration.LocalSettingsFileName,
            """{"Server":{"ApiKey":"from-appdata","Port":5555}}""");

        var options = BuildServerOptions(includeExeDir: false);

        Assert.Equal("from-appdata", options.ApiKey);
        Assert.Equal(5555, options.Port);
    }

    [Fact]
    public void Local_file_overrides_user_appdata_while_preserving_unset_keys_from_appdata()
    {
        WriteJson(_userConfigDir, LocalSettingsConfiguration.LocalSettingsFileName,
            """{"Server":{"ApiKey":"from-appdata","Port":5555,"EngineProbeTimeoutSeconds":15}}""");
        WriteJson(_contentRoot, LocalSettingsConfiguration.LocalSettingsFileName,
            """{"Server":{"ApiKey":"from-local"}}""");

        var options = BuildServerOptions(includeExeDir: false);

        Assert.Equal("from-local", options.ApiKey);
        Assert.Equal(5555, options.Port);
        Assert.Equal(15, options.EngineProbeTimeoutSeconds);
    }

    [Fact]
    public void Exe_directory_file_overrides_user_appdata_and_content_root_overrides_exe_directory()
    {
        WriteJson(_userConfigDir, LocalSettingsConfiguration.LocalSettingsFileName,
            """{"Server":{"ApiKey":"from-appdata","Port":5100,"EngineProbeTimeoutSeconds":12}}""");
        WriteJson(_exeDir, LocalSettingsConfiguration.LocalSettingsFileName,
            """{"Server":{"ApiKey":"from-exe","Port":5200}}""");
        WriteJson(_contentRoot, LocalSettingsConfiguration.LocalSettingsFileName,
            """{"Server":{"ApiKey":"from-cwd"}}""");

        var options = BuildServerOptions(includeExeDir: true);

        Assert.Equal("from-cwd", options.ApiKey);
        Assert.Equal(5200, options.Port);
        Assert.Equal(12, options.EngineProbeTimeoutSeconds);
    }

    [Fact]
    public void Default_work_directory_falls_back_to_local_appdata_only_when_exe_directory_is_not_writable()
    {
        var readOnlyResolved = ServerPaths.ResolveDefaultWorkDirectory(
            @"C:\Program Files\MusicSync",
            _localAppDataDir,
            isWritable: _ => false);

        Assert.Equal(Path.Combine(_localAppDataDir, "MusicSync", "downloads"), readOnlyResolved);

        var writableResolved = ServerPaths.ResolveDefaultWorkDirectory(
            _exeDir,
            _localAppDataDir,
            isWritable: _ => true);

        Assert.Equal(Path.Combine(_exeDir, "downloads"), writableResolved);
    }

    [Fact]
    public async Task Server_started_from_empty_directory_with_only_user_config_file_answers_health_and_enforces_api_key()
    {
        var emptyWorkingDir = Path.Combine(_tempRoot, "empty-cwd");
        Directory.CreateDirectory(emptyWorkingDir);

        var generatedKey = ApiKeyGenerator.Generate();
        new ServerSettingsStore(ServerPaths.GetUserSettingsFilePath(_userConfigDir))
            .Save(new ServerSettings(generatedKey, Port: 5444));

        await using var app = Program.BuildApp(
            [],
            new WebApplicationOptions { ContentRootPath = emptyWorkingDir },
            builder =>
            {
                builder.WebHost.UseTestServer();
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Tools:SearchPath"] = "false",
                    ["Tools:DownloadMissingOnStartup"] = "false",
                    ["Tools:SpotDlStandaloneDownload"] = "false",
                    ["Tools:ToolsDirectory"] = Path.Combine(_tempRoot, "tools")
                });
            },
            userConfigDirectory: _userConfigDir,
            exeDirectory: emptyWorkingDir,
            localAppDataDirectory: _localAppDataDir);

        await app.StartAsync();
        try
        {
            var serverOpts = app.Services.GetRequiredService<IOptions<ServerOptions>>().Value;
            Assert.Equal(generatedKey, serverOpts.ApiKey);
            Assert.Equal(5444, serverOpts.Port);
            Assert.Equal(Path.Combine(emptyWorkingDir, "downloads"), serverOpts.WorkDirectory);

            using var client = app.GetTestClient();

            using var health = await client.GetAsync("/api/health");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);

            using var unauthorized = await client.GetAsync("/api/jobs/nonexistent");
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

            using var authorizedReq = new HttpRequestMessage(HttpMethod.Get, "/api/jobs/nonexistent");
            authorizedReq.Headers.Add("X-Api-Key", generatedKey);
            using var authorized = await client.SendAsync(authorizedReq);
            Assert.Equal(HttpStatusCode.NotFound, authorized.StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Test_assembly_isolates_default_user_config_directory_to_temp_and_never_reads_real_appdata()
    {
        var realAppData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            ServerPaths.AppFolderName);
        var resolved = ServerPaths.GetConfigDirectory();

        Assert.Equal(TestUserConfigIsolation.IsolatedDirectory, resolved);
        Assert.NotEqual(realAppData, resolved, StringComparer.OrdinalIgnoreCase);
        Assert.StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
            Path.GetFullPath(resolved),
            StringComparison.OrdinalIgnoreCase);

        using var factory = new MusicSyncServerFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void FindLocalOverrideSettingsFile_detects_higher_priority_local_file_or_returns_null()
    {
        WriteJson(_userConfigDir, LocalSettingsConfiguration.LocalSettingsFileName, """{"Server":{"ApiKey":"appdata"}}""");
        Assert.Null(ServerPaths.FindLocalOverrideSettingsFile(_contentRoot, _exeDir));

        WriteJson(_exeDir, LocalSettingsConfiguration.LocalSettingsFileName, """{"Server":{"ApiKey":"exe"}}""");
        Assert.Equal(
            Path.GetFullPath(Path.Combine(_exeDir, LocalSettingsConfiguration.LocalSettingsFileName)),
            ServerPaths.FindLocalOverrideSettingsFile(_contentRoot, _exeDir));

        WriteJson(_contentRoot, LocalSettingsConfiguration.LocalSettingsFileName, """{"Server":{"ApiKey":"cwd"}}""");
        Assert.Equal(
            Path.GetFullPath(Path.Combine(_contentRoot, LocalSettingsConfiguration.LocalSettingsFileName)),
            ServerPaths.FindLocalOverrideSettingsFile(_contentRoot, _exeDir));
    }

    private ServerOptions BuildServerOptions(bool includeExeDir)
    {
        var config = new ConfigurationBuilder()
            .SetBasePath(_contentRoot)
            .AddJsonFile("appsettings.json", optional: true)
            .AddLocalMusicSyncSettings(null, _userConfigDir, includeExeDir ? _exeDir : null)
            .Build();

        return config.GetSection(ServerOptions.SectionName).Get<ServerOptions>() ?? new ServerOptions();
    }

    private static void WriteJson(string directory, string fileName, string content)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, fileName), content);
    }
}
