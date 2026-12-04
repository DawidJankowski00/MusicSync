using System.Text;
#if ANDROID
using Android.Content;
using Android.Provider;
#endif

namespace MusicSync.AndroidApp.Media;

/// <summary>
/// Reguły nazw folderów i plików w bibliotece MediaStore (bez zależności od Androida, więc testowalne jednostkowo).
/// MediaStore nie pozwala na znaki niedozwolone w systemach plików, a nazwy trafiają do odtwarzaczy i Android Auto.
/// </summary>
public static class MediaStoreNames
{
    /// <summary>Katalog biblioteki na telefonie; RELATIVE_PATH musi kończyć się ukośnikiem.</summary>
    public const string LibraryFolder = "Music/MusicSync";

    public const int MaxFolderNameLength = 80;

    public const int MaxFileNameLength = 120;

    public const string FallbackFolderName = "Playlista";

    public const string FallbackFileBaseName = "track";

    private static readonly char[] InvalidNameChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    /// <summary>
    /// Czyści nazwę playlisty do użycia jako folder w <c>Music/MusicSync</c>: niedozwolone znaki zamienia na
    /// podkreślenie, scala powtórzenia, obcina spacje/kropki/podkreślenia z brzegów i ogranicza długość.
    /// Pusta nazwa dostaje bezpieczną wartość zastępczą.
    /// </summary>
    public static string SanitizeFolderName(string? name) =>
        SanitizeSegment(name, FallbackFolderName, MaxFolderNameLength);

    /// <summary>
    /// Czyści nazwę pliku, zachowując rozszerzenie (np. <c>.mp3</c>). Nazwa bez części głównej dostaje
    /// <c>track</c>, a rozszerzenie z niedozwolonymi znakami jest pomijane.
    /// </summary>
    public static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return FallbackFileBaseName;
        }

        var trimmed = name.Trim();
        var extensionIndex = trimmed.LastIndexOf('.');
        if (extensionIndex < 0 || extensionIndex == trimmed.Length - 1)
        {
            return SanitizeSegment(trimmed, FallbackFileBaseName, MaxFileNameLength);
        }

        var extension = SanitizeExtension(trimmed[(extensionIndex + 1)..]);
        var baseName = SanitizeSegment(
            trimmed[..extensionIndex],
            FallbackFileBaseName,
            MaxFileNameLength - (extension.Length == 0 ? 0 : extension.Length + 1));

        return extension.Length == 0 ? baseName : $"{baseName}.{extension}";
    }

    /// <summary>
    /// Buduje wartość <c>RELATIVE_PATH</c> dla MediaStore: <c>Music/MusicSync/&lt;playlista&gt;/</c>.
    /// </summary>
    public static string BuildRelativePath(string? playlistFolder) =>
        $"{LibraryFolder}/{SanitizeFolderName(playlistFolder)}/";

    private static string SanitizeExtension(string extension)
    {
        foreach (var character in extension)
        {
            if (!char.IsLetterOrDigit(character))
            {
                return string.Empty;
            }
        }

        return extension;
    }

    private static string SanitizeSegment(string? value, string fallback, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value) || maxLength <= 0)
        {
            return fallback;
        }

        var builder = new StringBuilder(value.Length);
        var lastWasReplacement = false;
        foreach (var character in value.Trim())
        {
            if (char.IsControl(character) || Array.IndexOf(InvalidNameChars, character) >= 0)
            {
                if (!lastWasReplacement)
                {
                    builder.Append('_');
                    lastWasReplacement = true;
                }

                continue;
            }

            builder.Append(character);
            lastWasReplacement = false;
        }

        var result = builder.ToString().Trim(' ', '.', '_');
        if (result.Length == 0)
        {
            return fallback;
        }

        if (result.Length <= maxLength)
        {
            return result;
        }

        // Po obcięciu nazwa nie może kończyć się spacją, kropką ani podkreśleniem: MediaStore to
        // przyjmie, ale odtwarzacze pokazują to dziwnie, a karty FAT/exFAT nie lubią końcowej kropki.
        var truncated = TrimWithoutSplittingSurrogatePair(result, maxLength).TrimEnd(' ', '.', '_');
        return truncated.Length == 0 ? fallback : truncated;
    }

    private static string TrimWithoutSplittingSurrogatePair(string value, int maxLength)
    {
        // Nie przetnij pary zastępczej (emoji) w połowie - MediaStore i odtwarzacze tego nie lubią.
        var length = maxLength;
        if (char.IsHighSurrogate(value[length - 1]))
        {
            length--;
        }

        return value[..length];
    }
}

