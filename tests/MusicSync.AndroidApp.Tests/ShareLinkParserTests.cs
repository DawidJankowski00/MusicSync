using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp.Tests;

public sealed class ShareLinkParserTests
{
    [Theory]
    [InlineData(
        "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M",
        "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M")]
    [InlineData(
        "Posłuchaj tej playlisty:\nhttps://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M?si=abc123&pt=xyz",
        "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M?si=abc123&pt=xyz")]
    [InlineData(
        "Świetny album (https://open.spotify.com/album/1ATL5GLyefJaxhQzSPVrLX?si=foo).",
        "https://open.spotify.com/album/1ATL5GLyefJaxhQzSPVrLX?si=foo")]
    [InlineData(
        "Polecam utwór: https://open.spotify.com/intl-pl/track/4cOdK2wGLETKBW3PvgPWqT!",
        "https://open.spotify.com/intl-pl/track/4cOdK2wGLETKBW3PvgPWqT")]
    [InlineData(
        "https://open.spotify.com/artist/06HL4z0CvFAxyc27GXpf02",
        "https://open.spotify.com/artist/06HL4z0CvFAxyc27GXpf02")]
    public void ExtractSpotifyUrl_returns_validated_url_for_supported_links(string sharedText, string expectedUrl)
    {
        var actual = ShareLinkParser.ExtractSpotifyUrl(sharedText);

        Assert.Equal(expectedUrl, actual);
        Assert.True(ShareLinkParser.TryExtractSpotifyUrl(sharedText, out var triedUrl));
        Assert.Equal(expectedUrl, triedUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Zwykły tekst bez żadnego odnośnika")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://evil-open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT")]
    [InlineData("https://open.spotify.com.evil.com/track/4cOdK2wGLETKBW3PvgPWqT")]
    [InlineData("https://evil.example/?next=https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT")]
    [InlineData("https://open.spotify.com/")]
    [InlineData("https://open.spotify.com/search")]
    [InlineData("https://open.spotify.com/track/")]
    public void ExtractSpotifyUrl_returns_null_when_no_valid_spotify_link_is_present(string? sharedText)
    {
        Assert.Null(ShareLinkParser.ExtractSpotifyUrl(sharedText));
        Assert.False(ShareLinkParser.TryExtractSpotifyUrl(sharedText, out var url));
        Assert.Null(url);
    }
}
