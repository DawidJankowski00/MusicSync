namespace MusicSync.Shared;

/// <summary>Odpowiedź testu połączenia (GET /api/health) – bez uwierzytelniania.</summary>
/// <param name="ServerVersion">Wersja serwera PC, np. <c>1.0.0</c>.</param>
/// <param name="SpotDlAvailable">Czy silnik spotDL (yt-dlp + FFmpeg) jest gotowy do pracy.</param>
/// <param name="SpotifyDirectAvailable">Czy silnik Spotify Direct ma lokalnie skonfigurowaną sesję.</param>
public sealed record HealthResponse(
    string ServerVersion,
    bool SpotDlAvailable,
    bool SpotifyDirectAvailable);
