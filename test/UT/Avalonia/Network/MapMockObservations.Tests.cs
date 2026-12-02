using System.Net;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapMockObservationsTests
{
    [Fact]
    public void Group_CollectsEqualPayloadFromDifferentSourcesAndPorts()
    {
        var a = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 5200);
        var b = new IPEndPoint(IPAddress.Parse("192.0.2.2"), 5201);
        var c = new IPEndPoint(IPAddress.Parse("192.0.2.2"), 5202);
        var node = new MapNode("replay:address:192.0.2.2", "controller", null,
            [new("1", b, "UDP", ""), new("2", c, "UDP", "")]);
        var rows = new[] { Row(a, b, 1, "a", [42]), Row(a, c, 2, "b", [42]), Row(b, a, 3, "a", [64]),
            Row(a, c, 4, "a", null) };
        var group = Assert.Single(MapMockObservations.Group(node, rows, null));
        Assert.Equal(2, group.Records.Count);
        Assert.Equal(b, group.Records[0].Row.Packet.Destination);
        Assert.Equal(c, group.Records[1].Row.Packet.Destination);
    }

    [Fact]
    public void CandidateReplies_MatchesReverseFlowAndOriginOnly()
    {
        var a = new IPEndPoint(IPAddress.Loopback, 5200);
        var b = new IPEndPoint(IPAddress.Loopback, 5201);
        var observed = Row(a, b, 1000, "a", [42]);
        var replies = MapMockObservations.CandidateReplies(new(observed, "", "", "", null),
            [Row(b, a, 999, "a", [1]), Row(b, a, 1001, "b", [2]), Row(b, a, 2999, "a", [43]),
             Row(b, a, 3001, "a", [44]), Row(a, b, 1001, "a", [3]), Row(b, a, 1001, "a", null)], null);
        Assert.Equal("2B", Assert.Single(replies).Hex);
    }

    private static MapReplayRow Row(IPEndPoint source, IPEndPoint destination, int millis, string machine, byte[]? data)
    {
        var packet = new MapReplayPacket(millis, DateTimeOffset.UnixEpoch.AddMilliseconds(millis), "UDP", source,
            destination, 64, 64, data ?? [], data?.Length ?? 0) { CompleteMessagePayload = data };
        return new MapReplayRow("fixture", packet, null, null) { Machine = machine };
    }
}
