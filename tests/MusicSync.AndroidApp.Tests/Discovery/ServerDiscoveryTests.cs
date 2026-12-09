using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using MusicSync.AndroidApp.Services;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests.Discovery;

public sealed class ServerDiscoveryTests
{
    private static readonly IPAddress Pc1 = IPAddress.Parse("192.168.1.10");
    private static readonly IPAddress Pc2 = IPAddress.Parse("192.168.1.20");

    [Fact]
    public async Task Sends_the_query_once_to_every_broadcast_target_on_the_discovery_port()
    {
        var transport = new FakeTransport();
        var discovery = Create(transport, IPAddress.Broadcast, IPAddress.Parse("192.168.1.255"), IPAddress.Broadcast);

        await discovery.FindAsync();

        Assert.Equal(
            new[] { "255.255.255.255:5223", "192.168.1.255:5223" },
            transport.Sent.Select(s => s.Target.ToString()));
        Assert.All(transport.Sent, s => Assert.Equal("MUSICSYNC-DISCOVER 1", Encoding.ASCII.GetString(s.Payload)));
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task Builds_the_address_from_the_sender_and_the_http_port_in_the_response()
    {
        var transport = new FakeTransport();
        transport.Reply(Response("DESKTOP-ABC", 5222, "1.4.0"), Pc1);

        var servers = await Create(transport).FindAsync();

        var server = Assert.Single(servers);
        Assert.Equal("DESKTOP-ABC", server.MachineName);
        Assert.Equal("http://192.168.1.10:5222", server.ServerUrl);
        Assert.Equal("1.4.0", server.ServerVersion);
        Assert.Equal("DESKTOP-ABC — http://192.168.1.10:5222", server.DisplayText);
    }

    [Fact]
    public async Task Counts_a_server_that_answers_several_queries_once_and_sorts_by_name()
    {
        var transport = new FakeTransport();
        transport.Reply(Response("ZETA", 5222), Pc2);
        transport.Reply(Response("alpha", 5222), Pc1);
        transport.Reply(Response("ZETA", 5222), Pc2);
        transport.Reply(Response("alpha", 5222), IPAddress.Parse("192.168.1.10").MapToIPv6());

        var servers = await Create(transport).FindAsync();

        Assert.Equal(
            new[] { "http://192.168.1.10:5222", "http://192.168.1.20:5222" },
            servers.Select(s => s.ServerUrl));
    }

    [Fact]
    public async Task Same_computer_on_another_port_is_a_separate_entry()
    {
        var transport = new FakeTransport();
        transport.Reply(Response("PC", 5222), Pc1);
        transport.Reply(Response("PC", 6000), Pc1);

        var servers = await Create(transport).FindAsync();

        Assert.Equal(2, servers.Count);
    }

    [Fact]
    public async Task Ignores_foreign_packets_invalid_ports_and_ipv6_senders()
    {
        var transport = new FakeTransport();
        transport.Reply(Encoding.ASCII.GetBytes("MUSICSYNC-DISCOVER 1"), Pc2);
        transport.Reply(Encoding.UTF8.GetBytes("{\"machineName\":\"X\",\"httpPort\":0,\"serverVersion\":\"1\"}"), Pc2);
        transport.Reply(Encoding.UTF8.GetBytes("{\"machineName\":\" \",\"httpPort\":5222,\"serverVersion\":\"1\"}"), Pc2);
        transport.Reply(new byte[] { 0xFF, 0x00 }, Pc2);
        transport.Reply(Response("V6", 5222), IPAddress.Parse("fe80::1"));
        transport.Reply(Response("GOOD", 5222), Pc1);

        var server = Assert.Single(await Create(transport).FindAsync());

        Assert.Equal("GOOD", server.MachineName);
    }

    [Fact]
    public async Task Returns_nothing_after_the_listen_window_when_no_server_answers()
    {
        var transport = new FakeTransport();
        var stopwatch = Stopwatch.StartNew();

        var servers = await Create(transport, listen: TimeSpan.FromMilliseconds(200)).FindAsync();

        stopwatch.Stop();
        Assert.Empty(servers);
        Assert.InRange(stopwatch.Elapsed, TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task Answers_that_arrive_after_the_listen_window_are_not_shown()
    {
        var transport = new FakeTransport();
        transport.Reply(Response("EARLY", 5222), Pc1);
        transport.ReplyLater(Response("LATE", 5222), Pc2, TimeSpan.FromSeconds(2));

        var servers = await Create(transport, listen: TimeSpan.FromMilliseconds(300)).FindAsync();

        Assert.Equal("EARLY", Assert.Single(servers).MachineName);
    }

    [Fact]
    public async Task Cancellation_by_the_caller_is_reported_not_swallowed()
    {
        var transport = new FakeTransport();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Create(transport, listen: TimeSpan.FromSeconds(30)).FindAsync(cts.Token));
    }

    [Theory]
    [InlineData("192.168.1.37", "255.255.255.0", "192.168.1.255")]
    [InlineData("10.0.5.9", "255.255.252.0", "10.0.7.255")]
    [InlineData("172.16.0.1", "255.255.0.0", "172.16.255.255")]
    public void Directed_broadcast_is_the_subnet_with_all_host_bits_set(string address, string mask, string expected)
    {
        Assert.Equal(
            IPAddress.Parse(expected),
            BroadcastAddresses.TryGetDirectedBroadcast(IPAddress.Parse(address), IPAddress.Parse(mask)));
    }

    [Theory]
    [InlineData("192.168.1.37", "255.255.255.255")]
    [InlineData("192.168.1.37", "0.0.0.0")]
    [InlineData("127.0.0.1", "255.0.0.0")]
    [InlineData("fe80::1", "255.255.255.0")]
    public void No_directed_broadcast_for_host_routes_loopback_or_ipv6(string address, string mask)
    {
        Assert.Null(BroadcastAddresses.TryGetDirectedBroadcast(IPAddress.Parse(address), IPAddress.Parse(mask)));
    }

    [Fact]
    public void Local_network_targets_always_include_the_general_broadcast()
    {
        Assert.Contains(IPAddress.Broadcast, BroadcastAddresses.ForLocalNetworks());
    }

    [Fact]
    public async Task Real_udp_socket_finds_a_responder_on_loopback()
    {
        // Prawdziwe gniazda, ale tylko na 127.0.0.1 i losowym porcie: nic nie wychodzi do sieci.
        using var responder = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)responder.Client.LocalEndPoint!).Port;
        var answer = Task.Run(async () =>
        {
            var query = await responder.ReceiveAsync();
            Assert.True(DiscoveryProtocol.IsValidQuery(query.Buffer));
            await responder.SendAsync(Response("LOOPBACK-PC", 5222), query.RemoteEndPoint);
        });

        var discovery = new ServerDiscovery(
            broadcastTargets: () => new[] { IPAddress.Loopback },
            listenDuration: TimeSpan.FromMilliseconds(800),
            port: port);
        var servers = await discovery.FindAsync();
        await answer.WaitAsync(TimeSpan.FromSeconds(5));

        var server = Assert.Single(servers);
        Assert.Equal("http://127.0.0.1:5222", server.ServerUrl);
        Assert.Equal("LOOPBACK-PC", server.MachineName);
    }

