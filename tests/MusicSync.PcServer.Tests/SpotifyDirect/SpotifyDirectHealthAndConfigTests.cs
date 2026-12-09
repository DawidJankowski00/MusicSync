using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Providers;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.SpotifyDirect;

/// <summary>
/// Testy wykrywania konfiguracji Spotify Direct oraz raportowania <c>spotifyDirectAvailable</c> w <c>GET /api/health</c>.
/// </summary>
public sealed class SpotifyDirectHealthAndConfigTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        "musicsync-spotifydirect-health-" + Guid.NewGuid().ToString("N"));

    public SpotifyDirectHealthAndConfigTests()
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
    public void Availability_is_false_when_unconfigured()
    {
        var availability = new SpotifyDirectAvailability(new SpotifyDirectOptions
        {
            SearchPath = false
        });

        Assert.False(availability.IsAvailable());
    }

    [Fact]
    public void Availability_is_false_when_executable_missing_or_credentials_missing_or_empty()
    {
        var existingExe = Path.Combine(_tempDirectory, "zotify.exe");
        var missingExe = Path.Combine(_tempDirectory, "missing-zotify.exe");
        var emptyCredentials = Path.Combine(_tempDirectory, "empty-credentials.json");
        var whitespaceCredentials = Path.Combine(_tempDirectory, "whitespace-credentials.json");
        var validCredentials = Path.Combine(_tempDirectory, "credentials.json");
        var missingCredentials = Path.Combine(_tempDirectory, "missing-credentials.json");

        File.WriteAllText(existingExe, "exe");
        File.WriteAllText(emptyCredentials, string.Empty);
        File.WriteAllText(whitespaceCredentials, "   \r\n  ");
        File.WriteAllText(validCredentials, """{"username":"user"}""");

        Assert.False(new SpotifyDirectAvailability(new SpotifyDirectOptions
        {
            ExecutablePath = missingExe,
            CredentialsPath = validCredentials,
            SearchPath = false
        }).IsAvailable());

        Assert.False(new SpotifyDirectAvailability(new SpotifyDirectOptions
        {
            ExecutablePath = existingExe,
            CredentialsPath = missingCredentials,
            SearchPath = false
        }).IsAvailable());

        Assert.False(new SpotifyDirectAvailability(new SpotifyDirectOptions
        {
            ExecutablePath = existingExe,
            CredentialsPath = emptyCredentials,
            SearchPath = false
        }).IsAvailable());

        Assert.False(new SpotifyDirectAvailability(new SpotifyDirectOptions
        {
            ExecutablePath = existingExe,
            CredentialsPath = whitespaceCredentials,
            SearchPath = false
        }).IsAvailable());
    }

    [Fact]
    public void Availability_is_true_when_executable_and_non_empty_credentials_exist()
    {
        var exeDir = Path.Combine(_tempDirectory, "bin");
        Directory.CreateDirectory(exeDir);
        var exePath = Path.Combine(exeDir, OperatingSystem.IsWindows() ? "zotify.exe" : "zotify");
        var credentialsPath = Path.Combine(_tempDirectory, "credentials.json");
        File.WriteAllText(exePath, "exe");
        File.WriteAllText(credentialsPath, """{"username":"user"}""");

        var byCommandName = new SpotifyDirectAvailability(new SpotifyDirectOptions
        {
            ExecutablePath = "zotify",
            CredentialsPath = credentialsPath,
            SearchPath = true,
            PathDirectories = [exeDir]
        });

        Assert.True(byCommandName.IsAvailable());
        Assert.True(byCommandName.TryResolveExecutable(out var resolved));
        Assert.Equal(exePath, resolved, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Health_endpoint_reports_spotifyDirectAvailable_false_when_unconfigured()
    {
        var localSettingsPath = Path.Combine(_tempDirectory, "appsettings.unconfigured.json");
        await File.WriteAllTextAsync(
            localSettingsPath,
            JsonSerializer.Serialize(new
            {
                Server = new
                {
                    ApiKey = "test-key",
                    WorkDirectory = Path.Combine(_tempDirectory, "downloads")
                },
                Tools = new
                {
                    ToolsDirectory = Path.Combine(_tempDirectory, "empty-tools"),
                    SearchPath = false
                },
                SpotifyDirect = new
                {
                    ExecutablePath = string.Empty,
                    CredentialsPath = string.Empty,
                    SearchPath = false
                }
            }));

        using var factory = new RealProbeServerFactory(localSettingsPath);
        using var client = factory.CreateClient();

        var json = await client.GetStringAsync("/api/health");
        var health = JsonSerializer.Deserialize<HealthResponse>(json, MusicSyncJson.Options);

        Assert.NotNull(health);
        Assert.False(health.SpotDlAvailable);
        Assert.False(health.SpotifyDirectAvailable);
    }

    [Fact]
    public async Task Health_endpoint_reports_spotifyDirectAvailable_true_when_configured_via_local_settings_file()
    {
        var exePath = Path.Combine(_tempDirectory, "zotify-cli.exe");
        var credentialsPath = Path.Combine(_tempDirectory, "credentials.json");
        await File.WriteAllTextAsync(exePath, "fake-cli");
        await File.WriteAllTextAsync(credentialsPath, """{"username":"demo"}""");

        var localSettingsPath = Path.Combine(_tempDirectory, "appsettings.configured.json");
        await File.WriteAllTextAsync(
            localSettingsPath,
            JsonSerializer.Serialize(new
            {
                Server = new
                {
                    ApiKey = "test-key",
                    WorkDirectory = Path.Combine(_tempDirectory, "downloads")
                },
                Tools = new
                {
                    ToolsDirectory = Path.Combine(_tempDirectory, "empty-tools"),
                    SearchPath = false
                },
                SpotifyDirect = new
                {
                    ExecutablePath = exePath,
                    CredentialsPath = credentialsPath,
                    Arguments = new[] { "--credentials-location", "{credentialsPath}", "{url}" },
                    MinDelaySeconds = 3.0,
                    MaxDelaySeconds = 8.0,
                    SearchPath = false
                }
            }));

        using var factory = new RealProbeServerFactory(localSettingsPath);
        using var client = factory.CreateClient();

        var json = await client.GetStringAsync("/api/health");
        var health = JsonSerializer.Deserialize<HealthResponse>(json, MusicSyncJson.Options);

        Assert.NotNull(health);
        Assert.True(health.SpotifyDirectAvailable);
    }

    [Fact]
    public async Task Health_endpoint_reports_spotifyDirectAvailable_false_when_credentials_file_is_missing()
    {
        var exePath = Path.Combine(_tempDirectory, "zotify-cli.exe");
        await File.WriteAllTextAsync(exePath, "fake-cli");

        var localSettingsPath = Path.Combine(_tempDirectory, "appsettings.nocreds.json");
        await File.WriteAllTextAsync(
            localSettingsPath,
            JsonSerializer.Serialize(new
            {
                Server = new
                {
                    ApiKey = "test-key",
                    WorkDirectory = Path.Combine(_tempDirectory, "downloads")
                },
                Tools = new
                {
                    ToolsDirectory = Path.Combine(_tempDirectory, "empty-tools"),
                    SearchPath = false
                },
                SpotifyDirect = new
                {
                    ExecutablePath = exePath,
                    CredentialsPath = Path.Combine(_tempDirectory, "missing-credentials.json"),
                    SearchPath = false
                }
            }));

        using var factory = new RealProbeServerFactory(localSettingsPath);
        using var client = factory.CreateClient();

        var json = await client.GetStringAsync("/api/health");
        var health = JsonSerializer.Deserialize<HealthResponse>(json, MusicSyncJson.Options);

        Assert.NotNull(health);
        Assert.False(health.SpotifyDirectAvailable);
    }

    private sealed class RealProbeServerFactory(string localSettingsPath) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddLocalMusicSyncSettings(localSettingsPath);
                // Test nie może pobierać prawdziwych narzędzi z GitHuba do katalogu testów.
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Tools:DownloadMissingOnStartup"] = "false",
                    ["Tools:SpotDlStandaloneDownload"] = "false"
                });
            });
        }
    }
}
