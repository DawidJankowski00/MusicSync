using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Wyłuskuje zwalidowane linki Spotify (<c>open.spotify.com</c>) z tekstu przekazanego przez systemowe „Udostępnij”.
/// </summary>
public static partial class ShareLinkParser
{
    private static readonly HashSet<string> SupportedResourceTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "track",
        "album",
        "playlist",
        "artist"
    };

    private static readonly char[] TrailingPunctuation = ['.', ',', ';', ':', '!', '?', ')', ']', '}'];

    [GeneratedRegex(@"https?://[^\s<>""'`]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlCandidateRegex();

    [GeneratedRegex(@"^intl-[a-zA-Z0-9-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex IntlPrefixRegex();

    [GeneratedRegex(@"^[A-Za-z0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ResourceIdRegex();

    public static string? ExtractSpotifyUrl(string? sharedText) =>
        TryExtractSpotifyUrl(sharedText, out var url) ? url : null;

    public static bool TryExtractSpotifyUrl(string? sharedText, [NotNullWhen(true)] out string? url)
    {
        url = null;
        if (string.IsNullOrWhiteSpace(sharedText))
        {
            return false;
        }

        foreach (Match match in UrlCandidateRegex().Matches(sharedText))
        {
            var cleaned = match.Value.TrimEnd(TrailingPunctuation);
            if (!Uri.TryCreate(cleaned, UriKind.Absolute, out var uri))
            {
                continue;
            }

            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            {
                continue;
            }

            if (!string.Equals(uri.Host, "open.spotify.com", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!IsSupportedSpotifyResourcePath(uri.AbsolutePath))
            {
                continue;
            }

            url = uri.AbsoluteUri;
            return true;
        }

        return false;
    }

    private static bool IsSupportedSpotifyResourcePath(string absolutePath)
    {
        var segments = absolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2)
        {
            return false;
        }

        var index = IntlPrefixRegex().IsMatch(segments[0]) ? 1 : 0;
        if (segments.Length - index < 2)
        {
            return false;
        }

        return SupportedResourceTypes.Contains(segments[index]) &&
               ResourceIdRegex().IsMatch(segments[index + 1]);
    }
}
