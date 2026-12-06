using System.Net;
using Microsoft.AspNetCore.Hosting;
using MusicSync.PcServer.Auth;

namespace MusicSync.PcServer.Tests.Auth;

/// <summary>X-Api-Key przez prawdziwy potok HTTP (WebApplicationFactory).</summary>
public sealed class ApiKeyIntegrationTests
{
    [Fact]
    public async Task Request_without_api_key_returns_401()
    {
        using var factory = new MusicSyncServerFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/jobs");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Request_with_wrong_api_key_returns_401()
    {
        using var factory = new MusicSyncServerFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/jobs");
        request.Headers.Add("X-Api-Key", MusicSyncServerFactory.TestApiKey + "-wrong");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Request_with_valid_api_key_passes_the_middleware()
    {
        using var factory = new MusicSyncServerFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/jobs");
        request.Headers.Add("X-Api-Key", MusicSyncServerFactory.TestApiKey);

        using var response = await client.SendAsync(request);

        // POST /api/jobs został już podpięty w MS-06, więc GET /api/jobs przechodzi middleware i trafia do routingu (405).
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Server_refuses_to_start_when_api_key_is_not_configured(string apiKey)
    {
        var exception = await MusicSyncServerFactory.AssertRejectedOnStartupAsync(
            new Dictionary<string, string?> { ["Server:ApiKey"] = apiKey });

        Assert.Contains(ServerOptions.MissingApiKeyMessage, exception.Message);
    }

    [Fact]
    public async Task Api_key_can_come_from_appsettings_Local_json()
    {
        var contentRoot = Path.Combine(
            Path.GetTempPath(),
            "musicsync-local-settings-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(contentRoot);

        try
        {
            File.WriteAllText(Path.Combine(contentRoot, "appsettings.json"), "{}");
            File.WriteAllText(
                Path.Combine(contentRoot, "appsettings.Local.json"),
                """{"Server":{"ApiKey":"key-from-local-file"}}""");

            using var factory = new MusicSyncServerFactory(apiKey: null)
                .WithWebHostBuilder(builder => builder.UseContentRoot(contentRoot));
            using var client = factory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/jobs");
            request.Headers.Add("X-Api-Key", "key-from-local-file");

            using var response = await client.SendAsync(request);

            // Klucz z pliku lokalnego przeszedł middleware (POST /api/jobs istnieje, więc GET zwraca 405 MethodNotAllowed).
            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        }
        finally
        {
            Directory.Delete(contentRoot, recursive: true);
        }
    }
}