    private static ServerDiscovery Create(FakeTransport transport, params IPAddress[] targets) =>
        Create(transport, TimeSpan.FromMilliseconds(150), targets);

    private static ServerDiscovery Create(FakeTransport transport, TimeSpan listen, params IPAddress[] targets) =>
        new(
            () => transport,
            () => targets.Length == 0 ? new[] { IPAddress.Broadcast } : targets,
            listen);

    internal static byte[] Response(string machine, int port, string version = "1.0.0") =>
        DiscoveryProtocol.SerializeResponse(new DiscoveryResponse(machine, port, version));

    /// <summary>Atrapa gniazda: zapisuje wysłane pakiety, oddaje zaplanowane odpowiedzi, potem czeka.</summary>
    internal sealed class FakeTransport : IDiscoveryTransport
    {
        private readonly Channel<DiscoveryDatagram> _inbox = Channel.CreateUnbounded<DiscoveryDatagram>();

        public List<(byte[] Payload, IPEndPoint Target)> Sent { get; } = new();

        public bool Disposed { get; private set; }

        public void Reply(byte[] payload, IPAddress sender) =>
            _inbox.Writer.TryWrite(new DiscoveryDatagram(payload, sender));

        public void ReplyLater(byte[] payload, IPAddress sender, TimeSpan delay) =>
            _ = Task.Delay(delay).ContinueWith(_ => Reply(payload, sender), TaskScheduler.Default);

        public Task SendAsync(byte[] payload, IPEndPoint target, CancellationToken cancellationToken)
        {
            Sent.Add((payload, target));
            return Task.CompletedTask;
        }

        public async Task<DiscoveryDatagram> ReceiveAsync(CancellationToken cancellationToken) =>
            await _inbox.Reader.ReadAsync(cancellationToken);

        public void Dispose() => Disposed = true;
    }
}
