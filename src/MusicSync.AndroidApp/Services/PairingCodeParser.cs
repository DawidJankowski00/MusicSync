using System.Net;
using System.Net.Sockets;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.Services;

public sealed record PairingPayload(string ServerUrl, string ApiKey);

/// <summary>
/// Parses and validates the pairing QR code <c>musicsync://pair?url=…&amp;key=…</c>. Accepts only private
/// LAN (RFC 1918) or Tailscale (<c>100.64.0.0/10</c>) addresses over <c>http://</c> and a non-empty API key
/// without whitespace or control characters.
/// </summary>
public static class PairingCodeParser
{
    public const string ExpectedScheme = "musicsync";
    public const string ExpectedHost = "pair";
    public const int MaxKeyLength = 256;

    public static string WrongCodeError => Settings.PairingWrongCode;

    public static string InvalidServerUrlError => Settings.PairingInvalidServerUrl;

    public static string DisallowedAddressError => Settings.PairingDisallowedAddress;

    public static string InvalidKeyError => Settings.PairingInvalidKey;

    public static bool TryParse(
        string? rawPayload,
        out PairingPayload? payload,
        out string? error)
    {
        payload = null;

        if (string.IsNullOrWhiteSpace(rawPayload))
        {
            error = WrongCodeError;
            return false;
        }

        var trimmed = rawPayload.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var pairingUri) ||
            !string.Equals(pairingUri.Scheme, ExpectedScheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(pairingUri.Host, ExpectedHost, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(pairingUri.UserInfo) ||
            (pairingUri.AbsolutePath is not "" and not "/") ||
            !string.IsNullOrEmpty(pairingUri.Fragment))
        {
            error = WrongCodeError;
            return false;
        }

        if (!TryExtractParameters(pairingUri.Query, out var rawUrl, out var rawKey))
        {
            error = WrongCodeError;
            return false;
        }

        if (!TryValidateServerUrl(rawUrl, out var normalizedUrl, out error))
        {
            return false;
        }

        if (!TryValidateApiKey(rawKey, out var cleanKey, out error))
        {
            return false;
        }

        payload = new PairingPayload(normalizedUrl, cleanKey);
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

    private static bool TryExtractParameters(
        string query,
        out string? serverUrl,
        out string? apiKey)
    {
        serverUrl = null;
        apiKey = null;

        if (string.IsNullOrEmpty(query) || query.Length < 2 || query[0] != '?')
        {
            return false;
        }

        var seenUrl = false;
        var seenKey = false;
        var segments = query[1..].Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            var equalsIndex = segment.IndexOf('=');
            if (equalsIndex <= 0)
            {
                return false;
            }

            string name;
            string value;
            try
            {
                name = Uri.UnescapeDataString(segment[..equalsIndex]);
                value = Uri.UnescapeDataString(segment[(equalsIndex + 1)..]);
            }
            catch (UriFormatException)
            {
                return false;
            }

            if (string.Equals(name, "url", StringComparison.OrdinalIgnoreCase))
            {
                if (seenUrl)
                {
                    return false;
                }

                seenUrl = true;
                serverUrl = value;
            }
            else if (string.Equals(name, "key", StringComparison.OrdinalIgnoreCase))
            {
                if (seenKey)
                {
                    return false;
                }

                seenKey = true;
                apiKey = value;
            }
        }

        return seenUrl && seenKey;
    }

    private static bool TryValidateServerUrl(
        string? rawUrl,
        out string normalizedUrl,
        out string? error)
    {
        normalizedUrl = string.Empty;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            error = InvalidServerUrlError;
            return false;
        }

        var trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            uri.IsDefaultPort && !HasExplicitPort(trimmed, uri.Port))
        {
            // Explicit port check: Uri reports port 80 for http:// without :port,
            // while the pairing server always includes the port (such as :5222).
            error = InvalidServerUrlError;
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) ||
            (uri.AbsolutePath is not "" and not "/") ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            uri.Port is < 1 or > 65535)
        {
            error = InvalidServerUrlError;
            return false;
        }

        if (!IPAddress.TryParse(uri.Host, out var ip) ||
            ip.AddressFamily != AddressFamily.InterNetwork ||
            !string.Equals(ip.ToString(), uri.Host, StringComparison.Ordinal))
        {
            error = InvalidServerUrlError;
            return false;
        }

        if (!IsAllowedPairingAddress(ip))
        {
            error = DisallowedAddressError;
            return false;
        }

        normalizedUrl = $"http://{ip}:{uri.Port}";
        error = null;
        return true;
    }

    private static bool HasExplicitPort(string rawUrl, int port) =>
        rawUrl.Contains($":{port}", StringComparison.Ordinal);

    private static bool TryValidateApiKey(
        string? rawKey,
        out string cleanKey,
        out string? error)
    {
        cleanKey = string.Empty;
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            error = InvalidKeyError;
            return false;
        }

        cleanKey = rawKey.Trim();
        if (cleanKey.Length > MaxKeyLength)
        {
            error = InvalidKeyError;
            return false;
        }

        foreach (var ch in cleanKey)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                error = InvalidKeyError;
                return false;
            }
        }

        error = null;
        return true;
    }
}
