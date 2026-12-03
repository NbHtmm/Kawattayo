using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class MapReplaySequenceTests
{
    [Fact]
    public void FindPositions_PreservesBothDirectionsForALine()
    {
        var first = Row(1, 1000, 2000);
        var reverse = Row(2, 2000, 1000, reverse: true);
        var otherPort = Row(3, 1000, 2001);
        MapReplayRow[] rows = [first, reverse, otherPort];
        var topology = new MapReplayTopology(rows);

        Assert.Equal(new[] { 0, 1 }, MapReplaySequence.FindPositions(rows, topology, flowKey: topology.FlowAt(0)));
        Assert.Equal(new[] { 0, 1, 2 }, MapReplaySequence.FindPositions(rows, topology));
    }

    [Fact]
    public void FindPositions_NodeAndPinDoNotMixIdenticalLoopbackPortsOnSeparateMachines()
    {
        var first = Row(1, 1000, 2000, machine: "A");
        var second = Row(2, 1000, 2000, machine: "B");
        var third = Row(3, 1001, 2000, machine: "A");
        MapReplayRow[] rows = [first, second, third];
        var topology = new MapReplayTopology(rows);
        var node = "replay:" + first.SourceKey;
        var pin = CommunicationMap.PinKey("UDP", first.Packet.Source!);

        Assert.Equal(new[] { 0, 2 }, MapReplaySequence.FindPositions(rows, topology, nodeKey: node));
        Assert.Equal(new[] { 0 }, MapReplaySequence.FindPositions(rows, topology, nodeKey: node, pinKey: pin));
    }

    [Fact]
    public void FindPositions_OnlyRendersFramesWithBothEndpoints()
    {
        var row = Row(1, 1000, 2000);
        MapReplayRow[] rows = [row with { Packet = row.Packet with { Source = null } }];
        Assert.Empty(MapReplaySequence.FindPositions(rows, new MapReplayTopology(rows)));
    }

    [Fact]
    public void PageNear_ChoosesClosestMatchedPacket()
    {
        int[] positions = Enumerable.Range(0, 65).Select(index => index * 10).ToArray();
        Assert.Equal(0, MapReplaySequence.PageNear(positions, 315));
        Assert.Equal(1, MapReplaySequence.PageNear(positions, 316));
        Assert.Equal(2, MapReplaySequence.PageNear(positions, 1300));
        Assert.Equal(0, MapReplaySequence.PageNear([], 1300));
    }

    private static MapReplayRow Row(int index, int source, int destination, bool reverse = false, string? machine = null)
    {
        var a = machine is null ? IPAddress.Parse("192.0.2.1") : IPAddress.Loopback;
        var b = machine is null ? IPAddress.Parse("192.0.2.2") : IPAddress.Parse("127.0.0.2");
        return new("fixture.pcap", new(index, DateTimeOffset.UnixEpoch, "UDP",
            new(reverse ? b : a, source), new(reverse ? a : b, destination), 0, 0, [], 0), null, null) { Machine = machine };
    }
}
