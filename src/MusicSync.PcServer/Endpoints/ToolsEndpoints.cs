using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Endpoints;

/// <summary>
/// REST endpoints for updating the CLI tools (yt-dlp and spotDL) on the PC in the background.
/// </summary>
public static class ToolsEndpoints
{
    public static IEndpointRouteBuilder MapToolsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // The request goes to a BackgroundService without passing on the HTTP request's CancellationToken.
        endpoints.MapPost("/api/tools/update", (ToolUpdateService updateService) =>
        {
            var status = updateService.StartOrGetCurrent();
            return status.ManagedOutside == true
                ? Results.Ok(status)
                : Results.Accepted("/api/tools/update/status", status);
        });

        endpoints.MapGet("/api/tools/update/status", (ToolUpdateService updateService) =>
            Results.Ok(updateService.GetStatus()));

        return endpoints;
    }
}
