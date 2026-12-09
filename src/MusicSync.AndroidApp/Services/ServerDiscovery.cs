using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Services;

/// <summary>Serwer MusicSync znaleziony w sieci lokalnej.</summary>
/// <param name="MachineName">Nazwa komputera z odpowiedzi serwera.</param>
/// <param name="ServerUrl">Adres do wpisania w Ustawieniach, np. <c>http://192.168.1.10:5222</c>.</param>
/// <param name="ServerVersion">Wersja serwera PC.</param>
public sealed record DiscoveredServer(string MachineName, string ServerUrl, string ServerVersion)
{
    /// <summary>Tekst na liście w Ustawieniach.</summary>
    public string DisplayText => $"{MachineName} — {ServerUrl}";
}

/// <summary>Wyszukiwanie serwerów MusicSync w sieci lokalnej.</summary>
public interface IServerDiscovery
{
    Task<IReadOnlyList<DiscoveredServer>> FindAsync(CancellationToken cancellationToken = default);
}

/// <summary>Datagram odebrany przez transport wyszukiwania.</summary>
public readonly record struct DiscoveryDatagram(byte[] Payload, IPAddress Sender);

/// <summary>
/// Gniazdo UDP używane przez <see cref="ServerDiscovery"/>; w testach zastępowane atrapą,
/// żeby nie wysyłać prawdziwych pakietów w sieci.
/// </summary>
public interface IDiscoveryTransport : IDisposable
{
    Task SendAsync(byte[] payload, IPEndPoint target, CancellationToken cancellationToken);

    /// <summary>Czeka na kolejny datagram; anulowanie tokenu kończy oczekiwanie wyjątkiem.</summary>
    Task<DiscoveryDatagram> ReceiveAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Wysyła zapytanie <see cref="DiscoveryProtocol.BuildQuery"/> na adresy rozgłoszeniowe portu
/// <see cref="DiscoveryProtocol.DefaultPort"/> i przez ustalony czas zbiera odpowiedzi serwerów.
/// Adres serwera to nadawca odpowiedzi i port HTTP z jej treści; odpowiedzi z tego samego adresu
/// liczą się raz. Bez referencji do MAUI — testuje się z atrapą transportu.
/// </summary>
public sealed class ServerDiscovery : IServerDiscovery
{
    /// <summary>Domyślny czas zbierania odpowiedzi.</summary>
    public static readonly TimeSpan DefaultListenDuration = TimeSpan.FromMilliseconds(2500);

    private readonly Func<IDiscoveryTransport> _transportFactory;
    private readonly Func<IReadOnlyCollection<IPAddress>> _broadcastTargets;
    private readonly TimeSpan _listenDuration;
    private readonly int _port;

    public ServerDiscovery(
        Func<IDiscoveryTransport>? transportFactory = null,
        Func<IReadOnlyCollection<IPAddress>>? broadcastTargets = null,
        TimeSpan? listenDuration = null,
        int port = DiscoveryProtocol.DefaultPort)
    {
        _transportFactory = transportFactory ?? (() => new UdpDiscoveryTransport());
        _broadcastTargets = broadcastTargets ?? BroadcastAddresses.ForLocalNetworks;
        _listenDuration = listenDuration is { } duration && duration > TimeSpan.Zero ? duration : DefaultListenDuration;
        _port = port;
    }

    public async Task<IReadOnlyList<DiscoveredServer>> FindAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = DiscoveryProtocol.BuildQuery();
        var found = new Dictionary<string, DiscoveredServer>(StringComparer.OrdinalIgnoreCase);

        using var transport = _transportFactory();
        foreach (var target in _broadcastTargets().Distinct())
        {
            await transport.SendAsync(query, new IPEndPoint(target, _port), cancellationToken).ConfigureAwait(false);
        }

