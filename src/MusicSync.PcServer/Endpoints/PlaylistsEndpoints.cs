using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Endpoints;

/// <summary>
/// Endpoint odczytu aktualnego składu playlisty Spotify (do aktualizacji żywych playlist na telefonie).
/// </summary>
public static class PlaylistsEndpoints
{
    /// <summary>Po ilu sekundach telefon powinien zapytać ponownie, gdy odczyt trwa.</summary>
    public const int RetryAfterSeconds = 5;

    public static IEndpointRouteBuilder MapPlaylistsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Odczyt trwa zwykle dłużej niż limit żądania w telefonie, więc:
        //   202 Accepted + Retry-After — odczyt w toku (pierwsze wywołanie go uruchamia), zapytaj ponownie,
        //   200 OK + PlaylistSnapshotResponse — gotowy skład (pamiętany przez kilka minut),
        //   502 Bad Gateway — spotDL/Spotify nie oddał składu (np. playlista prywatna), z czytelnym powodem.
        endpoints.MapGet("/api/playlists/snapshot", (string? url, PlaylistSnapshotService snapshots, HttpContext context) =>
        {
            var canonicalUrl = PlaylistSnapshotParser.TryGetCanonicalPlaylistUrl(url);
            if (canonicalUrl is null)
            {
                return Results.BadRequest(new
                {
                    error = "Parametr 'url' musi być adresem playlisty Spotify, np. https://open.spotify.com/playlist/{id}."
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
                        new { state = "running", message = "Odczytuję skład playlisty na PC, zapytaj ponownie za chwilę." });
            }
        });

        return endpoints;
    }
}
