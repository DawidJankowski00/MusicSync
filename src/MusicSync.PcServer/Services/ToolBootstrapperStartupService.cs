using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Po starcie serwera pobiera w tle brakujące narzędzia (yt-dlp, FFmpeg, spotDL), żeby świeża instalacja
/// działała bez ręcznego instalowania czegokolwiek. Nie opóźnia startu: <c>/api/health</c> odpowiada od razu,
/// a spotDL pojawia się jako dostępny, gdy pobieranie się skończy. Błąd (np. brak internetu) trafia do logu,
/// a serwer działa dalej.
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

    /// <summary>Kończy się, gdy przygotowanie narzędzi się skończy (albo od razu, gdy jest wyłączone).</summary>
    public Task Completion => ExecuteTask ?? Task.CompletedTask;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.DownloadMissingOnStartup)
        {
            return;
        }

        // Oddajemy wątek, żeby start hosta nie czekał na sprawdzanie i pobieranie narzędzi.
        await Task.Yield();

        try
        {
            var report = await _bootstrapper.EnsureToolsAsync(stoppingToken).ConfigureAwait(false);
            if (report.IsSpotDlReady)
            {
                _logger.LogInformation(
                    "Narzędzia gotowe: yt-dlp {YtDlp}, FFmpeg {Ffmpeg}, spotDL {SpotDl}.",
                    report.YtDlp.Version,
                    report.Ffmpeg.Version,
                    report.SpotDl.Version);
            }
            else
            {
                _logger.LogWarning(
                    "Nie wszystkie narzędzia są gotowe (yt-dlp: {YtDlp}, FFmpeg: {Ffmpeg}, spotDL: {SpotDl}).",
                    report.YtDlp.IsAvailable ? "OK" : report.YtDlp.Message,
                    report.Ffmpeg.IsAvailable ? "OK" : report.Ffmpeg.Message,
                    report.SpotDl.IsAvailable ? "OK" : report.SpotDl.Message);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Serwer się zamyka.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Nie udało się przygotować narzędzi przy starcie (sprawdź internet). Serwer działa dalej; " +
                "spróbuje ponownie przy następnym uruchomieniu lub aktualizacji narzędzi.");
        }
    }
}
