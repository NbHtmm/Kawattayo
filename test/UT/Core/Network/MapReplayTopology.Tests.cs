using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class MapReplayTopologyTests
{
    [Fact]
    public void ObserveThrough_UsesOnlySeenFlowsAndReversesSelectedDirection()
    {
        var a = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9000);
        var b = new IPEndPoint(IPAddress.Parse("192.0.2.2"), 9200);
        var c = new IPEndPoint(IPAddress.Parse("192.0.2.3"), 9300);
        var topology = new MapReplayTopology([Packet(a, b), Packet(b, a), Packet(a, c)]);
        Assert.Empty(topology.ObserveThrough(-1).Edges);
        var first = Assert.Single(topology.ObserveThrough(0).Edges);
        var reply = Assert.Single(topology.ObserveThrough(1).Edges);
        Assert.Equal(first.Key, reply.Key);
        Assert.Equal(first.LeftNode, reply.LeftNode);
        Assert.Equal(MapDataDirection.ToRight, first.Data);
        Assert.Equal(MapDataDirection.ToLeft, reply.Data);
        var last = topology.ObserveThrough(2);
        Assert.Equal(2, last.Edges.Length);
        Assert.Equal(MapDataDirection.None, last.Edges.Single(e => e.Key == first.Key).Data);
        Assert.Single(topology.ObserveThrough(0).Edges);
    }

    [Fact]
    public void ObserveThrough_PrioritizesCurrentFlowAndSeparatesLoopbackByMachine()
    {
        var a = new IPEndPoint(IPAddress.Loopback, 9000);
        var b = new IPEndPoint(IPAddress.Loopback, 9200);
        var first = Packet(a, b) with { Machine = "A", MachineLabel = "PC A" };
        var second = Packet(a, b) with { Machine = "B", MachineLabel = "PC B" };
        var topology = new MapReplayTopology([first, second]);
        var limited = topology.ObserveThrough(1, limit: 1);
        Assert.Equal(second.FlowKey, Assert.Single(limited.Edges).Key);
        Assert.Equal(1, limited.Omitted);
        var full = topology.ObserveThrough(1);
        Assert.Equal(2, full.Nodes.Length);
        Assert.Contains(full.Nodes, node => node.Name.StartsWith("PC A", StringComparison.Ordinal));
        Assert.Contains(full.Nodes, node => node.Name.StartsWith("PC B", StringComparison.Ordinal));
        Assert.All(full.Edges, edge => Assert.Equal(edge.LeftNode, edge.RightNode));
    }

    private static MapReplayRow Packet(IPEndPoint source, IPEndPoint destination) =>
        new("test.pcap", new(1, DateTimeOffset.UnixEpoch, "UDP", source, destination, 20, 20, [0xA1], 1), null, null);
}
