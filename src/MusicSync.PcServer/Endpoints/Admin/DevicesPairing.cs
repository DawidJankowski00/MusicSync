using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using QRCoder;

namespace MusicSync.PcServer.Endpoints.Admin;

/// <summary>
/// The pairing code for a new phone: <c>musicsync://pair?url=…&amp;key=…</c>, the format the phone app already
/// reads (and the Windows tray app writes). The phone accepts only <c>http://</c> with a private IPv4 address of the
/// home network (RFC 1918) or Tailscale (<c>100.64.0.0/10</c>) and a port, so the same rules are checked here.
/// </summary>
public static class DevicesPairing
{
    public const string Scheme = "musicsync";
    public const string Host = "pair";

    /// <summary>The normalized <c>http://ip:port</c>, or null when the phone would refuse the address.</summary>
    public static string? NormalizeServerUrl(string? serverUrl)
    {
        if (string.IsNullOrWhiteSpace(serverUrl)
            || !Uri.TryCreate(serverUrl.Trim(), UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.AbsolutePath is not ("" or "/")
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || !IPAddress.TryParse(uri.Host, out var ip)
            || !string.Equals(ip.ToString(), uri.Host, StringComparison.Ordinal)
            || !IsAllowedPairingAddress(ip))
        {
            return null;
        }

        // The phone needs the port written out; an address without one would mean port 80.
        var authority = serverUrl.Trim()[(uri.Scheme.Length + 3)..].TrimEnd('/');
        return authority.Contains(':', StringComparison.Ordinal) ? $"http://{ip}:{uri.Port}" : null;
    }

    public static string BuildUri(string normalizedServerUrl, string apiKey) =>
        $"{Scheme}://{Host}?url={Uri.EscapeDataString(normalizedServerUrl)}&key={Uri.EscapeDataString(apiKey)}";

    /// <summary>The QR code as an SVG element (black on white, quiet zone included).</summary>
    public static string QrSvg(string payload)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var svg = new SvgQRCode(data).GetGraphic(8, "#000000", "#ffffff", drawQuietZones: true, sizingMode: SvgQRCode.SizingMode.ViewBoxAttribute);
        var start = svg.IndexOf("<svg", StringComparison.Ordinal);
        return start >= 0 ? svg[start..] : svg;
    }

    public static bool IsAllowedPairingAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var b = address.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 100 && (b[1] & 0xC0) == 64);
    }

    /// <summary>
    /// The address to suggest for the QR code. The address the owner used to open this page is the best guess
    /// (in a container it is the host's LAN address, which the server cannot see); otherwise the first private
    /// address of this machine; otherwise empty (the owner types it).
    /// </summary>
    public static string SuggestServerUrl(HttpRequest request, int? configuredPort, Func<IEnumerable<IPAddress>>? localAddresses = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var port = request.Host.Port ?? configuredPort ?? Configuration.ServerPaths.DefaultPort;
        if (IPAddress.TryParse(request.Host.Host, out var requested) && IsAllowedPairingAddress(requested))
        {
            return $"http://{requested}:{port}";
        }

        var local = (localAddresses ?? LocalIPv4Addresses)().FirstOrDefault(IsAllowedPairingAddress);
        return local is null ? string.Empty : $"http://{local}:{configuredPort ?? port}";
    }

    private static IEnumerable<IPAddress> LocalIPv4Addresses()
    {
        NetworkInterface[] adapters;
        try
        {
            adapters = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            yield break;
        }

        foreach (var adapter in adapters.Where(a => a.OperationalStatus == OperationalStatus.Up && a.NetworkInterfaceType != NetworkInterfaceType.Loopback))
        {
            IEnumerable<IPAddress> addresses;
            try
            {
                addresses = adapter.GetIPProperties().UnicastAddresses.Select(u => u.Address).ToList();
            }
            catch (NetworkInformationException)
            {
                continue;
            }

            foreach (var address in addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork))
            {
                yield return address;
            }
        }
    }
}
