using System.Security.Cryptography;
using System.Text;
using MusicSync.AndroidApp.Media;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Generuje bezpieczne nazwy i treść playlist <c>.m3u8</c> (UTF-8 bez BOM) ze ścieżkami względnymi
/// do folderu wspólnej biblioteki (<c>All/&lt;plik&gt;</c>) w <c>Music/MusicSync</c>.
/// </summary>
public static class M3uWriter
{
    public const string PlaylistExtension = ".m3u8";

    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string BuildPlaylistFileName(string? playlistName) =>
        MediaStoreNames.SanitizeFolderName(playlistName) + PlaylistExtension;

    /// <summary>
    /// Buduje bezpieczną i deterministyczną nazwę pliku <c>.m3u8</c>, unikając kolizji dwóch różnych playlist
    /// o tej samej nazwie (np. prywatnej i redakcyjnej „Chill”) przez dopisanie krótkiego sufiksu z ID/adresu URL.
    /// </summary>
    public static string BuildPlaylistFileName(
        string? playlistName,
        string? playlistUrlOrId,
        IEnumerable<string>? existingFileNames = null)
    {
        var baseName = MediaStoreNames.SanitizeFolderName(playlistName);
        var candidate = baseName + PlaylistExtension;

        if (existingFileNames is null)
        {
            return candidate;
        }

        var taken = new HashSet<string>(
            existingFileNames.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()),
            StringComparer.OrdinalIgnoreCase);

        if (!taken.Contains(candidate))
        {
            return candidate;
        }

        var normalized = LibraryIndex.NormalizePlaylistUrl(playlistUrlOrId);
        var shortId = ExtractShortPlaylistId(normalized);
        if (!string.IsNullOrEmpty(shortId))
        {
            var withId = $"{baseName} ({shortId}){PlaylistExtension}";
            if (!taken.Contains(withId))
            {
                return withId;
            }
        }

        if (!string.IsNullOrEmpty(normalized))
        {
            var hash = ComputeShortHash(normalized);
            var withHash = $"{baseName} ({hash}){PlaylistExtension}";
            if (!taken.Contains(withHash))
            {
                return withHash;
            }
        }

        var counter = 2;
        while (true)
        {
            var numbered = $"{baseName} ({counter}){PlaylistExtension}";
            if (!taken.Contains(numbered))
            {
                return numbered;
            }

            counter++;
        }
    }

    /// <summary>
    /// Wyznacza nazwę pliku <c>.m3u8</c> dla danej playlisty na tle pozostałych playlist zapisanych w indeksie,
    /// aby uniknąć nadpisywania plików innych playlist o tej samej nazwie.
    /// </summary>
    public static string ResolvePlaylistFileName(LibraryIndex index, string playlistUrl, string? playlistName)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentException.ThrowIfNullOrWhiteSpace(playlistUrl);

        var normalizedUrl = LibraryIndex.NormalizePlaylistUrl(playlistUrl);
        var taken = index.Playlists
            .Where(p => !string.Equals(LibraryIndex.NormalizePlaylistUrl(p.Url), normalizedUrl, StringComparison.Ordinal))
            .Select(p => !string.IsNullOrWhiteSpace(p.FileName) ? p.FileName : BuildPlaylistFileName(p.Name));

        return BuildPlaylistFileName(playlistName, normalizedUrl, taken);
    }

    private static string ExtractShortPlaylistId(string? normalizedUrlOrId)
    {
        if (string.IsNullOrWhiteSpace(normalizedUrlOrId))
        {
            return string.Empty;
        }

        var source = normalizedUrlOrId.Trim();
        var markerIndex = source.LastIndexOf("/playlist/", StringComparison.OrdinalIgnoreCase);
        if (markerIndex >= 0)
        {
            source = source[(markerIndex + "/playlist/".Length)..];
        }

        var chars = source.TakeWhile(char.IsAsciiLetterOrDigit).Take(6).ToArray();
        return chars.Length > 0 ? new string(chars) : string.Empty;
    }

    private static string ComputeShortHash(string value)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hashBytes)[..8].ToLowerInvariant();
    }

    public static string BuildRelativeTrackPath(
        string fileName,
        string librarySubfolder = LibraryIndex.DefaultLibrarySubfolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var safeFolder = MediaStoreNames.SanitizeFolderName(librarySubfolder);
        var safeFileName = MediaStoreNames.SanitizeFileName(fileName);
        return $"{safeFolder}/{safeFileName}";
    }

    public static string FormatForPlaylist(
        LibraryIndex index,
        IReadOnlyList<string> orderedTrackIds,
        string librarySubfolder = LibraryIndex.DefaultLibrarySubfolder)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(orderedTrackIds);

        var resolvedTracks = new List<LibraryTrackEntry>(orderedTrackIds.Count);
        foreach (var trackId in orderedTrackIds)
        {
            if (index.TryGetTrack(trackId, out var entry) && entry is not null)
            {
                resolvedTracks.Add(entry);
            }
        }

        return Format(resolvedTracks, librarySubfolder);
    }

    public static string Format(
        IEnumerable<LibraryTrackEntry> tracks,
        string librarySubfolder = LibraryIndex.DefaultLibrarySubfolder)
    {
        ArgumentNullException.ThrowIfNull(tracks);

        var builder = new StringBuilder();
        builder.Append("#EXTM3U\n");

        foreach (var track in tracks)
        {
            if (track is null || string.IsNullOrWhiteSpace(track.FileName))
            {
                continue;
            }

            var duration = track.DurationSeconds is >= 0 ? track.DurationSeconds.Value : -1;
            var label = BuildDisplayLabel(track);
            var relativePath = BuildRelativeTrackPath(track.FileName, librarySubfolder);

            builder.Append("#EXTINF:")
                .Append(duration)
                .Append(',')
                .Append(label)
                .Append('\n')
                .Append(relativePath)
                .Append('\n');
        }

        return builder.ToString();
    }

    public static byte[] EncodeUtf8(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Utf8WithoutBom.GetBytes(content);
    }

    private static string BuildDisplayLabel(LibraryTrackEntry track)
    {
        var artistsText = track.Artists is { Count: > 0 }
            ? SanitizeDirectiveText(string.Join(", ", track.Artists.Where(a => !string.IsNullOrWhiteSpace(a))))
            : string.Empty;
        var titleText = SanitizeDirectiveText(track.Title);

        if (!string.IsNullOrEmpty(artistsText) && !string.IsNullOrEmpty(titleText))
        {
            return $"{artistsText} - {titleText}";
        }

        if (!string.IsNullOrEmpty(titleText))
        {
            return titleText;
        }

        return SanitizeDirectiveText(Path.GetFileNameWithoutExtension(track.FileName));
    }

    private static string SanitizeDirectiveText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        foreach (var ch in value.Trim())
        {
            builder.Append(ch is '\r' or '\n' || char.IsControl(ch) ? ' ' : ch);
        }

        return builder.ToString().Trim();
    }
}
