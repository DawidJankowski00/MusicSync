using MusicSync.Shared;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Wynik porównania zapisanej playlisty i stanu biblioteki z aktualnym składem ze Spotify.
/// </summary>
public sealed record PlaylistDiffResult(
    string PlaylistUrl,
    string PlaylistName,
    IReadOnlyList<PlaylistTrackDto> TracksToDownload,
    IReadOnlyList<PlaylistTrackDto> ReusedFromLibrary,
    IReadOnlyList<string> AddedTrackIds,
    IReadOnlyList<string> RemovedTrackIds,
    IReadOnlyList<string> OrderedTrackIds,
    bool OrderChanged,
    bool PlaylistFileChanged);

/// <summary>
/// Oblicza różnicę między zapisaną w <see cref="LibraryIndex"/> playlistą i biblioteką a aktualnym
/// <see cref="PlaylistSnapshotResponse"/>: wyznacza utwory do pobrania, utwory już obecne w bibliotece
/// z innej playlisty (bez ponownego pobierania), usunięcia oraz zmiany kolejności dla pliku <c>.m3u8</c>.
/// </summary>
public static class PlaylistDiff
{
    /// <param name="missingFileNames">
    /// Indexed files that no longer exist on the phone; their tracks are downloaded again. Null or empty = none known.
    /// </param>
    public static PlaylistDiffResult Compute(
        LibraryIndex index,
        PlaylistSnapshotResponse snapshot,
        IReadOnlySet<string>? missingFileNames = null)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshot.Url);

        var normalizedUrl = LibraryIndex.NormalizePlaylistUrl(snapshot.Url);
        var previous = index.FindPlaylistByUrl(normalizedUrl);
        var previousOrdered = previous?.TrackIds ?? [];
        var previousSet = new HashSet<string>(previousOrdered, StringComparer.Ordinal);

        var orderedTrackIds = new List<string>(snapshot.Tracks.Count);
        var snapshotUniqueSet = new HashSet<string>(StringComparer.Ordinal);
        var tracksToDownload = new List<PlaylistTrackDto>();
        var reusedFromLibrary = new List<PlaylistTrackDto>();
        var addedTrackIds = new List<string>();
        var queuedDownloadSet = new HashSet<string>(StringComparer.Ordinal);
        var reusedSet = new HashSet<string>(StringComparer.Ordinal);

        foreach (var track in snapshot.Tracks)
        {
            if (track is null || string.IsNullOrWhiteSpace(track.TrackId))
            {
                continue;
            }

            var id = track.TrackId.Trim();
            orderedTrackIds.Add(id);

            var isFirstInSnapshot = snapshotUniqueSet.Add(id);
            if (!previousSet.Contains(id) && isFirstInSnapshot)
            {
                addedTrackIds.Add(id);
            }

            if (index.TryGetTrack(id, out var stored) && stored is not null &&
                missingFileNames?.Contains(stored.FileName) != true)
            {
                // Utwór już leży w bibliotece (z tej albo innej playlisty): nie pobieramy go drugi raz.
                if (!previousSet.Contains(id) && reusedSet.Add(id))
                {
                    reusedFromLibrary.Add(track);
                }
            }
            else if (queuedDownloadSet.Add(id))
            {
                tracksToDownload.Add(track);
            }
        }

        var removedTrackIds = new List<string>();
        var removedSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prevId in previousOrdered)
        {
            if (!snapshotUniqueSet.Contains(prevId) && removedSet.Add(prevId))
            {
                removedTrackIds.Add(prevId);
            }
        }

        var orderChanged = previous is not null && !previousOrdered.SequenceEqual(orderedTrackIds, StringComparer.Ordinal);
        var nameChanged = previous is not null && !string.Equals(previous.Name, snapshot.Name.Trim(), StringComparison.Ordinal);
        // Gdy brak pliku utworu w bibliotece (np. nieudane wcześniejsze pobieranie), po pobraniu w tym cyklu .m3u8 musi zostać przepisany.
        var playlistFileChanged = previous is null ||
                                  tracksToDownload.Count > 0 ||
                                  addedTrackIds.Count > 0 ||
                                  removedTrackIds.Count > 0 ||
                                  orderChanged ||
                                  nameChanged;

        return new PlaylistDiffResult(
            normalizedUrl,
            snapshot.Name.Trim(),
            tracksToDownload,
            reusedFromLibrary,
            addedTrackIds,
            removedTrackIds,
            orderedTrackIds,
            orderChanged,
            playlistFileChanged);
    }
}
