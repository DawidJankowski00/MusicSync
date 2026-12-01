namespace MusicSync.PcServer.Endpoints.Health;

/// <summary>Dostępność silników pobierania raportowana przez <c>GET /api/health</c>.</summary>
/// <param name="SpotDl">Czy silnik spotDL (spotdl + yt-dlp + FFmpeg) jest gotowy do pracy.</param>
/// <param name="SpotifyDirect">Czy silnik Spotify Direct ma lokalnie skonfigurowaną sesję.</param>
public sealed record EngineAvailability(bool SpotDl, bool SpotifyDirect);
