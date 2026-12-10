using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MusicSync.PcServer.Tests.Auth;
using MusicSync.PcServer.Tests.E2E;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Playlists;

public sealed class PlaylistsEndpointTests
{
    private const string SnapshotPath = "/api/playlists/snapshot?url=";

    [Fact]
    public async Task Snapshot_requires_api_key()
    {
        using var fake = new FakeSpotdl(FakeSpotdl.Mode.WriteFixture);
        await using var factory = CreateFactory(fake);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(SnapshotPath + Uri.EscapeDataString(SpotdlSaveFixtures.PlaylistUrl));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(fake.ReadArgs());
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://open.spotify.com/album/6XrnWzz8pX8GdbAyceGoQC")]
    [InlineData("https://example.com/playlist/6XrnWzz8pX8GdbAyceGoQC")]
    public async Task Snapshot_rejects_anything_but_a_spotify_playlist_link(string url)
    {
        using var fake = new FakeSpotdl(FakeSpotdl.Mode.WriteFixture);
        await using var factory = CreateFactory(fake);
        using var client = JobApi.CreateClient(factory);

        var response = await client.GetAsync(SnapshotPath + Uri.EscapeDataString(url));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Spotify playlist address", await ReadErrorAsync(response), StringComparison.Ordinal);
        Assert.Empty(fake.ReadArgs());
    }

    [Fact]
    public async Task Snapshot_answers_202_while_reading_then_200_with_tracks_in_playlist_order()
    {
        using var fake = new FakeSpotdl(FakeSpotdl.Mode.WriteFixture);
        await using var factory = CreateFactory(fake);
        using var client = JobApi.CreateClient(factory);
        // Link z parametrami śledzenia: serwer czyta playlistę pod adresem kanonicznym.
        var url = SnapshotPath + Uri.EscapeDataString(SpotdlSaveFixtures.PlaylistUrl + "?si=abc");

        var first = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), first.Headers.RetryAfter?.Delta);

        var response = await PollUntilSettledAsync(client, url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var snapshot = await response.Content.ReadFromJsonAsync<PlaylistSnapshotResponse>(MusicSyncJson.Options);
        Assert.NotNull(snapshot);
        Assert.Equal(SpotdlSaveFixtures.PlaylistUrl, snapshot.Url);
        Assert.Equal("Moja playlista nr 1", snapshot.Name);
        Assert.Equal(
            [SpotdlSaveFixtures.FirstId, SpotdlSaveFixtures.SecondId, SpotdlSaveFixtures.ThirdId],
            snapshot.Tracks.Select(t => t.TrackId));
        Assert.Equal(SpotdlSaveFixtures.PlaylistUrl, fake.ReadArgs()[1]);
    }

    [Fact]
    public async Task Snapshot_answers_502_with_readable_reason_when_spotify_refuses_the_playlist()
    {
        using var fake = new FakeSpotdl(FakeSpotdl.Mode.FailUnavailable);
        await using var factory = CreateFactory(fake);
        using var client = JobApi.CreateClient(factory);
        var url = SnapshotPath + Uri.EscapeDataString(SpotdlSaveFixtures.PlaylistUrl);

        var response = await PollUntilSettledAsync(client, url);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.StartsWith("Spotify does not share this playlist", await ReadErrorAsync(response), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Snapshot_failure_reason_is_in_the_language_of_the_phone_that_asked()
    {
        using var fake = new FakeSpotdl(FakeSpotdl.Mode.FailUnavailable);
        await using var factory = CreateFactory(fake);
        using var client = JobApi.CreateClient(factory);
        client.DefaultRequestHeaders.Add("Accept-Language", "pl-PL");
        var url = SnapshotPath + Uri.EscapeDataString(SpotdlSaveFixtures.PlaylistUrl);

        var response = await PollUntilSettledAsync(client, url);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.StartsWith("Spotify nie udostępnia tej playlisty", await ReadErrorAsync(response), StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> PollUntilSettledAsync(HttpClient client, string url)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (true)
        {
            var response = await client.GetAsync(url);
            if (response.StatusCode != HttpStatusCode.Accepted)
            {
                return response;
            }

            Assert.True(DateTime.UtcNow < deadline, "The playlist read did not end within 60 s");
            await Task.Delay(100);
        }
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("error").GetString()!;
    }

    private static MusicSyncServerFactory CreateFactory(FakeSpotdl fake)
    {
        var settings = fake.ServerSettings();
        settings["Server:WorkDirectory"] = Path.Combine(fake.Root, "downloads");
        return new MusicSyncServerFactory(extraSettings: settings);
    }
}
