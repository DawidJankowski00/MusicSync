namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Przekazuje linki Spotify odebrane z systemu Android do widoku głównego (zimny i ciepły start).
/// </summary>
public interface IShareLinkInbox
{
    string? PendingUrl { get; }
    event EventHandler<string>? LinkReceived;
    bool TryPublishSharedText(string? sharedText);
    string? ConsumePendingUrl();
}

/// <summary>
/// Domyślna, bezpieczna wątkowo skrzynka odbiorcza linków Spotify dla aplikacji MAUI.
/// </summary>
public sealed class ShareLinkInbox : IShareLinkInbox
{
    public static ShareLinkInbox Current { get; } = new();

    private readonly Lock _gate = new();
    private string? _pendingUrl;

    public string? PendingUrl
    {
        get
        {
            lock (_gate)
            {
                return _pendingUrl;
            }
        }
    }

    public event EventHandler<string>? LinkReceived;

    public bool TryPublishSharedText(string? sharedText)
    {
        if (!ShareLinkParser.TryExtractSpotifyUrl(sharedText, out var url))
        {
            return false;
        }

        lock (_gate)
        {
            _pendingUrl = url;
        }

        LinkReceived?.Invoke(this, url);
        return true;
    }

    public string? ConsumePendingUrl()
    {
        lock (_gate)
        {
            var url = _pendingUrl;
            _pendingUrl = null;
            return url;
        }
    }
}
