using System.Text;
#if ANDROID
using Android.Content;
using Android.Provider;
#endif

namespace MusicSync.AndroidApp.Media;

/// <summary>
/// Folder and file naming rules for the MediaStore library (Android-free so unit-testable).
/// MediaStore forbids filesystem-invalid characters and names appear in players and Android Auto.
/// </summary>
public static class MediaStoreNames
{
    /// <summary>Library folder on the phone; RELATIVE_PATH must end with a slash.</summary>
    public const string LibraryFolder = "Music/MusicSync";

    public const int MaxFolderNameLength = 80;

    public const int MaxFileNameLength = 120;

    public const string FallbackFolderName = "Playlist";

    public const string FallbackFileBaseName = "track";

    private static readonly char[] InvalidNameChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    /// <summary>
    /// Sanitizes a playlist folder name under <c>Music/MusicSync</c>: replaces invalid characters with
    /// underscores, collapses repeats, trims edge spaces/dots/underscores, and caps length.
    /// Empty names receive the safe fallback value.
    /// </summary>
    public static string SanitizeFolderName(string? name) =>
        SanitizeSegment(name, FallbackFolderName, MaxFolderNameLength);

    /// <summary>
    /// Sanitizes a filename while preserving its extension (e.g. <c>.mp3</c>). Names without a stem
    /// fall back to <c>track</c>, and extensions containing invalid characters are dropped.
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
    /// Builds the <c>RELATIVE_PATH</c> value for MediaStore: <c>Music/MusicSync/&lt;playlist&gt;/</c>.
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

        // Trimmed name must not end with space, dot, or underscore: MediaStore accepts it,
        // but players render it awkwardly and FAT/exFAT cards dislike trailing dots.
        var truncated = TrimWithoutSplittingSurrogatePair(result, maxLength).TrimEnd(' ', '.', '_');
        return truncated.Length == 0 ? fallback : truncated;
    }

    private static string TrimWithoutSplittingSurrogatePair(string value, int maxLength)
    {
        // Avoid splitting a UTF-16 surrogate pair (emoji) in the middle.
        var length = maxLength;
        if (char.IsHighSurrogate(value[length - 1]))
        {
            length--;
        }

        return value[..length];
    }
}

#if ANDROID
/// <summary>Result of saving a track to MediaStore.</summary>
/// <param name="Saved">Whether a new record and file were created.</param>
/// <param name="Skipped">Whether writing was skipped because an identical file (name and size) already existed.</param>
/// <param name="Uri">content:// URI of the new record (null when skipped).</param>
/// <param name="RelativePath">Target RELATIVE_PATH (e.g. <c>Music/MusicSync/Chill/</c>).</param>
/// <param name="FileName">Actual filename in MediaStore — may contain a " (1)" suffix if an entry from another installation existed.</param>
/// <param name="Size">Size in bytes if known (null when stream was not seekable).</param>
public sealed record MediaStoreSaveResult(
    bool Saved,
    bool Skipped,
    Android.Net.Uri? Uri,
    string RelativePath,
    string FileName,
    long? Size);

/// <summary>
/// Saves audio files to <c>Music/MusicSync/{playlist}</c> via MediaStore (Android 10+) without requiring
/// <c>MANAGE_EXTERNAL_STORAGE</c>. Rows are created as <c>IS_PENDING=1</c> so players do not see partial
/// files, then published atomically once writing completes.
/// </summary>
/// <remarks>
/// Deduplication only inspects rows owned by the current app installation without <c>READ_MEDIA_AUDIO</c>
/// or <c>READ_EXTERNAL_STORAGE</c>. If an entry from an earlier installation already exists on disk,
/// MediaStore may assign a " (1)" suffix and <see cref="MediaStoreSaveResult.FileName"/> returns the real name.
/// </remarks>
public sealed class MediaStoreSaver
{
    private readonly ContentResolver _resolver;

