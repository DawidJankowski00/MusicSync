using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MusicSync.PcServer.Endpoints.Health;

namespace MusicSync.PcServer.Tests.Auth;

/// <summary>
/// Serwer testowy: klucz API i ścieżki narzędzi w konfiguracji w pamięci, dostępność silników
/// podstawiona, żeby testy nie uruchamiały prawdziwych procesów z PATH właściciela.
/// </summary>
internal sealed class MusicSyncServerFactory : WebApplicationFactory<Program>
{
    public const string TestApiKey = "test-api-key-123";

    private readonly Dictionary<string, string?> _settings;
    private readonly bool _spotDlAvailable;
    private readonly bool _spotifyDirectAvailable;

    public MusicSyncServerFactory(
        string? apiKey = TestApiKey,
        bool spotDlAvailable = true,
        bool spotifyDirectAvailable = false,
        IDictionary<string, string?>? extraSettings = null)
    {
        _spotDlAvailable = spotDlAvailable;
        _spotifyDirectAvailable = spotifyDirectAvailable;

        _settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Server:SpotifyDirectConfigured"] = spotifyDirectAvailable ? "true" : "false",
            ["Tools:SearchPath"] = "false",
            ["Tools:ToolsDirectory"] = Path.Combine(
                Path.GetTempPath(),
                "musicsync-server-tests-" + Guid.NewGuid().ToString("N"))
        };

        if (apiKey is not null)
        {
            _settings["Server:ApiKey"] = apiKey;
        }

        if (extraSettings is not null)
        {
            foreach (var (key, value) in extraSettings)
            {
                _settings[key] = value;
            }
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(_settings));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEngineAvailabilityProbe>();
            services.AddSingleton<IEngineAvailabilityProbe>(
                new FakeEngineAvailabilityProbe(_spotDlAvailable, _spotifyDirectAvailable));
        });
    }

    private sealed class FakeEngineAvailabilityProbe(bool spotDl, bool spotifyDirect) : IEngineAvailabilityProbe
    {
        public Task<EngineAvailability> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new EngineAvailability(spotDl, spotifyDirect));
    }
}