#if ANDROID
/// <summary>Wynik zapisu utworu do MediaStore.</summary>
/// <param name="Saved">Czy rekord i plik zostały utworzone.</param>
/// <param name="Skipped">Czy zapis pominięto, bo utwór o tej samej nazwie i rozmiarze już był w bibliotece.</param>
/// <param name="Uri">Adres content:// nowego rekordu (null przy pominięciu).</param>
/// <param name="RelativePath">Docelowy RELATIVE_PATH (np. <c>Music/MusicSync/Chill/</c>).</param>
/// <param name="FileName">Rzeczywista nazwa pliku w MediaStore — może mieć sufiks „ (1)”, gdy w folderze jest wpis spoza bieżącej instalacji aplikacji.</param>
/// <param name="Size">Rozmiar w bajtach, jeśli znany (null, gdy strumień nie obsługiwał Length).</param>
public sealed record MediaStoreSaveResult(
    bool Saved,
    bool Skipped,
    Android.Net.Uri? Uri,
    string RelativePath,
    string FileName,
    long? Size);

/// <summary>
/// Zapisuje pliki audio do biblioteki <c>Music/MusicSync/{playlista}</c> przez MediaStore (Android 10+),
/// bez uprawnienia <c>MANAGE_EXTERNAL_STORAGE</c>. Rekord jest tworzony jako <c>IS_PENDING=1</c>, żeby
/// odtwarzacze nie zobaczyły pliku w trakcie zapisu, a po skończeniu zapis jest zatwierdzany i plik
/// natychmiast pojawia się w bazie multimediów, odtwarzaczach offline i Android Auto.
/// </summary>
/// <remarks>
/// Deduplikacja widzi wyłącznie wpisy utworzone przez bieżącą instalację aplikacji. Bez uprawnienia
/// do odczytu biblioteki (<c>READ_MEDIA_AUDIO</c> na Androidzie 13+ / <c>READ_EXTERNAL_STORAGE</c> do
/// API 32) MediaStore nie pokazuje wpisów innych instalacji — np. po odinstalowaniu i ponownym
/// zainstalowaniu APK z GitHub Releases. W takim wypadku MediaStore może dopisać do nazwy „ (1)”;
/// <see cref="MediaStoreSaveResult.FileName"/> zwraca wtedy nazwę rzeczywistą, a nie życzeniową.
/// Świadoma decyzja: nie prosimy o uprawnienia do czytania całej biblioteki, bo aplikacja ma ich nie
/// potrzebować (plan: brak dostępu do całej pamięci).
/// </remarks>
public sealed class MediaStoreSaver
{
    private readonly ContentResolver _resolver;

