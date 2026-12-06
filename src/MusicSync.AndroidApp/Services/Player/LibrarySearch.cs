using System.Globalization;
using System.Text;

namespace MusicSync.AndroidApp.Services.Player;

/// <summary>
/// Pogrupowany wynik wyszukiwania w bibliotece odtwarzacza.
/// </summary>
public sealed record LibrarySearchResult(
    IReadOnlyList<PlayerPlaylist> Playlists,
    IReadOnlyList<PlayerTrack> Tracks)
{
    public static LibrarySearchResult Empty { get; } = new([], []);

    public bool IsEmpty => Playlists.Count == 0 && Tracks.Count == 0;
}

/// <summary>
/// Wyszukiwarka biblioteki bez rozróżniania wielkości liter i znaków diakrytycznych
/// (w tym polskich liter takich jak <c>ł/Ł</c> czy <c>ż/Ż</c>).
/// </summary>
public static class LibrarySearch
{
    /// <summary>
    /// Normalizuje tekst do wyszukiwania: usuwa znaki diakrytyczne, zamienia <c>ł/Ł</c> oraz inne
    /// znaki nierozkładane przez FormD na odpowiedniki ASCII i sprowadza całość do małych liter.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var decomposed = text.Trim().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var previousWasSpace = false;

        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasSpace)
                {
                    builder.Append(' ');
                    previousWasSpace = true;
                }

                continue;
            }

            previousWasSpace = false;
            AppendNormalizedChar(builder, ch);
        }

        return builder.ToString().Trim();
    }

    public static LibrarySearchResult Search(
        PlayerLibrary library,
        string? query,
        bool includeMissingTracks = true)
    {
        ArgumentNullException.ThrowIfNull(library);

        var normalizedQuery = Normalize(query);
        if (normalizedQuery.Length == 0)
        {
            return LibrarySearchResult.Empty;
        }

        var tokens = normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return LibrarySearchResult.Empty;
        }

        var playlists = library.Playlists
            .Select(p => (Playlist: p, NormalizedName: Normalize(p.Name)))
            .Where(item => MatchesAllTokens(item.NormalizedName, tokens))
            .OrderByDescending(item => item.NormalizedName.StartsWith(normalizedQuery, StringComparison.Ordinal))
            .ThenBy(item => item.Playlist.Name, PlayerLibrary.PolishIgnoreCaseComparer)
            .ThenBy(item => item.Playlist.Id, StringComparer.Ordinal)
            .Select(item => item.Playlist)
            .ToList();

        var tracks = library.Tracks
            .Where(t => includeMissingTracks || t.IsPlayable)
            .Select(t => (Track: t, NormalizedTitle: Normalize(t.Title), SearchText: Normalize($"{t.Title} {t.ArtistsDisplay}")))
            .Where(item => MatchesAllTokens(item.SearchText, tokens))
            .OrderByDescending(item => item.Track.IsPlayable)
            .ThenByDescending(item => item.NormalizedTitle.StartsWith(normalizedQuery, StringComparison.Ordinal))
            .ThenBy(item => item.Track.Title, PlayerLibrary.PolishIgnoreCaseComparer)
            .ThenBy(item => item.Track.ArtistsDisplay, PlayerLibrary.PolishIgnoreCaseComparer)
            .ThenBy(item => item.Track.TrackId, StringComparer.Ordinal)
            .Select(item => item.Track)
            .ToList();

        return new LibrarySearchResult(playlists, tracks);
    }

    private static bool MatchesAllTokens(string haystack, string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (!haystack.Contains(token, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static void AppendNormalizedChar(StringBuilder builder, char ch)
    {
        switch (ch)
        {
            case 'ł' or 'Ł':
                builder.Append('l');
                return;
            case 'đ' or 'Đ':
                builder.Append('d');
                return;
            case 'ø' or 'Ø':
                builder.Append('o');
                return;
            case 'ß':
                builder.Append("ss");
                return;
            case 'æ' or 'Æ':
                builder.Append("ae");
                return;
            case 'œ' or 'Œ':
                builder.Append("oe");
                return;
            default:
                builder.Append(char.ToLowerInvariant(ch));
                return;
        }
    }
}