        using var listenWindow = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        listenWindow.CancelAfter(_listenDuration);
        while (true)
        {
            DiscoveryDatagram datagram;
            try
            {
                datagram = await transport.ReceiveAsync(listenWindow.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (TryCreateServer(datagram) is { } server)
            {
                found.TryAdd(server.ServerUrl, server);
            }
        }

        return found.Values
            .OrderBy(server => server.MachineName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(server => server.ServerUrl, StringComparer.Ordinal)
            .ToList();
    }

    private static DiscoveredServer? TryCreateServer(DiscoveryDatagram datagram)
    {
        var response = DiscoveryProtocol.TryParseResponse(datagram.Payload);
        if (response is null)
        {
            return null;
        }

        var address = datagram.Sender.IsIPv4MappedToIPv6 ? datagram.Sender.MapToIPv4() : datagram.Sender;
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            // Adres IPv6 wymaga nawiasów i strefy w URL; serwer w LAN zawsze odpowiada też po IPv4.
            return null;
        }

        var url = new UriBuilder(Uri.UriSchemeHttp, address.ToString(), response.HttpPort).Uri.GetLeftPart(UriPartial.Authority);
        return new DiscoveredServer(response.MachineName.Trim(), url, response.ServerVersion);
    }
}

/// <summary>Adresy, na które telefon wysyła zapytanie wyszukujące.</summary>
public static class BroadcastAddresses
{
    /// <summary>
    /// 255.255.255.255 oraz adres rozgłoszeniowy każdej aktywnej sieci IPv4 (np. 192.168.1.255 dla Wi-Fi).
    /// Część routerów i telefonów nie przepuszcza ogólnego rozgłoszenia, więc wysyłamy oba.
    /// </summary>
    public static IReadOnlyCollection<IPAddress> ForLocalNetworks()
    {
        var targets = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (networkInterface.OperationalStatus != OperationalStatus.Up ||
                    networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var unicast in networkInterface.GetIPProperties().UnicastAddresses)
                {
                    if (TryGetDirectedBroadcast(unicast.Address, unicast.IPv4Mask) is { } broadcast &&
                        !targets.Contains(broadcast))
                    {
                        targets.Add(broadcast);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or NotImplementedException)
        {
            // Bez listy interfejsów zostaje samo 255.255.255.255.
        }

        return targets;
    }

    /// <summary>Adres rozgłoszeniowy podsieci, np. 192.168.1.37/24 → 192.168.1.255; <c>null</c> dla nie-IPv4.</summary>
    public static IPAddress? TryGetDirectedBroadcast(IPAddress address, IPAddress? mask)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork ||
            mask is null ||
            mask.AddressFamily != AddressFamily.InterNetwork ||
            IPAddress.IsLoopback(address))
        {
            return null;
        }

        var addressBytes = address.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        if (maskBytes.All(b => b == 0) || maskBytes.All(b => b == 255))
        {
            return null;
        }

        var broadcast = new byte[4];
        for (var i = 0; i < 4; i++)
        {
            broadcast[i] = (byte)(addressBytes[i] | ~maskBytes[i]);
        }

        return new IPAddress(broadcast);
    }
}

/// <summary>Prawdziwe gniazdo UDP z włączonym rozgłaszaniem, na losowym porcie.</summary>
public sealed class UdpDiscoveryTransport : IDiscoveryTransport
{
    private readonly UdpClient _client;

    public UdpDiscoveryTransport()
    {
        _client = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
    }

    public async Task SendAsync(byte[] payload, IPEndPoint target, CancellationToken cancellationToken)
    {
        try
        {
            await _client.SendAsync(payload, target, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException) when (!target.Address.Equals(IPAddress.Broadcast))
        {
            // Pojedynczy adres podsieci może być nieosiągalny (np. VPN); pozostałe nadal wysyłamy.
        }
    }

    public async Task<DiscoveryDatagram> ReceiveAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                var result = await _client.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                return new DiscoveryDatagram(result.Buffer, result.RemoteEndPoint.Address);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                // Windows zgłasza ICMP „port unreachable” po wysłaniu do hosta bez serwera; czekamy dalej.
            }
        }
    }

    public void Dispose() => _client.Dispose();
}
