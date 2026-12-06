using System.Security.Cryptography;
using System.Text;

namespace MusicSync.AndroidApp.Services.Player;

/// <summary>
/// Wynik pobrania okładki utworu lub playlisty wraz z deterministycznym kolorem zastępczym i monogramem.
/// </summary>
public sealed record CoverArtResult(
    byte[]? ImageBytes,
    string? MimeType,
    string FallbackColorHex,
    string FallbackMonogram)
{
    public bool HasImage => ImageBytes is { Length: > 0 };
}

/// <summary>
/// Źródło okładek dla odtwarzacza i widoków playlist. Właściwy odczyt tagów z plików na Androidzie
/// dostarcza moduł silnika odtwarzania; logika domenowa udostępnia deterministyczny wariant zastępczy.
/// </summary>
public interface ICoverArtSource
{
    Task<CoverArtResult> GetTrackCoverAsync(PlayerTrack track, CancellationToken cancellationToken = default);

    Task<CoverArtResult> GetPlaylistCoverAsync(PlayerPlaylist playlist, CancellationToken cancellationToken = default);
}

/// <summary>
/// Deterministyczny generator kolorów zastępczych (bez losowego <c>GetHashCode</c>) i monogramów okładek.
/// </summary>
public static class CoverArtFallback
{
    public const string DefaultMonogram = "♪";

    private static readonly string[] Palette =
    [
        "#E65100",
        "#AD1457",
        "#6A1B9A",
        "#283593",
        "#0277BD",
        "#00695C",
        "#2E7D32",
        "#9E9D24",
        "#EF6C00",
        "#4E342E",
        "#37474F",
        "#C62828"
    ];

    public static string GetFallbackColorHex(string? name)
    {
        var normalized = string.IsNullOrWhiteSpace(name)
            ? string.Empty
            : name.Trim().ToLowerInvariant();
        if (normalized.Length == 0)
        {
            return Palette[0];
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        var index = hash[0] % Palette.Length;
        return Palette[index];
    }

    public static string GetMonogram(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return DefaultMonogram;
        }

        var words = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var letters = new StringBuilder(2);
        foreach (var word in words)
        {
            foreach (var ch in word)
            {
                if (char.IsLetterOrDigit(ch))
                {
                    letters.Append(char.ToUpperInvariant(ch));
                    break;
                }
            }

            if (letters.Length >= 2)
            {
                break;
            }
        }

        return letters.Length == 0 ? DefaultMonogram : letters.ToString();
    }
}

/// <summary>
/// Czysta implementacja <see cref="ICoverArtSource"/> zwracająca deterministyczny kolor zastępczy
/// i monogram, używana w testach jednostkowych oraz jako podkład dla odczytu tagów na urządzeniu.
/// </summary>
public sealed class FallbackCoverArtSource : ICoverArtSource
{
    public Task<CoverArtResult> GetTrackCoverAsync(PlayerTrack track, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(track);
        var key = !string.IsNullOrWhiteSpace(track.Album) ? track.Album : track.Title;
        return Task.FromResult(new CoverArtResult(
            ImageBytes: null,
            MimeType: null,
            FallbackColorHex: CoverArtFallback.GetFallbackColorHex(key),
            FallbackMonogram: CoverArtFallback.GetMonogram(track.Title)));
    }

    public Task<CoverArtResult> GetPlaylistCoverAsync(PlayerPlaylist playlist, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        return Task.FromResult(new CoverArtResult(
            ImageBytes: null,
            MimeType: null,
            FallbackColorHex: CoverArtFallback.GetFallbackColorHex(playlist.Name),
            FallbackMonogram: CoverArtFallback.GetMonogram(playlist.Name)));
    }
}
