using MusicSync.Shared;

namespace MusicSync.PcServer.Endpoints.Health;

/// <summary>Endpointy zdrowia serwera (publiczne, bez klucza API).</summary>
public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/health", async (IEngineAvailabilityProbe probe, CancellationToken cancellationToken) =>
        {
            var availability = await probe.GetAsync(cancellationToken);
            return Results.Ok(new HealthResponse(
                ServerVersionInfo.Current,
                availability.SpotDl,
                availability.SpotifyDirect));
        });

        return endpoints;
    }
}
