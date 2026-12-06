using Android.Content;
using Android.Media;
using MusicSync.AndroidApp.Services.Player;

namespace MusicSync.AndroidApp.Playback;

/// <summary>
/// Okładka z tagów pliku (ID3 APIC itp.) przez <see cref="MediaMetadataRetriever"/>; gdy jej brak —
/// kolor zastępczy i monogram z <see cref="CoverArtFallback"/>. Okładka playlisty to okładka jej
/// pierwszego utworu, który ją ma (sprawdzane najwyżej kilka pierwszych utworów).
/// </summary>
public sealed class AndroidCoverArtSource : ICoverArtSource
{
    private const int PlaylistProbeLimit = 4;

    private readonly Context _context;
    private readonly FallbackCoverArtSource _fallback = new();

    public AndroidCoverArtSource(Context context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<CoverArtResult> GetTrackCoverAsync(PlayerTrack track, CancellationToken cancellationToken = default)
    {
        var fallback = await _fallback.GetTrackCoverAsync(track, cancellationToken).ConfigureAwait(false);
        if (!track.IsPlayable)
        {
            return fallback;
        }

        var bytes = await Task.Run(() => ReadEmbeddedPicture(track.FilePath), cancellationToken).ConfigureAwait(false);
        return bytes is { Length: > 0 }
            ? fallback with { ImageBytes = bytes, MimeType = DetectMimeType(bytes) }
            : fallback;
    }

    public async Task<CoverArtResult> GetPlaylistCoverAsync(PlayerPlaylist playlist, CancellationToken cancellationToken = default)
    {
        var fallback = await _fallback.GetPlaylistCoverAsync(playlist, cancellationToken).ConfigureAwait(false);
        foreach (var track in playlist.PlayableTracks.Take(PlaylistProbeLimit))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = await Task.Run(() => ReadEmbeddedPicture(track.FilePath), cancellationToken).ConfigureAwait(false);
            if (bytes is { Length: > 0 })
            {
                return fallback with { ImageBytes = bytes, MimeType = DetectMimeType(bytes) };
            }
        }

        return fallback;
    }

    private byte[]? ReadEmbeddedPicture(string fileUri)
    {
        if (string.IsNullOrWhiteSpace(fileUri))
        {
            return null;
        }

        using var retriever = new MediaMetadataRetriever();
        try
        {
            if (fileUri.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                retriever.SetDataSource(_context, Android.Net.Uri.Parse(fileUri)!);
            }
            else
            {
                retriever.SetDataSource(fileUri);
            }

            return retriever.GetEmbeddedPicture();
        }
        catch (Exception ex) when (ex is Java.Lang.RuntimeException or Java.Lang.IllegalArgumentException or IOException)
        {
            // Plik bez tagów albo uszkodzony: okładka zastępcza zamiast awarii.
            return null;
        }
        finally
        {
            retriever.Release();
        }
    }

    private static string DetectMimeType(byte[] bytes) =>
        bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            ? "image/png"
            : "image/jpeg";
}
