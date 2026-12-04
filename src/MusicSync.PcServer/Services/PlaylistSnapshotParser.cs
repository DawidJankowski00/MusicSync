using System.Text.Json;
using System.Text.RegularExpressions;
using MusicSync.Shared;

namespace MusicSync.PcServer.Services;

/// <summary>Nie udało się odczytać składu playlisty; <see cref="Exception.Message"/> nadaje się dla użytkownika.</summary>
public sealed class PlaylistReadException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// Zamienia plik <c>.spotdl</c> (wynik <c>spotdl save</c>: tablica JSON utworów) na
/// <see cref="PlaylistSnapshotResponse"/>. spotDL zapisuje utwory w kolejności zakończenia wątków, a nie
/// w kolejności playlisty, więc wynik jest sortowany po <c>list_position</c>.
/// </summary>
public static partial class PlaylistSnapshotParser
{
    /// <summary>Nazwa, gdy spotDL nie podał nazwy playlisty (np. pusta playlista).</summary>
    public const string FallbackName = "Playlista";

    /// <summary>Wykonawca, gdy spotDL nie podał żadnego (wiersz #EXTINF w .m3u8 nie może być pusty).</summary>
    public const string UnknownArtist = "Nieznany wykonawca";

    /// <summary>Zwraca adres kanoniczny <c>https://open.spotify.com/playlist/{id}</c> albo <c>null</c>, gdy to nie adres playlisty.</summary>
    public static string? TryGetCanonicalPlaylistUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "open.spotify.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Ścieżka /playlist/{id} albo z prefiksem języka, np. /intl-pl/playlist/{id}.
        var match = PlaylistPathRegex().Match(uri.AbsolutePath);
        return match.Success ? $"https://open.spotify.com/playlist/{match.Groups["id"].Value}" : null;
    }

    /// <summary>Czy tekst jest identyfikatorem Spotify (22 znaki base62).</summary>
    public static bool IsSpotifyId(string? value) => value is not null && SpotifyIdRegex().IsMatch(value);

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
            throw new PlaylistReadException("spotDL zwrócił nieczytelny plik ze składem playlisty.", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new PlaylistReadException("spotDL zwrócił nieoczekiwany format składu playlisty (brak listy utworów).");
            }

            string? name = null;
            var tracks = new List<(int Position, int Index, PlaylistTrackDto Track)>();
            var index = 0;
            foreach (var song in document.RootElement.EnumerateArray())
            {
                if (song.ValueKind != JsonValueKind.Object)
                {
                    throw new PlaylistReadException("spotDL zwrócił nieoczekiwany wpis w składzie playlisty.");
                }

                name ??= NonEmptyString(song, "list_name");
                var position = song.TryGetProperty("list_position", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var pos) ? pos : int.MaxValue;
                tracks.Add((position, index++, ParseTrack(song)));
            }

            var ordered = tracks
                .OrderBy(t => t.Position)
                .ThenBy(t => t.Index)
                .Select(t => t.Track)
                .ToList();

            return new PlaylistSnapshotResponse(canonicalUrl, name ?? FallbackName, ordered);
        }
    }

    private static PlaylistTrackDto ParseTrack(JsonElement song)
    {
        var trackId = NonEmptyString(song, "song_id");
        if (!IsSpotifyId(trackId))
        {
            var label = NonEmptyString(song, "name") ?? "(bez tytułu)";
            throw new PlaylistReadException($"Utwór „{label}” nie ma poprawnego identyfikatora Spotify (song_id).");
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
