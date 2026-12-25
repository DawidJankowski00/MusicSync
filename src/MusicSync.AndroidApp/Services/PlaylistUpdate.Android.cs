#if ANDROID
using Android.Content;
using Android.Provider;
using MusicSync.AndroidApp.Media;
using MusicSync.AndroidApp.Playback;

namespace MusicSync.AndroidApp.Services;

/// <summary>The <c>Music/MusicSync/All</c> library in MediaStore for playlist updates and deletion.</summary>
public sealed class MediaStorePlaylistTrackLibrary : IPlaylistTrackLibrary
{
    private const int DeleteRequestCode = 0x4D53;

    private readonly ContentResolver _resolver;
    private readonly MediaStoreSaver _saver;

    public MediaStorePlaylistTrackLibrary(ContentResolver resolver)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _saver = new MediaStoreSaver(_resolver);
    }

    public async Task<string> SaveTrackAsync(Stream content, string fileName, string mimeType, CancellationToken cancellationToken = default)
    {
        // Saved or Skipped (the same file was already there): either way the file is under the returned name.
        var result = await _saver.SaveToLibraryAsync(content, fileName, mimeType, cancellationToken).ConfigureAwait(false);
        return result.FileName;
    }

    public async Task<IReadOnlyCollection<string>> DeleteTracksAsync(
        IReadOnlyCollection<string> fileNames,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileNames);
        var collection = MediaStore.Audio.Media.GetContentUri(MediaStore.VolumeExternal)!;
        var relativePath = MediaStoreNames.BuildRelativePath(LibraryIndex.DefaultLibrarySubfolder);
        var names = fileNames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // Files this installation saved are deleted directly; files of an earlier installation need the user's consent.
        var foreign = new List<Android.Net.Uri>();
        foreach (var fileName in names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var id in FindRows(collection, relativePath, fileName))
            {
                var uri = ContentUris.WithAppendedId(collection, id)!;
                try
                {
                    _resolver.Delete(uri, null, null);
                }
                catch (Java.Lang.SecurityException)
                {
                    foreign.Add(uri);
                }
            }
        }

        if (foreign.Count > 0 && OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            await AskUserToDeleteAsync(foreign, cancellationToken).ConfigureAwait(false);
        }

        // A file is gone when MediaStore no longer lists it (deleted now, by the user's consent, or missing before).
        return names.Where(name => FindRows(collection, relativePath, name).Count == 0).ToList();
    }

    public Task<IReadOnlyCollection<string>?> FindMissingAsync(
        IReadOnlyCollection<string> fileNames,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileNames);

        // Without the permission MediaStore lists only files saved by this installation; the others would look deleted.
        if (new AndroidMediaPermission(Android.App.Application.Context).Check() != MediaPermissionStatus.Granted ||
            Android.OS.Environment.ExternalStorageState != Android.OS.Environment.MediaMounted)
        {
            return Task.FromResult<IReadOnlyCollection<string>?>(null);
        }

        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cursor = _resolver.Query(
            MediaStore.Audio.Media.GetContentUri(MediaStore.VolumeExternal)!,
            [MediaStore.Audio.Media.InterfaceConsts.DisplayName],
            $"{MediaStore.Audio.Media.InterfaceConsts.RelativePath} = ?",
            [MediaStoreNames.BuildRelativePath(LibraryIndex.DefaultLibrarySubfolder)],
            null))
        {
            if (cursor is null)
            {
                return Task.FromResult<IReadOnlyCollection<string>?>(null);
            }

            while (cursor.MoveToNext())
            {
                if (!cursor.IsNull(0) && cursor.GetString(0) is { } name)
                {
                    listed.Add(name);
                }
            }
        }

        // MediaStore can lose entries for a while (its data cleared, a rescan running), so a file it does not list
        // must also be gone from the disk.
        var folder = Path.Combine(
            Android.OS.Environment.ExternalStorageDirectory!.AbsolutePath,
            MediaStoreNames.LibraryFolder,
            LibraryIndex.DefaultLibrarySubfolder);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyCollection<string>?>(
            fileNames.Where(name => !listed.Contains(name) && !File.Exists(Path.Combine(folder, name))).ToList());
    }

    /// <summary>
    /// Shows Android's "Allow MusicSync to delete these files?" dialog (MediaStore.createDeleteRequest) and waits
    /// until the app is back in front, which happens after the user answers either way.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("android30.0")]
    private async Task AskUserToDeleteAsync(List<Android.Net.Uri> uris, CancellationToken cancellationToken)
    {
        var request = MediaStore.CreateDeleteRequest(_resolver, uris);
        var paused = false;
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnStateChanged(object? sender, Microsoft.Maui.ApplicationModel.ActivityStateChangedEventArgs e)
        {
            if (e.State == Microsoft.Maui.ApplicationModel.ActivityState.Paused)
            {
                paused = true;
            }
            else if (e.State == Microsoft.Maui.ApplicationModel.ActivityState.Resumed && paused)
            {
                answered.TrySetResult();
            }
        }

        Microsoft.Maui.ApplicationModel.Platform.ActivityStateChanged += OnStateChanged;
        try
        {
            var started = await Microsoft.Maui.ApplicationModel.MainThread.InvokeOnMainThreadAsync(() =>
            {
                var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
                if (activity is null || request?.IntentSender is null)
                {
                    return false;
                }

                activity.StartIntentSenderForResult(request.IntentSender, DeleteRequestCode, null, 0, 0, 0);
                return true;
            }).ConfigureAwait(false);
            if (started)
            {
                await answered.Task.WaitAsync(TimeSpan.FromMinutes(10), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (TimeoutException)
        {
            // No answer: the files that are still there are reported as not deleted.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Android.Util.Log.Warn("MusicSyncPlaylists", $"Delete consent dialog failed: {ex.Message}");
        }
        finally
        {
            Microsoft.Maui.ApplicationModel.Platform.ActivityStateChanged -= OnStateChanged;
        }
    }

    private List<long> FindRows(Android.Net.Uri collection, string relativePath, string fileName)
    {
        var ids = new List<long>();
        using var cursor = _resolver.Query(
            collection,
            [MediaStore.Audio.Media.InterfaceConsts.Id],
            $"{MediaStore.Audio.Media.InterfaceConsts.RelativePath} = ? AND {MediaStore.Audio.Media.InterfaceConsts.DisplayName} = ?",
            [relativePath, fileName],
            null);
        while (cursor is not null && cursor.MoveToNext())
        {
            ids.Add(cursor.GetLong(0));
        }

        return ids;
    }
}

/// <summary>Playlist <c>.m3u8</c> files in <c>Music/MusicSync</c> through <see cref="MediaStorePlaylistWriter"/>.</summary>
public sealed class MediaStorePlaylistFileStore : IPlaylistFileStore
{
    private readonly MediaStorePlaylistWriter _writer;

    public MediaStorePlaylistFileStore(ContentResolver resolver)
    {
        _writer = new MediaStorePlaylistWriter(resolver ?? throw new ArgumentNullException(nameof(resolver)));
    }

    public async Task<string> WriteAsync(string fileName, string content, CancellationToken cancellationToken = default) =>
        (await _writer.WriteAsync(fileName, content, cancellationToken).ConfigureAwait(false)).FileName;

    public Task DeleteAsync(string fileName, CancellationToken cancellationToken = default)
    {
        _writer.Delete(fileName);
        return Task.CompletedTask;
    }
}
#endif
