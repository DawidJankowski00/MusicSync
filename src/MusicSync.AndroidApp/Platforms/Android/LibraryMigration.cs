#if ANDROID
using Android.Content;
using Android.Provider;
using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp.Media;

/// <summary>
/// <c>MediaStore</c> adapter moving files from legacy <c>Music/MusicSync/&lt;playlist&gt;/</c> folders
/// to the shared <c>Music/MusicSync/All/</c> library by updating <c>RELATIVE_PATH</c> (without copying bytes).
/// </summary>
public sealed class AndroidLibraryMigrationMediaStore : ILibraryMigrationMediaStore
{
    private readonly ContentResolver _resolver;
    private readonly MediaStorePlaylistWriter _playlistWriter;

    public AndroidLibraryMigrationMediaStore(
        ContentResolver resolver,
        MediaStorePlaylistWriter? playlistWriter = null)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _playlistWriter = playlistWriter ?? new MediaStorePlaylistWriter(resolver);
    }

    private static Android.Net.Uri AudioCollection =>
        MediaStore.Audio.Media.ExternalContentUri
        ?? throw new InvalidOperationException("MediaStore audio collection is unavailable.");

    public Task<IReadOnlyList<MediaStoreAudioRow>> QueryMusicSyncAudioAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var projection = new[]
        {
            MediaStore.Audio.Media.InterfaceConsts.Id,
            MediaStore.Audio.Media.InterfaceConsts.RelativePath,
            MediaStore.Audio.Media.InterfaceConsts.DisplayName,
            MediaStore.Audio.Media.InterfaceConsts.Size,
            MediaStore.Audio.Media.InterfaceConsts.Title,
            MediaStore.Audio.Media.InterfaceConsts.Artist,
            MediaStore.Audio.Media.InterfaceConsts.Album,
            MediaStore.Audio.Media.InterfaceConsts.Duration
        };

        var selection = $"{MediaStore.Audio.Media.InterfaceConsts.RelativePath} LIKE ?";
        var selectionArgs = new[] { $"{MediaStoreNames.LibraryFolder}/%" };
        var rows = new List<MediaStoreAudioRow>();

        using var cursor = _resolver.Query(
            AudioCollection,
            projection,
            selection,
            selectionArgs,
            $"{MediaStore.Audio.Media.InterfaceConsts.Id} ASC");

        if (cursor is not null)
        {
            while (cursor.MoveToNext())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (cursor.IsNull(0))
                {
                    continue;
                }

                var id = cursor.GetLong(0);
                var relativePath = cursor.IsNull(1) ? string.Empty : cursor.GetString(1) ?? string.Empty;
                var fileName = cursor.IsNull(2) ? string.Empty : cursor.GetString(2) ?? string.Empty;
                var size = cursor.IsNull(3) ? 0L : cursor.GetLong(3);
                var title = cursor.IsNull(4) ? null : cursor.GetString(4);
                var artist = cursor.IsNull(5) ? null : cursor.GetString(5);
                var album = cursor.IsNull(6) ? null : cursor.GetString(6);
                // MediaStore.Audio DURATION is in milliseconds.
                int? durationSeconds = cursor.IsNull(7)
                    ? null
                    : (int)Math.Round(cursor.GetLong(7) / 1000.0);

                rows.Add(new MediaStoreAudioRow(id, relativePath, fileName, size, title, artist, album, durationSeconds));
            }
        }

        return Task.FromResult<IReadOnlyList<MediaStoreAudioRow>>(rows);
    }

    public Task<string> MoveAudioToLibraryAsync(
        long mediaStoreId,
        string targetFileName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var uri = ContentUris.WithAppendedId(AudioCollection, mediaStoreId);
        var targetRelativePath = MediaStoreNames.BuildRelativePath(LibraryIndex.DefaultLibrarySubfolder);
        var safeTargetName = MediaStoreNames.SanitizeFileName(targetFileName);

        var values = new ContentValues();
        values.Put(MediaStore.Audio.Media.InterfaceConsts.RelativePath, targetRelativePath);
        values.Put(MediaStore.Audio.Media.InterfaceConsts.DisplayName, safeTargetName);

        int updated;
        try
        {
            updated = _resolver.Update(uri, values, null, null);
        }
        catch (Java.Lang.SecurityException ex)
        {
            throw new UnauthorizedAccessException(
                $"No write permission for '{targetFileName}' (file was not created by this app installation).",
                ex);
        }

        if (updated <= 0)
        {
            throw new IOException($"MediaStore failed to move entry {mediaStoreId} to {targetRelativePath}{safeTargetName}.");
        }

        return Task.FromResult(ReadActualFileName(uri, safeTargetName));
    }

    public Task<bool> DeleteAudioAsync(long mediaStoreId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var uri = ContentUris.WithAppendedId(AudioCollection, mediaStoreId);
        try
        {
            return Task.FromResult(_resolver.Delete(uri, null, null) > 0);
        }
        catch (Java.Lang.SecurityException ex)
        {
            throw new UnauthorizedAccessException(
                $"No permission to delete duplicate (id={mediaStoreId}) — file belongs to another app installation.",
                ex);
        }
    }

    public async Task<string> WritePlaylistAsync(
        string fileName,
        string content,
        CancellationToken cancellationToken = default)
    {
        var result = await _playlistWriter.WriteAsync(fileName, content, cancellationToken).ConfigureAwait(false);
        return result.FileName;
    }

    private string ReadActualFileName(Android.Net.Uri uri, string fallback)
    {
        try
        {
            using var cursor = _resolver.Query(uri, [MediaStore.Audio.Media.InterfaceConsts.DisplayName], null, null, null);
            return cursor is not null && cursor.MoveToFirst() && !cursor.IsNull(0)
                ? cursor.GetString(0) ?? fallback
                : fallback;
        }
        catch (Exception)
        {
            return fallback;
        }
    }
}

/// <summary>
/// One-time (and re-run safe) automatic migration service for legacy folders on first launch
/// of the updated app (decision Q6).
/// </summary>
public sealed class LibraryMigrationService
{
    private readonly ILibraryMigrationMediaStore _mediaStore;
    private readonly ILibraryIndexStore _indexStore;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LibraryMigrationService(
        ContentResolver resolver,
        ILibraryIndexStore indexStore,
        MediaStorePlaylistWriter? playlistWriter = null)
        : this(new AndroidLibraryMigrationMediaStore(resolver, playlistWriter), indexStore)
    {
    }

    public LibraryMigrationService(
        ILibraryMigrationMediaStore mediaStore,
        ILibraryIndexStore indexStore)
    {
        _mediaStore = mediaStore ?? throw new ArgumentNullException(nameof(mediaStore));
        _indexStore = indexStore ?? throw new ArgumentNullException(nameof(indexStore));
    }

    public async Task<LibraryMigrationReport> RunAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LibraryMigrationRunner.RunAsync(
                _mediaStore,
                _indexStore,
                TimeProvider.System,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}
#endif
