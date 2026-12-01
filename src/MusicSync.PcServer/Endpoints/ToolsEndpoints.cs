using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Endpoints;

/// <summary>
/// Endpoint REST zdalnej aktualizacji narzędzi CLI (yt-dlp i spotDL) na PC.
/// </summary>
public static class ToolsEndpoints
{
    public static IEndpointRouteBuilder MapToolsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/tools/update", async (
            ToolBootstrapper bootstrapper,
            CancellationToken cancellationToken) =>
        {
            var report = await bootstrapper.UpdateToolsAsync(cancellationToken).ConfigureAwait(false);
            return Results.Ok(report);
        });

        return endpoints;
    }
}