    public MediaStoreSaver(ContentResolver resolver)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
    }

    /// <summary>
    /// Saves a track once into the shared <c>Music/MusicSync/All</c> library (decision Q4), using the same
    /// deduplication as <see cref="SaveAsync"/>. Playlists reference these files via <c>.m3u8</c>.
    /// </summary>
    public Task<MediaStoreSaveResult> SaveToLibraryAsync(
        Stream content,
        string fileName,
        string mimeType,
        CancellationToken cancellationToken = default) =>
        SaveAsync(content, Services.LibraryIndex.DefaultLibrarySubfolder, fileName, mimeType, cancellationToken);

    /// <summary>
    /// Saves a stream to MediaStore. Skips when a matching filename and size already exists; replaces an
    /// existing file of a different size only after the new one is published, so neither an interrupted transfer nor a
    /// failed publish loses the working copy.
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
            ?? throw new InvalidOperationException("MediaStore audio collection is unavailable.");

        var existing = FindExisting(collection, relativePath, safeFileName);
        if (expectedSize is { } size && existing.Exists(row => row.Size == size))
        {
            return new MediaStoreSaveResult(false, true, null, relativePath, safeFileName, size);
        }

        // Write the new version under a temp name with IS_PENDING=1 so players do not see it while
        // the previous working version stays intact until copy completes.
        var values = new ContentValues();
        values.Put(MediaStore.Audio.Media.InterfaceConsts.DisplayName, CreatePendingFileName());
        values.Put(MediaStore.Audio.Media.InterfaceConsts.MimeType, mimeType);
        values.Put(MediaStore.Audio.Media.InterfaceConsts.RelativePath, relativePath);
        values.Put(MediaStore.Audio.Media.InterfaceConsts.IsMusic, 1);
        values.Put(MediaStore.Audio.Media.InterfaceConsts.IsPending, 1);

        var uri = _resolver.Insert(collection, values)
            ?? throw new IOException($"MediaStore failed to insert record for {relativePath}{safeFileName}.");

        try
        {
            using (var output = _resolver.OpenOutputStream(uri)
                ?? throw new IOException($"Could not open MediaStore stream for {relativePath}{safeFileName}."))
            {
                await content.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                output.Flush();
            }

            // Publish the new file next to the old one, so that a failure at any point leaves at least one of them.
            var completed = new ContentValues();
            completed.Put(
                MediaStore.Audio.Media.InterfaceConsts.DisplayName,
                existing.Count == 0 ? safeFileName : FindFreeName(collection, relativePath, safeFileName));
            completed.Put(MediaStore.Audio.Media.InterfaceConsts.IsPending, 0);
            if (_resolver.Update(uri, completed, null, null) == 0)
            {
                throw new IOException($"MediaStore failed to publish file {relativePath}{safeFileName}.");
            }
        }
        catch
        {
            // Failed write: delete only the pending row; keep any prior working version intact.
            TryDeleteUri(uri);
            throw;
        }

        if (existing.Count > 0)
        {
            foreach (var row in existing)
            {
                TryDeleteRow(collection, row.Id);
            }

            TryRename(uri, safeFileName);
        }

        var (actualFileName, actualSize) = ReadBack(uri, safeFileName, expectedSize);
        return new MediaStoreSaveResult(true, false, uri, relativePath, actualFileName, actualSize);
    }

    /// <summary>
    /// MediaStore may assign an alternate filename such as " (1)" when a prior installation owns the same path.
    /// Read back the real name and size so callers record what MediaStore actually wrote.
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
            // Reading back the name is informational — the save itself succeeded.
        }

        return (fallbackName, expectedSize);
    }

    /// <summary>"Name (2).mp3", "Name (3).mp3"…: the first one MediaStore does not list.</summary>
    private string FindFreeName(Android.Net.Uri collection, string relativePath, string fileName)
    {
        for (var number = 2; ; number++)
        {
            var candidate = Services.PlaylistTrackFileName.AddSuffix(fileName, $" ({number})");
            if (number > 50 || FindExisting(collection, relativePath, candidate).Count == 0)
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// Gives the published file its final name. When Android refuses, e.g. because the old file belongs to another
    /// installation and could not be deleted, the file keeps the free name, which <see cref="ReadBack"/> returns.
    /// </summary>
    private void TryRename(Android.Net.Uri uri, string fileName)
    {
        try
        {
            var values = new ContentValues();
            values.Put(MediaStore.Audio.Media.InterfaceConsts.DisplayName, fileName);
            _resolver.Update(uri, values, null, null);
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn("MusicSyncMediaStore", $"Rename to {fileName} failed: {ex.Message}");
        }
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
            // Lack of permission on another installation's row must not block saving the new copy.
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
            // Cleanup is best-effort — do not mask the primary write failure.
        }
    }

    private static long? TryGetLength(Stream content) =>
        content.CanSeek ? Math.Max(0, content.Length - content.Position) : null;
}
#endif
