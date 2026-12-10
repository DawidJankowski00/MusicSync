using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Providers;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Endpoints.Health;

/// <summary>
/// Default engine availability: spotDL needs spotdl, yt-dlp and FFmpeg (detected by
/// <see cref="ToolBootstrapper"/>), Spotify Direct needs a configured CLI tool and a session file.
/// </summary>
public sealed class ToolEngineAvailabilityProbe : IEngineAvailabilityProbe
{
    private readonly ToolBootstrapper _bootstrapper;
    private readonly ServerOptions _options;
    private readonly ILogger<ToolEngineAvailabilityProbe> _logger;
    private readonly SpotifyDirectAvailability? _spotifyDirectAvailability;

    public ToolEngineAvailabilityProbe(
        ToolBootstrapper bootstrapper,
        IOptions<ServerOptions> options,
        ILogger<ToolEngineAvailabilityProbe> logger,
        SpotifyDirectAvailability? spotifyDirectAvailability = null)
    {
        _bootstrapper = bootstrapper ?? throw new ArgumentNullException(nameof(bootstrapper));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _spotifyDirectAvailability = spotifyDirectAvailability;
    }

    public async Task<EngineAvailability> GetAsync(CancellationToken cancellationToken = default)
    {
        // Checking starts the tools' processes, so it needs its own time limit: a hung
        // tool must not hang /api/health (and the phone's Settings screen).
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.EngineProbeTimeoutSeconds));

        try
        {
            var report = await _bootstrapper.DetectAsync(timeout.Token).ConfigureAwait(false);
            return new EngineAvailability(report.IsSpotDlReady, IsSpotifyDirectAvailable());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Checking the tools took longer than {Seconds} s - engines reported as unavailable.",
                _options.EngineProbeTimeoutSeconds);
            return new EngineAvailability(SpotDl: false, IsSpotifyDirectAvailable());
        }
    }

    private bool IsSpotifyDirectAvailable() =>
        _spotifyDirectAvailability is not null
            ? _spotifyDirectAvailability.IsAvailable()
            : _options.SpotifyDirectConfigured;
}
