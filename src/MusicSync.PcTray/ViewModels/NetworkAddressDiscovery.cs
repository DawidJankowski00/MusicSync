using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray.ViewModels;

/// <summary>Rodzaj połączenia sieciowego widoczny dla użytkownika na liście adresów.</summary>
public enum ServerAddressKind
{
    WiFi,
    Ethernet,
    Tailscale,
    Other
}

/// <summary>Jedna karta sieciowa z aktywnymi adresami IPv4 (atrapa w testach, prawdziwy system w programie).</summary>
public sealed record NetworkInterfaceSnapshot(
    string Name,
    string Description,
    NetworkInterfaceType InterfaceType,
    OperationalStatus OperationalStatus,
    IReadOnlyList<IPAddress> IPv4Addresses);

/// <summary>Adres serwera gotowy do wpisania w aplikacji na telefonie.</summary>
public sealed record ServerAddressOption(
    string Url,
    string IpAddress,
    ServerAddressKind Kind,
    string Label);

/// <summary>Dostawca kart sieciowych komputera.</summary>
public interface INetworkInterfaceProvider
{
    IReadOnlyList<NetworkInterfaceSnapshot> GetInterfaces();
}

/// <summary>Odczyt kart sieciowych Windows.</summary>
public sealed class SystemNetworkInterfaceProvider : INetworkInterfaceProvider
{
    public IReadOnlyList<NetworkInterfaceSnapshot> GetInterfaces()
    {
        NetworkInterface[] adapters;
        try
        {
            adapters = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            return [];
        }

        var result = new List<NetworkInterfaceSnapshot>(adapters.Length);
        foreach (var adapter in adapters)
        {
            try
            {
                var ipProps = adapter.GetIPProperties();
                var ipv4 = ipProps.UnicastAddresses
                    .Select(addr => addr.Address)
                    .Where(addr => addr.AddressFamily == AddressFamily.InterNetwork)
                    .ToArray();

                result.Add(new NetworkInterfaceSnapshot(
                    adapter.Name,
                    adapter.Description,
                    adapter.NetworkInterfaceType,
                    adapter.OperationalStatus,
                    ipv4));
            }
            catch (NetworkInformationException)
            {
                // Pomijamy pojedynczą kartę, która zgłasza błąd odczytu podczas zmiany sieci.
            }
        }

        return result;
    }
}

/// <summary>
/// Wybiera adresy IPv4 komputera przydatne dla telefonu (Wi-Fi, kabel, Tailscale 100.x),
/// pomija pętlę zwrotną, adresy APIPA (169.254.x.x) i wirtualne karty kontenerów/VM.
/// </summary>
public static class NetworkAddressDiscovery
{
    private static readonly string[] VirtualAdapterMarkers =
    [
        "vEthernet",
        "WSL",
        "Docker",
        "Hyper-V",
        "VirtualBox",
        "VMware",
        "Loopback"
    ];

    public static IReadOnlyList<ServerAddressOption> Discover(INetworkInterfaceProvider provider, int port)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

        var options = new List<ServerAddressOption>();
        var seenIps = new HashSet<string>(StringComparer.Ordinal);

        foreach (var nic in provider.GetInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.InterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            foreach (var ip in nic.IPv4Addresses)
            {
                if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip) || IsApipa(ip))
                {
                    continue;
                }

                var isTailscale = IsTailscaleAddress(ip, nic);
                if (!isTailscale && IsVirtualAdapter(nic))
                {
                    continue;
                }

                var ipText = ip.ToString();
                if (!seenIps.Add(ipText))
                {
                    continue;
                }

                var (kind, label) = Classify(nic, isTailscale);
                options.Add(new ServerAddressOption($"http://{ipText}:{port}", ipText, kind, label));
            }
        }

        return options
            .OrderBy(o => o.Kind)
            .ThenBy(o => o.IpAddress, StringComparer.Ordinal)
            .ToArray();
    }

    internal static bool IsTailscaleAddress(IPAddress ip, NetworkInterfaceSnapshot nic)
    {
        var bytes = ip.GetAddressBytes();
        // Zakres CGNAT 100.64.0.0/10 używany przez Tailscale.
        var inTailscaleRange = bytes.Length == 4 && bytes[0] == 100 && (bytes[1] & 0xC0) == 64;
        return inTailscaleRange
            || nic.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
            || nic.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsApipa(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254;
    }

    private static bool IsVirtualAdapter(NetworkInterfaceSnapshot nic) =>
        VirtualAdapterMarkers.Any(marker =>
            nic.Name.Contains(marker, StringComparison.OrdinalIgnoreCase)
            || nic.Description.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private static (ServerAddressKind Kind, string Label) Classify(NetworkInterfaceSnapshot nic, bool isTailscale)
    {
        if (isTailscale)
        {
            return (ServerAddressKind.Tailscale, TrayStrings.Get("AddressKind_Tailscale"));
        }

        if (nic.InterfaceType == NetworkInterfaceType.Wireless80211
            || nic.Name.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase)
            || nic.Description.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase)
            || nic.Description.Contains("Wireless", StringComparison.OrdinalIgnoreCase))
        {
            return (ServerAddressKind.WiFi, TrayStrings.Get("AddressKind_WiFi"));
        }

        if (nic.InterfaceType is NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.Ethernet3Megabit
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx
            or NetworkInterfaceType.GigabitEthernet)
        {
            return (ServerAddressKind.Ethernet, TrayStrings.Get("AddressKind_Ethernet"));
        }

        return (ServerAddressKind.Other, TrayStrings.Format("AddressKind_Other", nic.Name));
    }
}
