using System.Net;
using System.Net.Sockets;
using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray.Forms;

/// <summary>
/// Buduje i waliduje URI parowania <c>musicsync://pair?url=…&amp;key=…</c> wyświetlane jako kod QR
/// w oknie konfiguracji serwera PC. Dozwolone są wyłącznie adresy prywatnej sieci LAN (RFC 1918)
/// oraz Tailscale (<c>100.64.0.0/10</c>) po HTTP i niepusty klucz API bez białych znaków.
/// </summary>
internal static class PairingUriBuilder
{
    public const string Scheme = "musicsync";
    public const string Host = "pair";
    public const int MaxKeyLength = 256;

    public static bool TryBuild(
        string? serverUrl,
        string? apiKey,
        out string pairingUri,
        out string? error)
    {
        pairingUri = string.Empty;

        if (!TryNormalizeAllowedServerUrl(serverUrl, out var normalizedUrl, out error))
        {
            return false;
        }

        if (!TryValidateApiKey(apiKey, out var trimmedKey, out error))
        {
            return false;
        }

        pairingUri = $"{Scheme}://{Host}?url={Uri.EscapeDataString(normalizedUrl)}&key={Uri.EscapeDataString(trimmedKey)}";
        error = null;
        return true;
    }

    public static bool IsAllowedPairingAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        // RFC 1918: 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16
        if (bytes[0] == 10)
        {
            return true;
        }

        if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
        {
            return true;
        }

        if (bytes[0] == 192 && bytes[1] == 168)
        {
            return true;
        }

        // Tailscale CGNAT: 100.64.0.0/10 (100.64.0.0 – 100.127.255.255)
        return bytes[0] == 100 && (bytes[1] & 0xC0) == 64;
    }

    private static bool TryNormalizeAllowedServerUrl(
        string? serverUrl,
        out string normalizedUrl,
        out string? error)
    {
        normalizedUrl = string.Empty;

        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            error = TrayStrings.Get("Pairing_NoAddress");
            return false;
        }

        var trimmed = serverUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            error = TrayStrings.Get("Pairing_InvalidHttpUrl");
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) ||
            (uri.AbsolutePath is not "" and not "/") ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            uri.Port is < 1 or > 65535)
        {
            error = TrayStrings.Get("Pairing_UrlExtraParts");
            return false;
        }

        if (!IPAddress.TryParse(uri.Host, out var ip) ||
            ip.AddressFamily != AddressFamily.InterNetwork ||
            !string.Equals(ip.ToString(), uri.Host, StringComparison.Ordinal))
        {
            error = TrayStrings.Get("Pairing_IPv4Only");
            return false;
        }

        if (!IsAllowedPairingAddress(ip))
        {
            error = TrayStrings.Get("Pairing_PrivateRangeOnly");
            return false;
        }

        normalizedUrl = $"http://{ip}:{uri.Port}";
        error = null;
        return true;
    }

    private static bool TryValidateApiKey(
        string? apiKey,
        out string trimmedKey,
        out string? error)
    {
        trimmedKey = string.Empty;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            error = TrayStrings.Get("Pairing_MissingKey");
            return false;
        }

        trimmedKey = apiKey.Trim();
        if (trimmedKey.Length > MaxKeyLength)
        {
            error = TrayStrings.Get("Pairing_KeyTooLong");
            return false;
        }

        foreach (var ch in trimmedKey)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                error = TrayStrings.Get("Pairing_KeyInvalidChars");
                return false;
            }
        }

        error = null;
        return true;
    }
}
