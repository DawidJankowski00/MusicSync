namespace MusicSync.Shared;

/// <summary>Żądanie zlecenia pobrania playlisty (POST /api/jobs).</summary>
/// <param name="Url">Link do playlisty lub albumu Spotify.</param>
/// <param name="Engine">Silnik, który ma wykonać pobieranie.</param>
/// <param name="AudioFormat">Format plików wyjściowych, np. <c>mp3</c>.</param>
/// <param name="FolderName">Opcjonalna nazwa folderu docelowego; domyślnie nazwa playlisty.</param>
public sealed record CreateJobRequest(
    string Url,
    DownloadEngine Engine,
    string AudioFormat,
    string? FolderName);