    public MediaStoreSaver(ContentResolver resolver)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
    }

    /// <summary>
    /// Zapisuje utwór raz do wspólnej biblioteki <c>Music/MusicSync/All</c> (decyzja Q4), z tą samą
    /// deduplikacją co <see cref="SaveAsync"/>. Playlisty odwołują się do tych plików z <c>.m3u8</c>.
    /// </summary>
    public Task<MediaStoreSaveResult> SaveToLibraryAsync(
        Stream content,
        string fileName,
        string mimeType,
        CancellationToken cancellationToken = default) =>
        SaveAsync(content, Services.LibraryIndex.DefaultLibrarySubfolder, fileName, mimeType, cancellationToken);

    /// <summary>
    /// Zapisuje strumień do MediaStore. Gdy w folderze jest już plik o tej samej nazwie i rozmiarze,
    /// zapis jest pomijany (deduplikacja). Plik o tej samej nazwie, ale innym rozmiarze, jest zastępowany
    /// dopiero po udanym zapisie nowej wersji — przerwany transfer nie usuwa działającej kopii.
    /// </summary>
    public async Task<MediaStoreSaveResult> SaveAsync(
        Stream content,
        string? playlistFolder,
        string fileName,
        string mimeType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        var safeFileName = MediaStoreNames.SanitizeFileName(fileName);
        var relativePath = MediaStoreNames.BuildRelativePath(playlistFolder);
        var expectedSize = TryGetLength(content);
        var collection = MediaStore.Audio.Media.ExternalContentUri
            ?? throw new InvalidOperationException("MediaStore nie udostępnia kolekcji audio.");

        var existing = FindExisting(collection, relativePath, safeFileName);
        if (expectedSize is { } size && existing.Exists(row => row.Size == size))
        {
            return new MediaStoreSaveResult(false, true, null, relativePath, safeFileName, size);
        }

        // Nowa wersja powstaje pod nazwą tymczasową i jako IS_PENDING=1: odtwarzacze jej nie widzą,
        // a stary wpis zostaje w bibliotece aż do udanego zapisu (brak okna bez działającej kopii).
        var values = new ContentValues();
        values.Put(MediaStore.Audio.Media.InterfaceConsts.DisplayName, CreatePendingFileName());
        values.Put(MediaStore.Audio.Media.InterfaceConsts.MimeType, mimeType);
        values.Put(MediaStore.Audio.Media.InterfaceConsts.RelativePath, relativePath);
        values.Put(MediaStore.Audio.Media.InterfaceConsts.IsMusic, 1);
        values.Put(MediaStore.Audio.Media.InterfaceConsts.IsPending, 1);

        var uri = _resolver.Insert(collection, values)
            ?? throw new IOException($"MediaStore nie utworzył rekordu dla {relativePath}{safeFileName}.");

        try
        {
            using (var output = _resolver.OpenOutputStream(uri)
                ?? throw new IOException($"Nie można otworzyć strumienia MediaStore dla {relativePath}{safeFileName}."))
            {
                await content.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                output.Flush();
            }

            // Stara wersja znika dopiero teraz - po skopiowaniu całego strumienia.
            foreach (var row in existing)
            {
                TryDeleteRow(collection, row.Id);
            }

            var completed = new ContentValues();
            completed.Put(MediaStore.Audio.Media.InterfaceConsts.DisplayName, safeFileName);
            completed.Put(MediaStore.Audio.Media.InterfaceConsts.IsPending, 0);
            if (_resolver.Update(uri, completed, null, null) == 0)
            {
                throw new IOException($"MediaStore nie zatwierdził pliku {relativePath}{safeFileName}.");
            }
        }
        catch
        {
            // Nieudany zapis: usuwamy tylko nowy wpis; ewentualna stara wersja zostaje w bibliotece.
            TryDeleteUri(uri);
            throw;
        }

        var (actualFileName, actualSize) = ReadBack(uri, safeFileName, expectedSize);
        return new MediaStoreSaveResult(true, false, uri, relativePath, actualFileName, actualSize);
    }

    /// <summary>
    /// MediaStore nadaje nowemu plikowi własną nazwę, gdy w folderze jest już plik o tej samej nazwie
    /// (np. „ (1)”, gdy stary wpis pochodzi z poprzedniej instalacji aplikacji). Zwracamy tę rzeczywistą
    /// nazwę i rozmiar, żeby log i dalsze kroki nie opierały się na nazwie życzeniowej.
    /// </summary>
    private (string FileName, long? Size) ReadBack(Android.Net.Uri uri, string fallbackName, long? expectedSize)
    {
        try
        {
            var projection = new[]
            {
                MediaStore.Audio.Media.InterfaceConsts.DisplayName,
                MediaStore.Audio.Media.InterfaceConsts.Size
            };

            using var cursor = _resolver.Query(uri, projection, null, null, null);
            if (cursor is not null && cursor.MoveToFirst())
            {
                var name = cursor.IsNull(0) ? fallbackName : cursor.GetString(0) ?? fallbackName;
                var size = cursor.IsNull(1) ? expectedSize : cursor.GetLong(1);
                return (name, size);
            }
        }
        catch (Exception)
        {
            // Odczyt nazwy jest tylko informacją zwrotną - zapis już się udał.
        }

        return (fallbackName, expectedSize);
    }

    private static string CreatePendingFileName() => $"ms-{Guid.NewGuid():N}.part";

    private List<(long Id, long Size)> FindExisting(Android.Net.Uri collection, string relativePath, string fileName)
    {
        var projection = new[]
        {
            MediaStore.Audio.Media.InterfaceConsts.Id,
            MediaStore.Audio.Media.InterfaceConsts.Size
        };
        var selection =
            $"{MediaStore.Audio.Media.InterfaceConsts.RelativePath} = ? AND {MediaStore.Audio.Media.InterfaceConsts.DisplayName} = ?";

        using var cursor = _resolver.Query(collection, projection, selection, [relativePath, fileName], null);
        var rows = new List<(long Id, long Size)>();
        if (cursor is null)
        {
            return rows;
        }

        while (cursor.MoveToNext())
        {
            if (!cursor.IsNull(0))
            {
                rows.Add((cursor.GetLong(0), cursor.IsNull(1) ? -1 : cursor.GetLong(1)));
            }
        }

        return rows;
    }

    private void TryDeleteRow(Android.Net.Uri collection, long id)
    {
        try
        {
            TryDeleteUri(ContentUris.WithAppendedId(collection, id));
        }
        catch (Exception)
        {
            // Brak uprawnień do cudzego wpisu (np. plik z poprzedniej instalacji) nie może blokować nowego zapisu.
        }
    }

    private void TryDeleteUri(Android.Net.Uri uri)
    {
        try
        {
            _resolver.Delete(uri, null, null);
        }
        catch (Exception)
        {
            // Sprzątanie jest najlepszą próbą - nie przykrywaj nim właściwego błędu zapisu.
        }
    }

    private static long? TryGetLength(Stream content) =>
        content.CanSeek ? Math.Max(0, content.Length - content.Position) : null;
}
#endif
