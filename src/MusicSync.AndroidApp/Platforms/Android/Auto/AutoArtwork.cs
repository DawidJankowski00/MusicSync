using System.Collections.Concurrent;
using Android.Graphics;
using MusicSync.AndroidApp.Services.Player;

namespace MusicSync.AndroidApp.Auto;

/// <summary>
/// Okładki dla Android Auto: obraz z tagów pliku zmniejszony do małego JPEG-a (pełne okładki ID3 mają
/// często kilkaset KB, a lista w aucie przechodzi przez Binder). Wynik — także brak okładki — jest
/// zapamiętywany, żeby przewijanie listy nie czytało plików ponownie.
/// </summary>
internal sealed class AutoArtwork
{
    private const int MaxEdgePx = 256;
    private const int JpegQuality = 85;

    private readonly ICoverArtSource _covers;
    private readonly ConcurrentDictionary<string, byte[]?> _cache = new(StringComparer.Ordinal);

    public AutoArtwork(ICoverArtSource covers)
    {
        _covers = covers ?? throw new ArgumentNullException(nameof(covers));
    }

    public async Task<byte[]?> GetAsync(BrowseNode node, CancellationToken cancellationToken = default)
    {
        var key = node.Track?.TrackId is { } trackId ? "t:" + trackId : node.Playlist?.Id is { } playlistId ? "p:" + playlistId : null;
        if (key is null)
        {
            return null;
        }

        if (_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        CoverArtResult cover;
        try
        {
            cover = node.Track is { } track
                ? await _covers.GetTrackCoverAsync(track, cancellationToken).ConfigureAwait(false)
                : await _covers.GetPlaylistCoverAsync(node.Playlist!, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Okładka to dodatek: bez niej lista w aucie i tak działa.
            Android.Util.Log.Warn(AutoLibraryCallback.LogTag, $"Okładka dla Android Auto: {ex.Message}");
            return null;
        }

        var small = cover.HasImage ? Downscale(cover.ImageBytes!) : null;
        _cache[key] = small;
        return small;
    }

    private static byte[]? Downscale(byte[] bytes)
    {
        var bounds = new BitmapFactory.Options { InJustDecodeBounds = true };
        BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length, bounds);
        if (bounds.OutWidth <= 0 || bounds.OutHeight <= 0)
        {
            return null;
        }

        var sample = 1;
        while (Math.Max(bounds.OutWidth, bounds.OutHeight) / (sample * 2) >= MaxEdgePx)
        {
            sample *= 2;
        }

        using var decoded = BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length, new BitmapFactory.Options { InSampleSize = sample });
        if (decoded is null)
        {
            return null;
        }

        var scale = Math.Min(1.0, (double)MaxEdgePx / Math.Max(decoded.Width, decoded.Height));
        using var scaled = scale < 1.0
            ? Bitmap.CreateScaledBitmap(decoded, Math.Max(1, (int)(decoded.Width * scale)), Math.Max(1, (int)(decoded.Height * scale)), filter: true)!
            : decoded;
        using var output = new MemoryStream();
        scaled.Compress(Bitmap.CompressFormat.Jpeg!, JpegQuality, output);
        return output.ToArray();
    }
}
