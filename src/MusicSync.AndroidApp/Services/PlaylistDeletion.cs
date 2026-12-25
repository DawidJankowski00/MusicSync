using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// What deleting one playlist would do: the playlist entry, and (only when the user chose to delete tracks)
/// the tracks that no other playlist uses and that are not in the playing queue.
/// </summary>
/// <param name="Playlist">The playlist to delete.</param>
/// <param name="TracksToDelete">Library tracks whose files are deleted; empty when tracks are kept.</param>
/// <param name="KeptInOtherPlaylists">Tracks of this playlist kept because another playlist lists them.</param>
/// <param name="KeptBecausePlaying">Tracks kept because they are in the current playback queue.</param>
/// <param name="EntriesToForget">
/// Tracks whose file is also the file of a track that stays (older versions could give two tracks one file):
/// only their index entries go.
/// </param>
public sealed record PlaylistDeletionPlan(
    SyncedPlaylistEntry Playlist,
    IReadOnlyList<LibraryTrackEntry> TracksToDelete,
    int KeptInOtherPlaylists,
    int KeptBecausePlaying,
    IReadOnlyList<LibraryTrackEntry>? EntriesToForget = null);

public enum PlaylistDeletionOutcome
{
    /// <summary>The playlist was removed from the index and its .m3u8 file deleted.</summary>
    Deleted,

    /// <summary>The playlist is not in the index (already deleted).</summary>
    NotFound,

    /// <summary>A playlist update is running; nothing was changed.</summary>
    Busy,

    /// <summary>Deleting the .m3u8 file or saving the index failed; nothing was changed.</summary>
    Failed
}

/// <summary>Result of deleting a playlist.</summary>
/// <param name="TracksDeleted">Track files actually deleted from <c>Music/MusicSync/All</c>.</param>
/// <param name="TracksNotDeleted">Tracks chosen for deletion whose files Android did not let the app delete.</param>
public sealed record PlaylistDeletionResult(
    PlaylistDeletionOutcome Outcome,
    string Name,
    int TracksDeleted = 0,
    int TracksNotDeleted = 0,
    int KeptInOtherPlaylists = 0,
    int KeptBecausePlaying = 0,
    string? Error = null);

/// <summary>
/// Pure decision rules for deleting a playlist. Without the "delete tracks" choice nothing but the playlist goes;
/// with it, only tracks that are in no other playlist and not in the playing queue are deleted.
/// </summary>
public static class PlaylistDeletion
{
    public static PlaylistDeletionPlan? Plan(
        LibraryIndex index,
        string? playlistUrl,
        bool deleteTracks,
        IReadOnlyCollection<string>? playingTrackIds = null)
    {
        ArgumentNullException.ThrowIfNull(index);
        var playlist = index.FindPlaylistByUrl(playlistUrl);
        if (playlist is null)
        {
            return null;
        }

        var normalizedUrl = LibraryIndex.NormalizePlaylistUrl(playlist.Url);
        var usedElsewhere = new HashSet<string>(StringComparer.Ordinal);
        foreach (var other in index.Playlists)
        {
            if (string.Equals(LibraryIndex.NormalizePlaylistUrl(other.Url), normalizedUrl, StringComparison.Ordinal))
            {
                continue;
            }

            usedElsewhere.UnionWith(other.TrackIds);
        }

        var playing = new HashSet<string>(
            playingTrackIds?.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()) ?? [],
            StringComparer.Ordinal);

        var toDelete = new List<LibraryTrackEntry>();
        var keptElsewhere = 0;
        var keptPlaying = 0;
        foreach (var trackId in playlist.TrackIds.Distinct(StringComparer.Ordinal))
        {
            if (usedElsewhere.Contains(trackId))
            {
                keptElsewhere++;
            }
            else if (!index.TryGetTrack(trackId, out var track) || track is null)
            {
                // Listed in the playlist but never downloaded: there is no file to delete.
            }
            else if (playing.Contains(trackId))
            {
                keptPlaying++;
            }
            else
            {
                toDelete.Add(track);
            }
        }

        var deletedIds = toDelete.Select(track => track.TrackId).ToHashSet(StringComparer.Ordinal);
        var filesInUse = index.Tracks.Values
            .Where(track => !deletedIds.Contains(track.TrackId))
            .Select(track => track.FileName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sharingFile = toDelete.Where(track => filesInUse.Contains(track.FileName)).ToList();
        toDelete.RemoveAll(sharingFile.Contains);

        return deleteTracks
            ? new PlaylistDeletionPlan(playlist, toDelete, keptElsewhere, keptPlaying, sharingFile)
            : new PlaylistDeletionPlan(playlist, [], 0, 0);
    }

    /// <summary>The user-facing message after a deletion (or a refusal).</summary>
    public static string Describe(PlaylistDeletionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var text = result.Outcome switch
        {
            PlaylistDeletionOutcome.Deleted => result.TracksDeleted > 0 || result.TracksNotDeleted > 0
                ? Text.Format(Sync.PlaylistDeletedWithTracks, result.Name, result.TracksDeleted)
                : Text.Format(Sync.PlaylistDeleted, result.Name),
            PlaylistDeletionOutcome.NotFound => Text.Format(Sync.PlaylistDeleteNotFound, result.Name),
            PlaylistDeletionOutcome.Busy => Sync.PlaylistDeleteBusy,
            _ => Text.Format(Sync.PlaylistDeleteFailed, result.Name, result.Error ?? string.Empty)
        };

        if (result.Outcome != PlaylistDeletionOutcome.Deleted)
        {
            return text;
        }

        if (result.KeptBecausePlaying > 0)
        {
            text += " " + Text.Format(Sync.PlaylistDeleteKeptPlaying, result.KeptBecausePlaying);
        }

        if (result.TracksNotDeleted > 0)
        {
            text += " " + Text.Format(Sync.PlaylistDeleteTracksNotDeleted, result.TracksNotDeleted);
        }

        return text;
    }
}
