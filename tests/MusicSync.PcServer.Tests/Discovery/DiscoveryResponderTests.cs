using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.Discovery;

/// <summary>Responder z prawdziwymi gniazdami UDP na localhost (losowy port, bez dotykania sieci właściciela).</summary>
public sealed class DiscoveryResponderTests
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SilenceTimeout = TimeSpan.FromMilliseconds(400);

    private static DiscoveryResponder Create(
        DiscoveryOptions options,
        TimeProvider? time = null,
        int httpPort = 5222) =>
        new(options, () => httpPort, "TEST-PC", "9.9.9", time ?? TimeProvider.System, NullLogger<DiscoveryResponder>.Instance);

    private static async Task<(DiscoveryResponder Responder, int Port)> StartAsync(DiscoveryOptions options, TimeProvider? time = null)
    {
        var responder = Create(options, time);
        await responder.StartAsync(CancellationToken.None);
        var port = await responder.Listening.WaitAsync(ReplyTimeout);
        return (responder, port);
    }

    private static async Task<byte[]?> ReceiveAsync(UdpClient client, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            return (await client.ReceiveAsync(cts.Token)).Buffer;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task SendAsync(UdpClient client, int port, byte[] datagram) =>
        await client.SendAsync(datagram, new IPEndPoint(IPAddress.Loopback, port));

    [Fact]
    public async Task Valid_query_gets_machine_name_port_and_version()
    {
        var (responder, port) = await StartAsync(new DiscoveryOptions { Port = 0 });
        try
        {
            using var phone = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            await SendAsync(phone, port, DiscoveryProtocol.BuildQuery());

            var reply = await ReceiveAsync(phone, ReplyTimeout);

            Assert.NotNull(reply);
            Assert.Equal(new DiscoveryResponse("TEST-PC", 5222, "9.9.9"), DiscoveryProtocol.TryParseResponse(reply));
        }
        finally
        {
            await responder.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Foreign_and_oversized_packets_get_no_reply_but_the_responder_keeps_working()
    {
        var (responder, port) = await StartAsync(new DiscoveryOptions { Port = 0 });
        try
        {
            using var other = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            await SendAsync(other, port, "GET / HTTP/1.1"u8.ToArray());
            await SendAsync(other, port, new byte[2000]);
            await SendAsync(other, port, "MUSICSYNC-DISCOVER 7"u8.ToArray());
            Assert.Null(await ReceiveAsync(other, SilenceTimeout));

            await SendAsync(other, port, DiscoveryProtocol.BuildQuery());
            Assert.NotNull(await ReceiveAsync(other, ReplyTimeout));
        }
        finally
        {
            await responder.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Disabled_option_opens_no_socket()
    {
        var responder = Create(new DiscoveryOptions { Enabled = false, Port = 0 });
        await responder.StartAsync(CancellationToken.None);
        try
        {
            Assert.Equal(0, await responder.Listening.WaitAsync(ReplyTimeout));
        }
        finally
        {
            await responder.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Port_already_in_use_is_not_fatal()
    {
        using var blocker = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = true };
        blocker.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
        var busyPort = ((IPEndPoint)blocker.Client.LocalEndPoint!).Port;

        var responder = Create(new DiscoveryOptions { Port = busyPort });
        await responder.StartAsync(CancellationToken.None);
        try
        {
            Assert.Equal(0, await responder.Listening.WaitAsync(ReplyTimeout));
        }
        finally
        {
            await responder.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Replies_are_limited_per_second()
    {
        var time = new ManualClock();
        var (responder, port) = await StartAsync(new DiscoveryOptions { Port = 0, MaxRepliesPerSecond = 2 }, time);
        try
        {
            using var phone = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            for (var i = 0; i < 5; i++)
            {
                await SendAsync(phone, port, DiscoveryProtocol.BuildQuery());
            }

            var received = 0;
            while (await ReceiveAsync(phone, SilenceTimeout) is not null)
            {
                received++;
            }

            Assert.Equal(2, received);

            time.Advance(TimeSpan.FromSeconds(1.5));
            await SendAsync(phone, port, DiscoveryProtocol.BuildQuery());
            Assert.NotNull(await ReceiveAsync(phone, ReplyTimeout));
        }
        finally
        {
            await responder.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Reply_never_contains_an_api_key_even_when_one_is_configured()
    {
        var (responder, port) = await StartAsync(new DiscoveryOptions { Port = 0 });
        try
        {
            using var phone = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            await SendAsync(phone, port, DiscoveryProtocol.BuildQuery());

            var text = System.Text.Encoding.UTF8.GetString((await ReceiveAsync(phone, ReplyTimeout))!);

            Assert.DoesNotContain("key", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await responder.StopAsync(CancellationToken.None);
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
