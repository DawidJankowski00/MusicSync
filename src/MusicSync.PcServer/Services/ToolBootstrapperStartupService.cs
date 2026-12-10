using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.PcServer.Localization;

namespace MusicSync.PcServer.Services;

/// <summary>
/// After the server starts, downloads the missing tools (yt-dlp, FFmpeg, spotDL) in the background, so a fresh install
/// works without installing anything by hand. It does not delay the start: <c>/api/health</c> answers at once,
/// and spotDL shows as available when the download ends. An error (e.g. no internet) goes to the log,
/// and the server keeps working.
/// </summary>
public sealed class ToolBootstrapperStartupService : BackgroundService
{
    private readonly ToolBootstrapper _bootstrapper;
    private readonly ToolBootstrapperOptions _options;
    private readonly ILogger<ToolBootstrapperStartupService> _logger;

    public ToolBootstrapperStartupService(
        ToolBootstrapper bootstrapper,
        ToolBootstrapperOptions options,
        ILogger<ToolBootstrapperStartupService>? logger = null)
    {
        _bootstrapper = bootstrapper ?? throw new ArgumentNullException(nameof(bootstrapper));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? NullLogger<ToolBootstrapperStartupService>.Instance;
    }

    /// <summary>Completes when the tools are prepared (or at once when it is turned off).</summary>
    public Task Completion => ExecuteTask ?? Task.CompletedTask;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.DownloadMissingOnStartup)
        {
            return;
        }

        // Give the thread back, so the host start does not wait for checking and downloading the tools.
        await Task.Yield();

        // No phone asked for this run: tool messages kept in the report are English.
        using var language = ServerCulture.Use(ServerCulture.English);

        try
        {
            var report = await _bootstrapper.EnsureToolsAsync(stoppingToken).ConfigureAwait(false);
            if (report.IsSpotDlReady)
            {
                _logger.LogInformation(
                    "Tools ready: yt-dlp {YtDlp}, FFmpeg {Ffmpeg}, spotDL {SpotDl}.",
                    report.YtDlp.Version,
                    report.Ffmpeg.Version,
                    report.SpotDl.Version);
            }
            else
            {
                _logger.LogWarning(
                    "Not all tools are ready (yt-dlp: {YtDlp}, FFmpeg: {Ffmpeg}, spotDL: {SpotDl}).",
                    report.YtDlp.IsAvailable ? "OK" : report.YtDlp.Message,
                    report.Ffmpeg.IsAvailable ? "OK" : report.Ffmpeg.Message,
                    report.SpotDl.IsAvailable ? "OK" : report.SpotDl.Message);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The server is shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not prepare the tools at startup (check the internet connection). The server keeps working; " +
                "it will try again at the next start or tools update.");
        }
    }
}
