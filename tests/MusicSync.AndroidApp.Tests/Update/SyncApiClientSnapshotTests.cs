using System.Net;
using System.Text;
using MusicSync.AndroidApp.Services;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests.Update;

/// <summary>GET /api/playlists/snapshot i zlecenie z trackIds przez prawdziwy <see cref="SyncApiClient"/> na udawanym HTTP.</summary>
public sealed class SyncApiClientSnapshotTests
{
    private const string PlaylistUrl = "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M";

    [Fact]
    public async Task Ready_snapshot_is_returned_and_the_url_and_key_are_sent()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK,
            """{"url":"https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M","name":"Hits","tracks":[{"trackId":"4uLU6hMCjMI75M1A2tKUQC","title":"Song","artists":["A","B"],"album":"Al","durationSeconds":201}]}"""));
        var client = CreateClient(handler);

        var poll = await client.GetPlaylistSnapshotAsync(PlaylistUrl + "?si=x&y=1");

        Assert.True(poll.IsReady);
        Assert.Equal("Hits", poll.Snapshot!.Name);
        var track = Assert.Single(poll.Snapshot.Tracks);
        Assert.Equal(("4uLU6hMCjMI75M1A2tKUQC", 201), (track.TrackId, track.DurationSeconds));
        Assert.Equal(["A", "B"], track.Artists);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/api/playlists/snapshot", request.RequestUri!.AbsolutePath);
        Assert.Equal("?url=" + Uri.EscapeDataString(PlaylistUrl + "?si=x&y=1"), request.RequestUri.Query);
        Assert.Equal("secret", Assert.Single(request.Headers.GetValues(SyncApiClient.ApiKeyHeaderName)));
    }

    [Theory]
    [InlineData("7", 7)]
    [InlineData("0", 1)]
    [InlineData("600", 60)]
    [InlineData(null, 5)]
    public async Task Accepted_means_still_reading_and_Retry_After_is_kept_within_limits(string? retryAfter, int expectedSeconds)
    {
        var handler = new StubHandler(_ =>
        {
            var response = Json(HttpStatusCode.Accepted, """{"state":"running","message":"..."}""");
            if (retryAfter is not null)
            {
                response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
            }

            return response;
        });

        var poll = await CreateClient(handler).GetPlaylistSnapshotAsync(PlaylistUrl);

        Assert.False(poll.IsReady);
        Assert.Null(poll.Snapshot);
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), poll.RetryAfter);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task Error_response_carries_the_reason_given_by_the_server(HttpStatusCode code)
    {
        var handler = new StubHandler(_ => Json(code, """{"error":"Playlista jest prywatna."}"""));

        var ex = await Assert.ThrowsAsync<SyncApiException>(() => CreateClient(handler).GetPlaylistSnapshotAsync(PlaylistUrl));

        Assert.Equal(SyncApiErrorKind.ServerError, ex.Kind);
        Assert.Equal(code, ex.StatusCode);
        Assert.Equal("Playlista jest prywatna.", ex.Message);
    }

    [Fact]
    public async Task Bad_gateway_without_json_falls_back_to_the_generic_message()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("upstream down") });

        var ex = await Assert.ThrowsAsync<SyncApiException>(() => CreateClient(handler).GetPlaylistSnapshotAsync(PlaylistUrl));

        Assert.Equal(SyncApiErrorKind.ServerError, ex.Kind);
        Assert.Contains("502", ex.Message, StringComparison.Ordinal);
        Assert.Contains("upstream down", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unauthorized_is_reported_as_such()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var ex = await Assert.ThrowsAsync<SyncApiException>(() => CreateClient(handler).GetPlaylistSnapshotAsync(PlaylistUrl));

        Assert.Equal(SyncApiErrorKind.Unauthorized, ex.Kind);
    }

    [Fact]
    public async Task Snapshot_without_tracks_is_an_invalid_response()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """{"url":"x","name":"n","tracks":null}"""));

        var ex = await Assert.ThrowsAsync<SyncApiException>(() => CreateClient(handler).GetPlaylistSnapshotAsync(PlaylistUrl));

        Assert.Equal(SyncApiErrorKind.InvalidResponse, ex.Kind);
    }

    [Fact]
    public async Task Job_for_selected_tracks_sends_trackIds_in_the_body()
    {
        string? body = null;
        var handler = new StubHandler(request =>
        {
            body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return Json(HttpStatusCode.Accepted, """{"jobId":"0f8fad5b-d9cb-469f-a165-70867728950e"}""");
        });

        var jobId = await CreateClient(handler).CreateJobAsync(
            new CreateJobRequest(PlaylistUrl, DownloadEngine.SpotDl, "mp3", null, ["4uLU6hMCjMI75M1A2tKUQC"]));

        Assert.Equal(Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), jobId);
        Assert.Contains("\"trackIds\":[\"4uLU6hMCjMI75M1A2tKUQC\"]", body, StringComparison.Ordinal);
        Assert.Contains("\"url\":\"" + PlaylistUrl + "\"", body, StringComparison.Ordinal);
    }

    private static SyncApiClient CreateClient(StubHandler handler)
    {
        var client = new SyncApiClient(new HttpClient(handler));
        client.Configure("http://192.168.1.10:5000", "secret");
        return client;
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }
}
