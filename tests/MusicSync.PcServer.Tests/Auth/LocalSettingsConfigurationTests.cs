using Microsoft.Extensions.Configuration;
using MusicSync.PcServer.Auth;

namespace MusicSync.PcServer.Tests.Auth;

/// <summary>appsettings.Local.json jest opcjonalny i nadpisuje appsettings.json.</summary>
public sealed class LocalSettingsConfigurationTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        "musicsync-config-tests-" + Guid.NewGuid().ToString("N"));

    public LocalSettingsConfigurationTests()
    {
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void Local_settings_override_appsettings_and_bind_server_options()
    {
        WriteFile("appsettings.json", """{"Server":{"ApiKey":"from-appsettings","Port":5000}}""");
        WriteFile(LocalSettingsConfiguration.LocalSettingsFileName, """{"Server":{"ApiKey":"from-local","Port":6000}}""");

        var options = LoadServerOptions();

        Assert.Equal("from-local", options.ApiKey);
        Assert.Equal(6000, options.Port);
    }

    [Fact]
    public void Missing_local_settings_file_is_not_an_error()
    {
        WriteFile("appsettings.json", """{"Server":{"Port":5000}}""");

        var options = LoadServerOptions();

        Assert.Equal(string.Empty, options.ApiKey);
        Assert.Equal(5000, options.Port);
        Assert.False(string.IsNullOrWhiteSpace(options.WorkDirectory));
    }

    [Fact]
    public void Server_options_read_working_directory_and_engine_probe_timeout()
    {
        WriteFile(
            LocalSettingsConfiguration.LocalSettingsFileName,
            """{"Server":{"ApiKey":"key","WorkDirectory":"D:\\MusicSync\\jobs","EngineProbeTimeoutSeconds":3}}""");

        var options = LoadServerOptions();

        Assert.Equal("key", options.ApiKey);
        Assert.Equal(@"D:\MusicSync\jobs", options.WorkDirectory);
        Assert.Equal(3, options.EngineProbeTimeoutSeconds);
    }

    private ServerOptions LoadServerOptions()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(_tempDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddLocalMusicSyncSettings()
            .Build();

        return configuration.GetSection(ServerOptions.SectionName).Get<ServerOptions>() ?? new ServerOptions();
    }

    private void WriteFile(string name, string content) =>
        File.WriteAllText(Path.Combine(_tempDirectory, name), content);
}
