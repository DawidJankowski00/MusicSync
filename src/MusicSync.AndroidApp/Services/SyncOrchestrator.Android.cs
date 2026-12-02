#if ANDROID
using Android.Content;
using Android.Provider;
using MusicSync.AndroidApp.Media;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Biblioteka utworów na telefonie: <c>Music/MusicSync/{folder}</c> w MediaStore. Zapis idzie przez
/// <see cref="MediaStoreSaver"/> (IS_PENDING, deduplikacja, bezpieczne nazwy); sprawdzenie przed pobraniem
/// używa tych samych reguł nazw, żeby nie ściągać z PC utworu, który już jest w telefonie.
/// </summary>
public sealed class MediaStoreTrackLibrary : ITrackLibrary
{
    private readonly ContentResolver _resolver;
    private readonly MediaStoreSaver _saver;

    public MediaStoreTrackLibrary(ContentResolver resolver)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _saver = new MediaStoreSaver(resolver);
    }

    public Task<bool> ContainsAsync(string? folderName, string fileName, long sizeBytes, CancellationToken cancellationToken = default)
    {
        var collection = MediaStore.Audio.Media.ExternalContentUri;
        if (collection is null)
        {
            return Task.FromResult(false);
        }

        var projection = new[] { MediaStore.Audio.Media.InterfaceConsts.Size };
        var selection =
            $"{MediaStore.Audio.Media.InterfaceConsts.RelativePath} = ? AND {MediaStore.Audio.Media.InterfaceConsts.DisplayName} = ?";
        string[] args = [MediaStoreNames.BuildRelativePath(folderName), MediaStoreNames.SanitizeFileName(fileName)];

        using var cursor = _resolver.Query(collection, projection, selection, args, null);
        while (cursor is not null && cursor.MoveToNext())
        {
            if (!cursor.IsNull(0) && cursor.GetLong(0) == sizeBytes)
            {
                return Task.FromResult(true);
            }
        }

        return Task.FromResult(false);
    }

    public async Task<bool> SaveAsync(Stream content, string? folderName, string fileName, string mimeType, CancellationToken cancellationToken = default)
    {
        var result = await _saver.SaveAsync(content, folderName, fileName, mimeType, cancellationToken).ConfigureAwait(false);
        return result.Saved;
    }
}
#endif
