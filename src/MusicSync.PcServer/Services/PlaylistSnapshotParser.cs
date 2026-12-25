using System.Text.Json;
using System.Text.RegularExpressions;
using MusicSync.Shared;

using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Resources;

namespace MusicSync.PcServer.Services;

/// <summary>The playlist contents could not be read; <see cref="Exception.Message"/> is meant for the user, in the phone's language.</summary>
public sealed class PlaylistReadException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// Turns a <c>.spotdl</c> file (the result of <c>spotdl save</c>: a JSON array of tracks) into
/// <see cref="PlaylistSnapshotResponse"/>. spotDL saves tracks in the order its threads finish, not
/// in playlist order, so the result is sorted by <c>list_position</c>.
/// </summary>
public static partial class PlaylistSnapshotParser
{
    /// <summary>Artist used when spotDL gave none (an #EXTINF line in .m3u8 cannot be empty). Stored data, not translated.</summary>
    public const string UnknownArtist = "Nieznany wykonawca";

    /// <summary>Returns the canonical address <c>https://open.spotify.com/playlist/{id}</c>, or <c>null</c> when it is not a playlist address.</summary>
    public static string? TryGetCanonicalPlaylistUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "open.spotify.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // A /playlist/{id} path, or one with a language prefix, e.g. /intl-pl/playlist/{id}.
        var match = PlaylistPathRegex().Match(uri.AbsolutePath);
        return match.Success ? $"https://open.spotify.com/playlist/{match.Groups["id"].Value}" : null;
    }

    /// <summary>Whether the text is a Spotify ID (22 base62 characters).</summary>
    public static bool IsSpotifyId(string? value) => value is not null && SpotifyIdRegex().IsMatch(value);

    /// <summary>
    /// Parses the saved file. An empty track list is an error, not contents: spotDL also writes one when it could not
    /// read the tracks, and the phone would take every track off the saved playlist. A missing playlist name is sent
    /// as an empty text, and the phone then keeps the name it has.
    /// </summary>
    /// <exception cref="PlaylistReadException">When the file is unreadable or lists no tracks.</exception>
    public static PlaylistSnapshotResponse Parse(string json, string canonicalUrl)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalUrl);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new PlaylistReadException(ServerMessages.SnapshotUnreadable, ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new PlaylistReadException(ServerMessages.SnapshotNoTrackList);
            }

            string? name = null;
            var tracks = new List<(int Position, int Index, PlaylistTrackDto Track)>();
            var index = 0;
            foreach (var song in document.RootElement.EnumerateArray())
            {
                if (song.ValueKind != JsonValueKind.Object)
                {
                    throw new PlaylistReadException(ServerMessages.SnapshotUnexpectedEntry);
                }

                name ??= NonEmptyString(song, "list_name");
                var position = song.TryGetProperty("list_position", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var pos) ? pos : int.MaxValue;
                tracks.Add((position, index++, ParseTrack(song)));
            }

            if (tracks.Count == 0)
            {
                throw new PlaylistReadException(ServerMessages.SnapshotEmpty);
            }

            var ordered = tracks
                .OrderBy(t => t.Position)
                .ThenBy(t => t.Index)
                .Select(t => t.Track)
                .ToList();

            return new PlaylistSnapshotResponse(canonicalUrl, name ?? string.Empty, ordered);
        }
    }

    private static PlaylistTrackDto ParseTrack(JsonElement song)
    {
        var trackId = NonEmptyString(song, "song_id");
        if (!IsSpotifyId(trackId))
        {
            var label = NonEmptyString(song, "name") ?? ServerMessages.UntitledTrack;
            throw new PlaylistReadException(ServerCulture.Format(ServerMessages.SnapshotTrackWithoutId, label));
        }

        var title = NonEmptyString(song, "name") ?? trackId!;

        var artists = new List<string>();
        if (song.TryGetProperty("artists", out var artistsElement) && artistsElement.ValueKind == JsonValueKind.Array)
        {
            artists.AddRange(artistsElement.EnumerateArray()
                .Where(a => a.ValueKind == JsonValueKind.String)
                .Select(a => a.GetString()!.Trim())
                .Where(a => a.Length > 0));
        }

        if (artists.Count == 0)
        {
            artists.Add(NonEmptyString(song, "artist") ?? UnknownArtist);
        }

        int? duration = song.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number &&
                        d.TryGetDouble(out var seconds) && seconds > 0
            ? (int)Math.Round(seconds)
            : null;

        return new PlaylistTrackDto(trackId!, title, artists, NonEmptyString(song, "album_name"), duration);
    }

    private static string? NonEmptyString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String &&
        value.GetString() is { } text && !string.IsNullOrWhiteSpace(text)
            ? text.Trim()
            : null;

    [GeneratedRegex("^[0-9A-Za-z]{22}$", RegexOptions.CultureInvariant)]
    private static partial Regex SpotifyIdRegex();

    [GeneratedRegex(@"^(?:/intl-[a-z]{2}(?:-[A-Za-z]{2})?)?/playlist/(?<id>[0-9A-Za-z]{22})/?$", RegexOptions.CultureInvariant)]
    private static partial Regex PlaylistPathRegex();
}
