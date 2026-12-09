using MusicSync.AndroidApp.Resources.Strings;
namespace MusicSync.AndroidApp.ViewModels;

/// <summary>
/// Checks and normalizes the PC server address typed in Settings. The REST client appends <c>api/...</c>
/// paths to the base address, so only a bare http(s) address with host and port is accepted: no path,
/// query, fragment or login data.
/// </summary>
public static class SettingsUrlValidator
{
    public static string EmptyMessage => Settings.UrlEmpty;

    public static string InvalidMessage => Settings.UrlInvalid;

    public static string NotBaseAddressMessage => Settings.UrlHasExtras;

    /// <summary>
    /// Returns <c>true</c> when the address is valid; <paramref name="normalized"/> is the address without the
    /// trailing slash (for example <c>http://192.168.1.10:5222</c>), ready for <c>SyncApiClient</c>.
    /// </summary>
    public static bool TryNormalizeServerUrl(string? input, out string normalized, out string error)
    {
        normalized = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = EmptyMessage;
            return false;
        }

        var trimmed = input.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            error = InvalidMessage;
            return false;
        }

        // A base address with a path (such as /api) breaks how SyncApiClient appends endpoints,
        // and login data in the URL would end up in logs and in the browser history.
        if (!string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            error = NotBaseAddressMessage;
            return false;
        }

        normalized = uri.GetLeftPart(UriPartial.Authority);
        error = string.Empty;
        return true;
    }
}
