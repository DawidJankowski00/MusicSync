using MusicSync.PcServer.Tests.Auth;

namespace MusicSync.PcServer.Tests;

public class ServerStartupTests
{
    [Fact]
    public async Task Server_starts_and_answers_http_requests()
    {
        using var factory = new MusicSyncServerFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/");

        // Szkielet nie ma jeszcze endpointów pod /; ważne, że host wstaje i odpowiada bez błędu serwera.
        Assert.True((int)response.StatusCode < 500, $"Unexpected status {(int)response.StatusCode}");
    }
}
