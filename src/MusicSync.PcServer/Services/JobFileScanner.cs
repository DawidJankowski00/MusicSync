using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MusicSync.PcServer.Providers;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Skanuje katalog roboczy zadania w poszukiwaniu gotowych plików audio, wylicza ich skróty SHA-256
/// oraz uzupełnia opcjonalne <see cref="TrackFileDto.TrackId"/> z zapisanych plików <c>*.spotdl</c>.
/// </summary>
public static partial class JobFileScanner
{
    private static readonly HashSet<string> AllowedAudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3",
        ".m4a",
        ".flac",
        ".opus",
        ".ogg",
        ".wav",
        ".aac"
    };

    private static readonly char[] ForbiddenFileNameChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];
    private static readonly char[] SpotDlDroppedChars = ['/', '?', '\\', '*', '|', '<', '>'];

    [GeneratedRegex(@"^[A-Za-z0-9]{22}$", RegexOptions.CultureInvariant)]
    private static partial Regex SpotifyTrackIdRegex();

    [GeneratedRegex(@"(?:spotify:track:|https?://open\.spotify\.com/(?:intl-[a-z0-9-]+/)?track/)(?<id>[A-Za-z0-9]{22})", RegexOptions.CultureInvariant)]
    private static partial Regex TrackUrlRegex();

    [GeneratedRegex(@"\[(?<id>[A-Za-z0-9]{22})\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex FileStemBracketIdRegex();

    private sealed record TrackMetadata(
        string TrackId,
        string Title,
        string? PrimaryArtist,
        IReadOnlyList<string> Artists);

    public static async Task<List<TrackFileDto>> ScanAsync(
        string jobDirectory,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? ignoredPaths = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobDirectory);

        if (!Directory.Exists(jobDirectory))
        {
            return [];
        }

        // Before listing the files: the scan runs once, when the engine has ended, also after a cancelled or stopped job.
        var trackMap = SpotDlFileNames.Restore(jobDirectory);
        var files = Directory.EnumerateFiles(jobDirectory, "*", SearchOption.TopDirectoryOnly)
            .Where(path => ignoredPaths is null || !ignoredPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            .Select(path => new FileInfo(path))
            .Where(info => AllowedAudioExtensions.Contains(info.Extension))
            .OrderBy(info => info.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var metadataLookup = LoadTrackMetadataLookup(jobDirectory);

        var result = new List<TrackFileDto>(files.Count);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var stream = File.OpenRead(file.FullName);
            var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            var sha256 = Convert.ToHexStringLower(hash);
            var trackId = trackMap.TryGetValue(file.Name, out var knownId)
                ? knownId
                : ResolveTrackId(file.Name, metadataLookup, files.Count);

            result.Add(new TrackFileDto(file.Name, file.Length, sha256, trackId));
        }

        return result;
    }

    private static TrackLookup LoadTrackMetadataLookup(string jobDirectory)
    {
        var tracks = new List<TrackMetadata>();
        foreach (var path in Directory.EnumerateFiles(jobDirectory, "*.spotdl", SearchOption.TopDirectoryOnly)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var stream = File.OpenRead(path);
                using var doc = JsonDocument.Parse(stream);

                JsonElement songsArray;
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    songsArray = doc.RootElement;
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                         TryGetPropertyIgnoreCase(doc.RootElement, "songs", out var nested) &&
                         nested.ValueKind == JsonValueKind.Array)
                {
                    songsArray = nested;
                }
                else
                {
                    continue;
                }

                foreach (var item in songsArray.EnumerateArray())
                {
                    if (TryParseTrackMetadata(item, out var track))
                    {
                        tracks.Add(track!);
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // Uszkodzony lub niekompletny plik .spotdl nie może przerwać pobierania gotowych utworów.
            }
        }

        return new TrackLookup(tracks);
    }

    private static bool TryParseTrackMetadata(JsonElement item, out TrackMetadata? metadata)
    {
        metadata = null;
        if (item.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var trackId = TryExtractTrackId(item);
        if (trackId is null)
        {
            return false;
        }

        var title = TryReadString(item, "name") ?? TryReadString(item, "title") ?? string.Empty;
        var primaryArtist = TryReadString(item, "artist");
        var artists = new List<string>();
        if (TryGetPropertyIgnoreCase(item, "artists", out var artistsElement) &&
            artistsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in artistsElement.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { } artist && !string.IsNullOrWhiteSpace(artist))
                {
                    artists.Add(artist.Trim());
                }
            }
        }

        if (string.IsNullOrWhiteSpace(primaryArtist) && artists.Count > 0)
        {
            primaryArtist = artists[0];
        }

        metadata = new TrackMetadata(trackId, title.Trim(), primaryArtist?.Trim(), artists);
        return true;
    }

    private static string? TryExtractTrackId(JsonElement item)
    {
        foreach (var field in new[] { "song_id", "track_id", "trackId" })
        {
            var raw = TryReadString(item, field);
            if (!string.IsNullOrWhiteSpace(raw) && SpotifyTrackIdRegex().IsMatch(raw.Trim()))
            {
                return raw.Trim();
            }
        }

        var url = TryReadString(item, "url");
        if (!string.IsNullOrWhiteSpace(url))
        {
            var match = TrackUrlRegex().Match(url);
            if (match.Success)
            {
                return match.Groups["id"].Value;
            }
        }

        return null;
    }

    private static string? TryReadString(JsonElement element, string propertyName) =>
        TryGetPropertyIgnoreCase(element, propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? ResolveTrackId(string fileName, TrackLookup lookup, int audioFileCount)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (lookup.TryMatch(stem, audioFileCount, out var matchedId))
        {
            return matchedId;
        }

        var stemIdMatch = FileStemBracketIdRegex().Match(stem);
        return stemIdMatch.Success ? stemIdMatch.Groups["id"].Value : null;
    }

    private static string NormalizeForComparison(string text, char? forbiddenReplacement)
    {
        var builder = new StringBuilder(text.Length);
        var previousSpace = false;

        foreach (var ch in text.Trim())
        {
            if (Array.IndexOf(ForbiddenFileNameChars, ch) >= 0)
            {
                if (forbiddenReplacement is { } replacement)
                {
                    builder.Append(replacement);
                    previousSpace = false;
                }

                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (!previousSpace)
                {
                    builder.Append(' ');
                    previousSpace = true;
                }

                continue;
            }

            builder.Append(char.ToLowerInvariant(ch));
            previousSpace = false;
        }

        return builder.ToString().Trim();
    }

    // Reguła spotdl/utils/formatter.py (sanitize_string w spotDL 4.6.0):
    // usuwa / ? \ * | < >, zamienia " → ' oraz : → -, a wielokrotne spacje zwija do jednej.
    private static string NormalizeSpotDlStyle(string text)
    {
        var builder = new StringBuilder(text.Length);
        var previousSpace = false;

        foreach (var ch in text.Trim())
        {
            if (Array.IndexOf(SpotDlDroppedChars, ch) >= 0)
            {
                continue;
            }

            var mapped = ch switch
            {
                '"' => '\'',
                ':' => '-',
                _ => ch
            };

            if (char.IsWhiteSpace(mapped))
            {
                if (!previousSpace)
                {
                    builder.Append(' ');
                    previousSpace = true;
                }

                continue;
            }

            builder.Append(char.ToLowerInvariant(mapped));
            previousSpace = false;
        }

        return builder.ToString().Trim();
    }

    private sealed class TrackLookup
    {
        private readonly Dictionary<string, string?> _exact = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string?> _normalized = new(StringComparer.Ordinal);
        private readonly string? _singleTrackId;

        public TrackLookup(IReadOnlyList<TrackMetadata> tracks)
        {
            var distinctIds = tracks.Select(t => t.TrackId).Distinct(StringComparer.Ordinal).ToList();
            _singleTrackId = distinctIds.Count == 1 ? distinctIds[0] : null;

            foreach (var track in tracks)
            {
                foreach (var candidate in BuildCandidateStems(track))
                {
                    AddUnique(_exact, candidate, track.TrackId);
                    AddUnique(_normalized, NormalizeSpotDlStyle(candidate), track.TrackId);
                    AddUnique(_normalized, NormalizeForComparison(candidate, forbiddenReplacement: null), track.TrackId);
                    AddUnique(_normalized, NormalizeForComparison(candidate, forbiddenReplacement: '_'), track.TrackId);
                    AddUnique(_normalized, NormalizeForComparison(candidate, forbiddenReplacement: '-'), track.TrackId);
                }
            }
        }

        public bool TryMatch(string fileStem, int audioFileCount, out string? trackId)
        {
            if (_exact.TryGetValue(fileStem, out trackId) && trackId is not null)
            {
                return true;
            }

            var normStripped = NormalizeForComparison(fileStem, forbiddenReplacement: null);
            if (_normalized.TryGetValue(normStripped, out trackId) && trackId is not null)
            {
                return true;
            }

            if (audioFileCount == 1 && _singleTrackId is not null)
            {
                trackId = _singleTrackId;
                return true;
            }

            trackId = null;
            return false;
        }

        private static IEnumerable<string> BuildCandidateStems(TrackMetadata track)
        {
            if (string.IsNullOrWhiteSpace(track.Title))
            {
                yield break;
            }

            if (!string.IsNullOrWhiteSpace(track.PrimaryArtist))
            {
                yield return $"{track.PrimaryArtist} - {track.Title}";
            }

            if (track.Artists.Count > 1)
            {
                yield return $"{string.Join(", ", track.Artists)} - {track.Title}";
                yield return $"{track.Artists[0]} - {track.Title}";
            }

            yield return track.Title;
        }

        private static void AddUnique(Dictionary<string, string?> map, string key, string value)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            if (!map.TryGetValue(key, out var existing))
            {
                map[key] = value;
            }
            else if (!string.Equals(existing, value, StringComparison.Ordinal))
            {
                // Niejednoznaczne dopasowanie jest odrzucane zamiast zwracać losowy identyfikator.
                map[key] = null;
            }
        }
    }
}
