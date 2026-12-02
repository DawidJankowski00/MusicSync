using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Endpoints;

/// <summary>
/// Endpointy REST zdalnej aktualizacji narzędzi CLI (yt-dlp i spotDL) w tle na PC.
/// </summary>
public static class ToolsEndpoints
{
    public static IEndpointRouteBuilder MapToolsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Zlecenie trafia do BackgroundService bez przekazywania CancellationToken żądania HTTP.
        endpoints.MapPost("/api/tools/update", (ToolUpdateService updateService) =>
        {
            var status = updateService.StartOrGetCurrent();
            return Results.Accepted("/api/tools/update/status", status);
        });

        endpoints.MapGet("/api/tools/update/status", (ToolUpdateService updateService) =>
            Results.Ok(updateService.GetStatus()));

        return endpoints;
    }
}
