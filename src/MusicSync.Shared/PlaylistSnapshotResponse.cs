namespace MusicSync.Shared;

/// <summary>Aktualny skład playlisty Spotify odczytany przez serwer PC bez pobierania audio (GET /api/playlists/snapshot).</summary>
/// <param name="Url">Kanonizowany lub przekazany adres playlisty Spotify.</param>
/// <param name="Name">Nazwa playlisty w Spotify.</param>
/// <param name="Tracks">Kolejna lista utworów wchodzących w skład playlisty.</param>
public sealed record PlaylistSnapshotResponse(
    string Url,
    string Name,
    List<PlaylistTrackDto> Tracks);
