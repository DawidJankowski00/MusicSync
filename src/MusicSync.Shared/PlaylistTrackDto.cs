namespace MusicSync.Shared;

/// <summary>Pojedynczy utwór w odczytanym składzie playlisty Spotify.</summary>
/// <param name="TrackId">Identyfikator utworu w Spotify (np. 22-znakowe base62 ID).</param>
/// <param name="Title">Tytuł utworu.</param>
/// <param name="Artists">Lista wykonawców w kolejności podanej przez Spotify.</param>
/// <param name="Album">Opcjonalna nazwa albumu.</param>
/// <param name="DurationSeconds">Opcjonalny czas trwania utworu w sekundach (do metadanych #EXTINF).</param>
public sealed record PlaylistTrackDto(
    string TrackId,
    string Title,
    List<string> Artists,
    string? Album = null,
    int? DurationSeconds = null);
