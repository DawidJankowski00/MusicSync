#if ANDROID
using Android.Content;
using Android.Provider;
using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp.Media;

/// <summary>Wynik zapisu pliku <c>.m3u8</c>.</summary>
/// <param name="Uri">Adres content:// wpisu playlisty.</param>
/// <param name="FileName">Rzeczywista nazwa pliku w <c>Music/MusicSync/</c>.</param>
/// <param name="Created">True, gdy plik powstał teraz; false, gdy nadpisano istniejący.</param>
public sealed record MediaStorePlaylistWriteResult(Android.Net.Uri Uri, string FileName, bool Created);

/// <summary>
/// Tworzy, nadpisuje i usuwa pliki playlist <c>.m3u8</c> w <c>Music/MusicSync/</c> przez MediaStore (Android 10+),
/// bez uprawnień do całej pamięci. Treść (ścieżki względne <c>All/…</c>) buduje <see cref="M3uWriter"/>.
/// </summary>
/// <remarks>
/// Plik leży w kolekcji <c>MediaStore.Files</c> z typem <c>audio/x-mpegurl</c>: kolekcja audio przyjmuje tylko
/// utwory, a od Androida 11 MediaStore traktuje taki plik jako playlistę, którą odtwarzacze odczytują same.
/// Aplikacja widzi i zmienia wyłącznie pliki, które sama utworzyła (bez uprawnienia READ_MEDIA_AUDIO), więc
/// <c>.m3u8</c> z poprzedniej instalacji nie zostanie nadpisany — MediaStore nada nowemu plikowi nazwę z „ (1)”,
/// a <see cref="MediaStorePlaylistWriteResult.FileName"/> zwraca nazwę rzeczywistą.
/// </remarks>
public sealed class MediaStorePlaylistWriter
{
    public const string MimeType = "audio/x-mpegurl";

    /// <summary>RELATIVE_PATH plików playlist: obok folderu biblioteki <c>All/</c>.</summary>
    public const string RelativePath = MediaStoreNames.LibraryFolder + "/";

    private readonly ContentResolver _resolver;

