using System.Net;
using System.Text.Json;
using MusicSync.PcServer.Endpoints.Health;
using MusicSync.PcServer.Tests.Auth;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Health;

/// <summary>GET /api/health jest publiczny i odpowiada kontraktem JSON z MusicSync.Shared.</summary>
public sealed class HealthEndpointTests
{
    [Fact]
    public async Task Health_answers_without_api_key_using_camelCase_contract()
    {
        using var factory = new MusicSyncServerFactory(spotDlAvailable: true, spotifyDirectAvailable: false);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var propertyNames = root.EnumerateObject().Select(property => property.Name).ToArray();
        Assert.Equal(["serverVersion", "spotDlAvailable", "spotifyDirectAvailable"], propertyNames);
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("serverVersion").GetString()));
        Assert.True(root.GetProperty("spotDlAvailable").GetBoolean());
        Assert.False(root.GetProperty("spotifyDirectAvailable").GetBoolean());
    }

    [Fact]
    public async Task Health_response_can_be_read_with_the_shared_client_options()
    {
        using var factory = new MusicSyncServerFactory(spotDlAvailable: false, spotifyDirectAvailable: true);
        using var client = factory.CreateClient();

        var json = await client.GetStringAsync("/api/health");
        var health = JsonSerializer.Deserialize<HealthResponse>(json, MusicSyncJson.Options);

        Assert.NotNull(health);
        Assert.Equal(ServerVersionInfoVersion, health.ServerVersion);
        Assert.False(health.SpotDlAvailable);
        Assert.True(health.SpotifyDirectAvailable);
    }

    private static string ServerVersionInfoVersion => ServerVersionInfo.Current;
}
