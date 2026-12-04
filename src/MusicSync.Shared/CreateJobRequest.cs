using System.Text.Json.Serialization;

namespace MusicSync.Shared;

/// <summary>Żądanie zlecenia pobrania playlisty (POST /api/jobs).</summary>
/// <param name="Url">Link do playlisty lub albumu Spotify.</param>
/// <param name="Engine">Silnik, który ma wykonać pobieranie.</param>
/// <param name="AudioFormat">Format plików wyjściowych, np. <c>mp3</c>.</param>
/// <param name="FolderName">
/// Opcjonalna nazwa folderu docelowego; domyślnie nazwa playlisty. Domyślna wartość <c>null</c> sprawia,
/// że pole można pominąć w JSON także przy <c>RespectRequiredConstructorParameters</c>.
/// </param>
/// <param name="TrackIds">
/// Opcjonalna lista identyfikatorów utworów Spotify do pobrania z tej playlisty (przy aktualizacji żywej playlisty);
/// <c>null</c> oznacza pobranie całego adresu z <paramref name="Url"/>.
/// </param>
public sealed record CreateJobRequest(
    string Url,
    DownloadEngine Engine,
    string AudioFormat,
    string? FolderName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<string>? TrackIds = null);
