using MusicSync.AndroidApp.Media;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Chooses the file name of a track in <c>Music/MusicSync/All</c>, so that two different Spotify tracks with the same artist
/// and title (album version and remaster) never share or replace a file.
/// </summary>
public static class PlaylistTrackFileName
{
    /// <summary>
    /// The name to save the track under: its own file when it has one (so a new download replaces it), the name from the PC
    /// when no other track uses it, otherwise that name with the track ID.
    /// </summary>
    public static string Choose(LibraryIndex index, string? trackId, string fileName)
    {
        ArgumentNullException.ThrowIfNull(index);
        var wanted = MediaStoreNames.SanitizeFileName(fileName);
        if (string.IsNullOrWhiteSpace(trackId))
        {
            return wanted;
        }

        var id = trackId.Trim();
        if (index.TryGetTrack(id, out var own) && own is not null &&
            string.Equals(Path.GetExtension(own.FileName), Path.GetExtension(wanted), StringComparison.OrdinalIgnoreCase) &&
            !IsUsedByAnother(index, id, own.FileName))
        {
            return own.FileName;
        }

        return IsUsedByAnother(index, id, wanted) ? AddSuffix(wanted, $" [{id}]") : wanted;
    }

    /// <summary>Whether another track of the index has this file (letter case is ignored, like on the phone's storage).</summary>
    private static bool IsUsedByAnother(LibraryIndex index, string trackId, string fileName) =>
        index.Tracks.Values.Any(track =>
            !string.Equals(track.TrackId, trackId, StringComparison.Ordinal) &&
            string.Equals(track.FileName, fileName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds the suffix before the extension and shortens the name when needed, so the suffix is never cut off.</summary>
    internal static string AddSuffix(string fileName, string suffix)
    {
        var extension = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var room = MediaStoreNames.MaxFileNameLength - suffix.Length - extension.Length;
        if (stem.Length > room)
        {
            stem = stem[..(char.IsHighSurrogate(stem[room - 1]) ? room - 1 : room)].TrimEnd();
        }

        return stem + suffix + extension;
    }
}
