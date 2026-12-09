using System.Text;
using System.Text.Json;
using MusicSync.Shared;

namespace MusicSync.Shared.Tests;

public sealed class DiscoveryProtocolTests
{
    [Fact]
    public void Built_query_is_accepted()
    {
        Assert.True(DiscoveryProtocol.IsValidQuery(DiscoveryProtocol.BuildQuery()));
        Assert.Equal("MUSICSYNC-DISCOVER 1", Encoding.ASCII.GetString(DiscoveryProtocol.BuildQuery()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("MUSICSYNC-DISCOVER")]
    [InlineData("MUSICSYNC-DISCOVER ")]
    [InlineData("MUSICSYNC-DISCOVER 2")]
    [InlineData("MUSICSYNC-DISCOVER 1 extra")]
    [InlineData("musicsync-discover 1")]
    [InlineData("XMUSICSYNC-DISCOVER 1")]
    [InlineData("MUSICSYNC-DISCOVER -1")]
    [InlineData("MUSICSYNC-DISCOVER 01x")]
    public void Foreign_or_malformed_packets_are_rejected(string text)
    {
        Assert.False(DiscoveryProtocol.IsValidQuery(Encoding.ASCII.GetBytes(text)));
    }

    [Fact]
    public void Oversized_packet_with_a_valid_prefix_is_rejected()
    {
        var packet = Encoding.ASCII.GetBytes("MUSICSYNC-DISCOVER 1" + new string(' ', DiscoveryProtocol.MaxQueryBytes));

        Assert.False(DiscoveryProtocol.IsValidQuery(packet));
    }

    [Fact]
    public void Binary_junk_is_rejected()
    {
        Assert.False(DiscoveryProtocol.IsValidQuery([0xFF, 0x00, 0x13, 0x37]));
    }

    [Fact]
    public void Response_round_trips_and_contains_only_the_three_public_fields()
    {
        var bytes = DiscoveryProtocol.SerializeResponse(new DiscoveryResponse("MOJ-PC", 5222, "1.2.3"));

        using var doc = JsonDocument.Parse(bytes);
        var names = doc.RootElement.EnumerateObject().Select(p => p.Name).Order().ToArray();
        Assert.Equal(["httpPort", "machineName", "serverVersion"], names);
        Assert.Equal(new DiscoveryResponse("MOJ-PC", 5222, "1.2.3"), DiscoveryProtocol.TryParseResponse(bytes));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"machineName\":\"PC\",\"httpPort\":0,\"serverVersion\":\"1\"}")]
    [InlineData("{\"machineName\":\"PC\",\"httpPort\":70000,\"serverVersion\":\"1\"}")]
    [InlineData("{\"machineName\":\"\",\"httpPort\":5222,\"serverVersion\":\"1\"}")]
    public void Invalid_responses_are_rejected(string json)
    {
        Assert.Null(DiscoveryProtocol.TryParseResponse(Encoding.UTF8.GetBytes(json)));
    }
}
