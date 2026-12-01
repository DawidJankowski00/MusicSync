using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Endpoints.Health;

/// <summary>
/// Domyślna dostępność silników: spotDL wymaga spotdl, yt-dlp i FFmpeg (wykrywanie przez
/// <see cref="ToolBootstrapper"/>), Spotify Direct - danych sesji w lokalnej konfiguracji.
/// </summary>
public sealed class ToolEngineAvailabilityProbe : IEngineAvailabilityProbe
{
    private readonly ToolBootstrapper _bootstrapper;
    private readonly ServerOptions _options;
    private readonly ILogger<ToolEngineAvailabilityProbe> _logger;

    public ToolEngineAvailabilityProbe(
        ToolBootstrapper bootstrapper,
        IOptions<ServerOptions> options,
        ILogger<ToolEngineAvailabilityProbe> logger)
    {
        _bootstrapper = bootstrapper ?? throw new ArgumentNullException(nameof(bootstrapper));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<EngineAvailability> GetAsync(CancellationToken cancellationToken = default)
    {
        // Sprawdzanie uruchamia procesy narzędzi, więc musi mieć własny limit czasu: zawieszone
        // narzędzie nie może zawiesić /api/health (i ekranu ustawień w telefonie).
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.EngineProbeTimeoutSeconds));

        try
        {
            var report = await _bootstrapper.DetectAsync(timeout.Token).ConfigureAwait(false);
            return new EngineAvailability(report.IsSpotDlReady, _options.SpotifyDirectConfigured);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Sprawdzanie narzędzi przekroczyło {Seconds} s - silniki zgłoszone jako niedostępne.",
                _options.EngineProbeTimeoutSeconds);
            return new EngineAvailability(SpotDl: false, _options.SpotifyDirectConfigured);
        }
    }
}
