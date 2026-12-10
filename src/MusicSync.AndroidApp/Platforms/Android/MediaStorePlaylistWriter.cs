#if ANDROID
using Android.Content;
using Android.Provider;
using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp.Media;

/// <summary>Result of writing a <c>.m3u8</c> playlist file.</summary>
/// <param name="Uri">content:// URI of the playlist entry.</param>
/// <param name="FileName">Actual filename inside <c>Music/MusicSync/</c>.</param>
/// <param name="Created">True when newly created; false when updating an existing row.</param>
public sealed record MediaStorePlaylistWriteResult(Android.Net.Uri Uri, string FileName, bool Created);

/// <summary>
/// Creates, updates, and deletes <c>.m3u8</c> playlist files in <c>Music/MusicSync/</c> via MediaStore
/// (Android 10+) without broad storage permissions. Content (relative <c>All/…</c> paths) is formatted
/// by <see cref="M3uWriter"/>.
/// </summary>
/// <remarks>
/// Stored in <c>MediaStore.Files</c> with MIME type <c>audio/x-mpegurl</c> so players recognize it as a
/// playlist. Without READ_MEDIA_AUDIO, only files created by this app installation can be overwritten;
/// collisions with earlier installations receive a MediaStore " (1)" suffix returned in
/// <see cref="MediaStorePlaylistWriteResult.FileName"/>.
/// </remarks>
public sealed class MediaStorePlaylistWriter
{
    public const string MimeType = "audio/x-mpegurl";

    /// <summary>RELATIVE_PATH for playlist files: next to the <c>All/</c> library folder.</summary>
    public const string RelativePath = MediaStoreNames.LibraryFolder + "/";

    private readonly ContentResolver _resolver;

    public MediaStorePlaylistWriter(ContentResolver resolver)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
    }

    private static Android.Net.Uri Collection =>
        MediaStore.Files.GetContentUri(MediaStore.VolumeExternal)
        ?? throw new InvalidOperationException("MediaStore file collection is unavailable.");

    /// <summary>
    /// Writes playlist content to <paramref name="fileName"/> (e.g. from <see cref="M3uWriter.ResolvePlaylistFileName"/>).
    /// Overwrites this app's existing file in place; new files are written with IS_PENDING until complete.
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
            // "wt" truncates the existing file; MediaStore re-indexes once the stream closes.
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
            ?? throw new IOException($"MediaStore failed to create playlist {RelativePath}{safeName}.");
        try
        {
            await WriteBytesAsync(created, "w", bytes, safeName, cancellationToken).ConfigureAwait(false);

            var publish = new ContentValues();
            publish.Put(MediaStore.IMediaColumns.IsPending, 0);
            if (_resolver.Update(created, publish, null, null) == 0)
            {
                throw new IOException($"MediaStore failed to publish playlist {RelativePath}{safeName}.");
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
    /// Deletes the <c>.m3u8</c> playlist file when no longer synced (or after a rename). Tracks in
    /// <c>All/</c> remain (decision Q4). Returns false if this app owns no such file.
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
                $"Playlist filename '{fileName}' must be a safe filename ending in {M3uWriter.PlaylistExtension}.",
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
            ?? throw new IOException($"Could not open playlist {RelativePath}{safeName} for writing.");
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
            // Name is informational feedback only — saving already succeeded.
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
            // Cleanup is best-effort — do not mask the original error.
        }
    }
}
#endif
