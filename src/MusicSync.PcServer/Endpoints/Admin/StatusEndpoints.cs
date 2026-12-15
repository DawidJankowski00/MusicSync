using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Endpoints.Health;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;
using MusicSync.Shared;
using static MusicSync.PcServer.Endpoints.Admin.LoginEndpoints;

namespace MusicSync.PcServer.Endpoints.Admin;

/// <summary>
/// <c>/admin/status</c>: server version, the tools and their versions, Spotify Direct, the last and next tools
/// update, running and waiting downloads, and whether saved settings wait for a restart. Read-only.
/// </summary>
public static class StatusEndpoints
{
    public const string Path = AdminAuth.PathPrefix + "/status";

    internal static async Task<IResult> ShowAsync(
        HttpContext context,
        ToolBootstrapper tools,
        IOptions<ServerOptions> serverOptions,
        SpotifyDirectAvailability spotifyDirectAvailability,
        ToolUpdateService updates,
        JobStateStore jobs,
        AdminSettingsContext settings,
        IOptions<ToolAutoUpdateOptions> autoUpdate,
        IAntiforgery antiforgery)
    {
        if (await AdminAuth.AuthenticateOwnerAsync(context) is null)
        {
            return Results.Redirect(AdminAuth.PathPrefix);
        }

        // One check with the same time limit as /api/health: a hung tool must not hang the page.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(serverOptions.Value.EngineProbeTimeoutSeconds));
        ToolBootstrapReport? report;
        try
        {
            report = await tools.DetectAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            report = null;
        }

        var toolLines = report is null
            ? $"<li>{E(AdminSettingsTexts.Get("ToolsTimeout"))}</li>"
            : string.Concat(new[] { report.SpotDl, report.YtDlp, report.Ffmpeg }.Select(tool =>
            $"<li>{E(tool.IsAvailable
                ? AdminSettingsTexts.Format("ToolAvailable", tool.Name, FirstLine(tool.Version) ?? AdminSettingsTexts.Get("ToolUnknownVersion"))
                : AdminSettingsTexts.Format("ToolMissing", tool.Name))}</li>"));
        var spotifyDirect = AdminSettingsTexts.Format(
            "SpotifyDirect", AdminSettingsTexts.Get(spotifyDirectAvailability.IsAvailable() ? "Available" : "Unavailable"));

        var all = jobs.ListAll();
        var running = all.Where(j => j.Status == JobStatus.Running).ToList();
        var queued = all.Where(j => j.Status == JobStatus.Queued).ToList();
        var jobLines = string.Concat(running.Concat(queued).Select(job =>
        {
            jobs.TryGetRequest(job.JobId, out var request, out _);
            return $"<li>{E(AdminSettingsTexts.Format(
                "JobLine",
                request?.Url ?? job.JobId.ToString(),
                AdminSettingsTexts.Get(job.Status == JobStatus.Running ? "StatusRunning" : "StatusQueued"),
                job.ReadyFiles,
                job.TotalFiles))}</li>";
        }));

        var body = $"""
            <p><a href="{AdminAuth.PathPrefix}">{E(AdminSettingsTexts.Get("BackLink"))}</a></p>
            <h1>{E(AdminSettingsTexts.Get("StatusTitle"))}</h1>
            <p>{E(AdminSettingsTexts.Format("Version", ServerVersionInfo.Current, RuntimeInformation.OSDescription))}</p>
            {(RestartPending(settings, autoUpdate.Value) ? $"<p role=\"status\"><strong>{E(AdminSettingsTexts.Get("RestartPending"))}</strong></p>" : string.Empty)}
            <h2>{E(AdminSettingsTexts.Get("ToolsTitle"))}</h2>
            <ul>{toolLines}<li>{E(spotifyDirect)}</li></ul>
            {ToolsUpdate(updates.GetStatus(), autoUpdate.Value)}
            <h2>{E(AdminSettingsTexts.Get("JobsTitle"))}</h2>
            <p>{E(AdminSettingsTexts.Format("JobsSummary", running.Count, queued.Count, all.Count - running.Count - queued.Count))}</p>
            {(jobLines.Length == 0 ? $"<p>{E(AdminSettingsTexts.Get("JobsNone"))}</p>" : $"<ul>{jobLines}</ul>")}
            """;
        return Page(context, antiforgery, body, StatusCodes.Status200OK);
    }

    /// <summary>True when the settings file differs from what the running server started with.</summary>
    internal static bool RestartPending(AdminSettingsContext settings, ToolAutoUpdateOptions runningAutoUpdate)
    {
        try
        {
            var saved = settings.Store.Load();
            var portDiffers = AdminSettingsContext.PortEnvironmentVariable() is null && saved.Port != settings.RunningPort;
            var autoUpdateDiffers = OperatingSystem.IsWindows()
                && (settings.Store.LoadToolsAutoUpdate() ?? runningAutoUpdate.Enabled) != runningAutoUpdate.Enabled;
            return portDiffers || saved.Discovery.Enabled != settings.RunningDiscovery || autoUpdateDiffers;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static string ToolsUpdate(ToolUpdateStatus status, ToolAutoUpdateOptions options)
    {
        var last = status.State == ToolUpdateState.Running
            ? AdminSettingsTexts.Get("UpdateRunning")
            : status.CompletedAtUtc is { } completed
                ? AdminSettingsTexts.Format("ToolsUpdateLast", When(completed), AdminSettingsTexts.Get(status.Succeeded == true ? "UpdateOk" : "UpdateFailed"))
                : AdminSettingsTexts.Get("ToolsUpdateNever");
        var next = options.Enabled && status.NextAutomaticRunAtUtc is { } nextRun
            ? AdminSettingsTexts.Format("ToolsUpdateNext", When(nextRun))
            : AdminSettingsTexts.Get("ToolsUpdateOff");
        return $"<p>{E(last)}<br>{E(next)}</p>";
    }

    private static string? FirstLine(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Split('\n', 2)[0].Trim();

    private static string When(DateTimeOffset time) => time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}
