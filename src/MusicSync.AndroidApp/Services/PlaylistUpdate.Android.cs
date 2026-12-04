#if ANDROID
using Android.Content;
using MusicSync.AndroidApp.Media;

namespace MusicSync.AndroidApp.Services;

/// <summary>Biblioteka <c>Music/MusicSync/All</c> w MediaStore dla aktualizacji playlist.</summary>
public sealed class MediaStorePlaylistTrackLibrary : IPlaylistTrackLibrary
{
    private readonly MediaStoreSaver _saver;

    public MediaStorePlaylistTrackLibrary(ContentResolver resolver)
    {
        _saver = new MediaStoreSaver(resolver ?? throw new ArgumentNullException(nameof(resolver)));
    }

    public async Task<string> SaveTrackAsync(Stream content, string fileName, string mimeType, CancellationToken cancellationToken = default)
    {
        // Saved albo Skipped (ten sam plik już był) — w obu przypadkach plik leży pod zwróconą nazwą.
        var result = await _saver.SaveToLibraryAsync(content, fileName, mimeType, cancellationToken).ConfigureAwait(false);
        return result.FileName;
    }
}

/// <summary>Pliki <c>.m3u8</c> w <c>Music/MusicSync</c> przez <see cref="MediaStorePlaylistWriter"/>.</summary>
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
