using MusicSync.PcServer.Resources;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Endpoints;

/// <summary>
/// Endpoint that reads the current contents of a Spotify playlist (for live playlist updates on the phone).
/// </summary>
public static class PlaylistsEndpoints
{
    /// <summary>After how many seconds the phone should ask again while the read is running.</summary>
    public const int RetryAfterSeconds = 5;

    public static IEndpointRouteBuilder MapPlaylistsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // A read usually takes longer than the phone's request timeout, so:
        //   202 Accepted + Retry-After — read in progress (the first call starts it), ask again,
        //   200 OK + PlaylistSnapshotResponse — contents ready (remembered for a few minutes),
        //   502 Bad Gateway — spotDL/Spotify did not return the contents (e.g. a private playlist), with a readable reason.
        endpoints.MapGet("/api/playlists/snapshot", (string? url, PlaylistSnapshotService snapshots, HttpContext context) =>
        {
            var canonicalUrl = PlaylistSnapshotParser.TryGetCanonicalPlaylistUrl(url);
            if (canonicalUrl is null)
            {
                return Results.BadRequest(new
                {
                    error = ServerMessages.PlaylistUrlRequired
                });
            }

            var result = snapshots.GetOrStart(canonicalUrl);
            switch (result.State)
            {
                case PlaylistSnapshotState.Ready:
                    return Results.Ok(result.Snapshot);
                case PlaylistSnapshotState.Failed:
                    return Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status502BadGateway);
                default:
                    context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return Results.Accepted(
                        "/api/playlists/snapshot?url=" + Uri.EscapeDataString(canonicalUrl),
                        new { state = "running", message = ServerMessages.PlaylistReading });
            }
        });

        return endpoints;
    }
}
