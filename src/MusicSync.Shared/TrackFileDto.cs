using System.Text.Json.Serialization;

namespace MusicSync.Shared;

/// <summary>Gotowy plik audio zadania, możliwy do pobrania przez telefon.</summary>
/// <param name="FileName">Nazwa pliku w folderze zadania, np. <c>Artist - Title.mp3</c>.</param>
/// <param name="SizeBytes">Rozmiar pliku w bajtach.</param>
/// <param name="Sha256">Skrót SHA-256 zawartości pliku (małe litery, hex), do deduplikacji i sprawdzenia transferu.</param>
/// <param name="TrackId">
/// Opcjonalny identyfikator utworu w Spotify (np. do indeksu biblioteki i playlist <c>.m3u8</c>);
/// <c>null</c> dla starszych serwerów lub plików bez dopasowanego ID.
/// </param>
public sealed record TrackFileDto(
    string FileName,
    long SizeBytes,
    string Sha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TrackId = null);