    public MediaStorePlaylistWriter(ContentResolver resolver)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
    }

    private static Android.Net.Uri Collection =>
        MediaStore.Files.GetContentUri(MediaStore.VolumeExternal)
        ?? throw new InvalidOperationException("MediaStore nie udostępnia kolekcji plików.");

    /// <summary>
    /// Zapisuje treść playlisty pod nazwą <paramref name="fileName"/> (np. z <see cref="M3uWriter.ResolvePlaylistFileName"/>).
    /// Istniejący plik tej aplikacji jest nadpisywany w miejscu (ten sam wpis MediaStore, więc odtwarzacz nie widzi
    /// nowej playlisty obok starej); nowy powstaje jako IS_PENDING i jest pokazywany dopiero po zapisie całej treści.
    /// </summary>
    public async Task<MediaStorePlaylistWriteResult> WriteAsync(
        string fileName,
        string content,
        CancellationToken cancellationToken = default)
    {
        var safeName = ValidateFileName(fileName);
        ArgumentNullException.ThrowIfNull(content);
        var bytes = M3uWriter.EncodeUtf8(content);

        var existing = FindOwn(safeName);
        if (existing.Count > 0)
        {
            var uri = ContentUris.WithAppendedId(Collection, existing[0]);
            // "wt" obcina stary plik; MediaStore skanuje go ponownie po zamknięciu strumienia.
            await WriteBytesAsync(uri, "wt", bytes, safeName, cancellationToken).ConfigureAwait(false);
            for (var i = 1; i < existing.Count; i++)
            {
                TryDelete(ContentUris.WithAppendedId(Collection, existing[i]));
            }

            return new MediaStorePlaylistWriteResult(uri, safeName, Created: false);
        }

        var values = new ContentValues();
        values.Put(MediaStore.IMediaColumns.DisplayName, safeName);
        values.Put(MediaStore.IMediaColumns.MimeType, MimeType);
        values.Put(MediaStore.IMediaColumns.RelativePath, RelativePath);
        values.Put(MediaStore.IMediaColumns.IsPending, 1);

        var created = _resolver.Insert(Collection, values)
            ?? throw new IOException($"MediaStore nie utworzył playlisty {RelativePath}{safeName}.");
        try
        {
            await WriteBytesAsync(created, "w", bytes, safeName, cancellationToken).ConfigureAwait(false);

            var publish = new ContentValues();
            publish.Put(MediaStore.IMediaColumns.IsPending, 0);
            if (_resolver.Update(created, publish, null, null) == 0)
            {
                throw new IOException($"MediaStore nie zatwierdził playlisty {RelativePath}{safeName}.");
            }
        }
        catch
        {
            TryDelete(created);
            throw;
        }

        return new MediaStorePlaylistWriteResult(created, ReadDisplayName(created) ?? safeName, Created: true);
    }

    /// <summary>
    /// Usuwa plik <c>.m3u8</c> playlisty, której użytkownik już nie synchronizuje (albo starą nazwę po zmianie nazwy
    /// playlisty). Utwory w <c>All/</c> zostają (decyzja Q4). Zwraca false, gdy aplikacja nie ma takiego pliku.
    /// </summary>
    public bool Delete(string fileName)
    {
        var safeName = ValidateFileName(fileName);
        var deleted = false;
        foreach (var id in FindOwn(safeName))
        {
            deleted |= _resolver.Delete(ContentUris.WithAppendedId(Collection, id), null, null) > 0;
        }

        return deleted;
    }

    private static string ValidateFileName(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var safeName = MediaStoreNames.SanitizeFileName(fileName);
        if (!string.Equals(safeName, fileName.Trim(), StringComparison.Ordinal) ||
            !safeName.EndsWith(M3uWriter.PlaylistExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Nazwa playlisty '{fileName}' musi być bezpieczną nazwą pliku z rozszerzeniem {M3uWriter.PlaylistExtension}.",
                nameof(fileName));
        }

        return safeName;
    }

    private async Task WriteBytesAsync(
        Android.Net.Uri uri,
        string mode,
        byte[] bytes,
        string safeName,
        CancellationToken cancellationToken)
    {
        using var output = _resolver.OpenOutputStream(uri, mode)
            ?? throw new IOException($"Nie można otworzyć playlisty {RelativePath}{safeName} do zapisu.");
        await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        output.Flush();
    }

    private List<long> FindOwn(string fileName)
    {
        string[] projection = [Android.Provider.IBaseColumns.Id];
        var selection = $"{MediaStore.IMediaColumns.RelativePath} = ? AND {MediaStore.IMediaColumns.DisplayName} = ?";
        var ids = new List<long>();

        using var cursor = _resolver.Query(Collection, projection, selection, [RelativePath, fileName], null);
        while (cursor is not null && cursor.MoveToNext())
        {
            if (!cursor.IsNull(0))
            {
                ids.Add(cursor.GetLong(0));
            }
        }

        return ids;
    }

    private string? ReadDisplayName(Android.Net.Uri uri)
    {
        try
        {
            using var cursor = _resolver.Query(uri, [MediaStore.IMediaColumns.DisplayName], null, null, null);
            return cursor is not null && cursor.MoveToFirst() && !cursor.IsNull(0) ? cursor.GetString(0) : null;
        }
        catch (Exception)
        {
            // Nazwa jest tylko informacją zwrotną - zapis już się udał.
            return null;
        }
    }

    private void TryDelete(Android.Net.Uri uri)
    {
        try
        {
            _resolver.Delete(uri, null, null);
        }
        catch (Exception)
        {
            // Sprzątanie jest najlepszą próbą - nie przykrywaj nim właściwego błędu.
        }
    }
}
#endif
