using System.Net;
using System.Net.NetworkInformation;
using MusicSync.PcTray.ViewModels;

namespace MusicSync.PcTray.Tests.Config;

public sealed class NetworkAddressDiscoveryTests : IDisposable
{
    private readonly UiCultureScope _culture = new("pl-PL");

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void Discovers_wifi_ethernet_and_tailscale_addresses_with_selected_port()
    {
        var provider = new FakeNetworkInterfaceProvider(
        [
            new NetworkInterfaceSnapshot(
                "Tailscale",
                "Tailscale Tunnel",
                NetworkInterfaceType.Tunnel,
                OperationalStatus.Up,
                [IPAddress.Parse("100.101.2.3")]),
            new NetworkInterfaceSnapshot(
                "Ethernet",
                "Realtek PCIe GbE Family Controller",
                NetworkInterfaceType.Ethernet,
                OperationalStatus.Up,
                [IPAddress.Parse("192.168.1.50")]),
            new NetworkInterfaceSnapshot(
                "Wi-Fi",
                "Intel Wi-Fi 6E AX211",
                NetworkInterfaceType.Wireless80211,
                OperationalStatus.Up,
                [IPAddress.Parse("192.168.0.25")])
        ]);

        var options = NetworkAddressDiscovery.Discover(provider, 5333);

        Assert.Equal(3, options.Count);
        Assert.Equal(ServerAddressKind.WiFi, options[0].Kind);
        Assert.Equal("Wi-Fi", options[0].Label);
        Assert.Equal("http://192.168.0.25:5333", options[0].Url);

        Assert.Equal(ServerAddressKind.Ethernet, options[1].Kind);
        Assert.Equal("Kabel sieciowy (Ethernet)", options[1].Label);
        Assert.Equal("http://192.168.1.50:5333", options[1].Url);

        Assert.Equal(ServerAddressKind.Tailscale, options[2].Kind);
        Assert.Contains("Tailscale", options[2].Label);
        Assert.Equal("http://100.101.2.3:5333", options[2].Url);
    }

    [Fact]
    public void Skips_down_loopback_apipa_and_virtual_adapters()
    {
        var provider = new FakeNetworkInterfaceProvider(
        [
            new NetworkInterfaceSnapshot(
                "Loopback Pseudo-Interface 1",
                "Software Loopback",
                NetworkInterfaceType.Loopback,
                OperationalStatus.Up,
                [IPAddress.Loopback]),
            new NetworkInterfaceSnapshot(
                "Ethernet 2",
                "Offline USB LAN",
                NetworkInterfaceType.Ethernet,
                OperationalStatus.Down,
                [IPAddress.Parse("192.168.55.10")]),
            new NetworkInterfaceSnapshot(
                "vEthernet (WSL (Hyper-V firewall))",
                "Hyper-V Virtual Ethernet Adapter",
                NetworkInterfaceType.Ethernet,
                OperationalStatus.Up,
                [IPAddress.Parse("172.26.0.1")]),
            new NetworkInterfaceSnapshot(
                "Wi-Fi",
                "Unplugged DHCP fallback",
                NetworkInterfaceType.Wireless80211,
                OperationalStatus.Up,
                [IPAddress.Parse("169.254.12.34"), IPAddress.Parse("192.168.10.20")])
        ]);

        var options = NetworkAddressDiscovery.Discover(provider, 5222);

        var single = Assert.Single(options);
        Assert.Equal("http://192.168.10.20:5222", single.Url);
        Assert.Equal(ServerAddressKind.WiFi, single.Kind);
    }

    [Fact]
    public void Deduplicates_identical_ipv4_addresses_across_adapters()
    {
        var provider = new FakeNetworkInterfaceProvider(
        [
            new NetworkInterfaceSnapshot("Wi-Fi", "Intel Wi-Fi", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, [IPAddress.Parse("10.0.0.5")]),
            new NetworkInterfaceSnapshot("Wi-Fi 2", "Intel Wi-Fi Mirror", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, [IPAddress.Parse("10.0.0.5")])
        ]);

        var options = NetworkAddressDiscovery.Discover(provider, 5222);

        Assert.Single(options);
    }

    private sealed class FakeNetworkInterfaceProvider(IReadOnlyList<NetworkInterfaceSnapshot> adapters) : INetworkInterfaceProvider
    {
        public IReadOnlyList<NetworkInterfaceSnapshot> GetInterfaces() => adapters;
    }
}
