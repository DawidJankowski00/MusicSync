namespace MusicSync.Shared;

/// <summary>Gotowy plik audio zadania, możliwy do pobrania przez telefon.</summary>
/// <param name="FileName">Nazwa pliku w folderze zadania, np. <c>Artist - Title.mp3</c>.</param>
/// <param name="SizeBytes">Rozmiar pliku w bajtach.</param>
/// <param name="Sha256">Skrót SHA-256 zawartości pliku (małe litery, hex), do deduplikacji i sprawdzenia transferu.</param>
public sealed record TrackFileDto(
    string FileName,
    long SizeBytes,
    string Sha256);
