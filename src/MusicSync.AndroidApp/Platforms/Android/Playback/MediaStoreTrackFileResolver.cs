using Android.Content;
using Android.Provider;
using MusicSync.AndroidApp.Media;
using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Services.Player;

namespace MusicSync.AndroidApp.Playback;

/// <summary>
/// Odwzorowuje utwory z indeksu na adresy <c>content://</c> plików w <c>Music/MusicSync/All/</c>.
/// Jedno zapytanie MediaStore na całą bibliotekę; odtwarzacz czyta pliki przez ContentResolver, więc nie
/// potrzeba ścieżek na dysku ani uprawnień do całej pamięci.
/// <para>
/// Bez zgody na odczyt audio MediaStore zwraca tylko pliki zapisane przez tę instalację. Ze zgodą
/// (READ_MEDIA_AUDIO, na Androidzie ≤ 12 READ_EXTERNAL_STORAGE — MS-51) to samo zapytanie zwraca też pliki
/// poprzedniej instalacji lub innych właścicieli w <c>Music/MusicSync/All</c>. Resolver jest tworzony przy
/// każdym wczytaniu biblioteki, więc po przyznaniu zgody wystarczy odświeżyć odtwarzacz.
/// </para>
/// </summary>
public sealed class MediaStoreTrackFileResolver : ITrackFileResolver
{
    private readonly Dictionary<string, string> _uriByFileName;

    private MediaStoreTrackFileResolver(Dictionary<string, string> uriByFileName)
    {
        _uriByFileName = uriByFileName;
    }

    public static MediaStoreTrackFileResolver Load(ContentResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);

        var collection = MediaStore.Audio.Media.GetContentUri(MediaStore.VolumeExternal)
            ?? throw new InvalidOperationException("MediaStore does not expose an audio collection.");
        var relativePath = MediaStoreNames.BuildRelativePath(LibraryIndex.DefaultLibrarySubfolder);
        string[] projection =
        [
            MediaStore.Audio.Media.InterfaceConsts.Id,
            MediaStore.Audio.Media.InterfaceConsts.DisplayName
        ];

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var cursor = resolver.Query(
            collection,
            projection,
            $"{MediaStore.Audio.Media.InterfaceConsts.RelativePath} = ?",
            [relativePath],
            null);
        if (cursor is not null)
        {
            while (cursor.MoveToNext())
            {
                if (cursor.IsNull(0) || cursor.IsNull(1))
                {
                    continue;
                }

                var name = cursor.GetString(1);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    map[name] = ContentUris.WithAppendedId(collection, cursor.GetLong(0)).ToString()!;
                }
            }
        }

        return new MediaStoreTrackFileResolver(map);
    }

    public ResolvedTrackFile Resolve(LibraryTrackEntry track)
    {
        ArgumentNullException.ThrowIfNull(track);
        var fileName = track.FileName?.Trim();
        return !string.IsNullOrEmpty(fileName) && _uriByFileName.TryGetValue(fileName, out var uri)
            ? new ResolvedTrackFile(uri, Exists: true)
            : new ResolvedTrackFile(string.Empty, Exists: false);
    }
}
