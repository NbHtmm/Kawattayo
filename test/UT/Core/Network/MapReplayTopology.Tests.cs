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

    [Fact]
    public void FindNearest_UsesTheClosestPacketOnTheSelectedLine()
    {
        var a = new IPEndPoint(IPAddress.Loopback, 1000);
        var b = new IPEndPoint(IPAddress.Loopback, 2000);
        var c = new IPEndPoint(IPAddress.Loopback, 3000);
        var ab = Packet(a, b);
        var ac = Packet(a, c);
        var topology = new MapReplayTopology([ab, ac, ac, ab, ac, ab]);
        Assert.Equal(ab.FlowKey, topology.FlowAt(0));
        Assert.Null(topology.FlowAt(-1));
        Assert.Equal(3, topology.FindNearest(ab.FlowKey, 2));
        Assert.Equal(3, topology.FindNearest(ab.FlowKey, 4));
        Assert.Equal(5, topology.FindNearest(ab.FlowKey, 99));
        Assert.Null(topology.FindNearest("missing", 4));
    }

    [Fact]
    public void ObserveThrough_RetainsASelectedFlowBeyondTheIndexCacheLimit()
    {
        var origin = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9000);
        var target = IPAddress.Parse("192.0.2.2");
        var rows = Enumerable.Range(1, 4100).Select(port => Packet(origin, new IPEndPoint(target, port))).ToArray();
        var topology = new MapReplayTopology(rows);
        Assert.Equal(rows[^1].FlowKey, topology.FlowAt(rows.Length - 1));
        var graph = topology.ObserveThrough(rows.Length - 1);
        Assert.Equal(42, graph.Edges.Length);
        Assert.Equal(rows.Length - graph.Edges.Length, graph.Omitted);
        Assert.Equal(MapDataDirection.ToRight, graph.Edges.Single(edge => edge.Key == rows[^1].FlowKey).Data);
    }

    [Fact]
    public void Participants_MarkOnlyAddressesOutsideTheRecordedPcAsExternal()
    {
        var app = new MapReplayOwner(10, 1, "client", @"C:\demo\client.exe");
        var own = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 5000);
        var remote = new IPEndPoint(IPAddress.Parse("198.51.100.20"), 443);
        var unowned = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 6000);
        var loopback = new IPEndPoint(IPAddress.Loopback, 7000);
        var topology = new MapReplayTopology([
            Packet(own, remote) with { SourceOwner = app },
            Packet(unowned, loopback)]);
        var nodes = topology.Participants.ToDictionary(node => node.ReplayAddress?.ToString() ?? node.Name);
        Assert.True(nodes["198.51.100.20"].ReplayExternal);
        // プロセスと照合できた PC のアドレス・ループバック・照合済みのプロセスは、記録した PC の中として扱う。
        Assert.False(nodes["192.0.2.10"].ReplayExternal);
        Assert.False(nodes["127.0.0.1"].ReplayExternal);
        Assert.False(topology.Participants.Single(node => node.Process is not null).ReplayExternal);

        // プロセスの照合が一つもない記録では、どこが PC の外か判断できないため印を付けない。
        var unknown = new MapReplayTopology([Packet(own, remote)]);
        Assert.All(unknown.Participants, node => Assert.False(node.ReplayExternal));
    }

    private static MapReplayRow Packet(IPEndPoint source, IPEndPoint destination) =>
        new("test.pcap", new(1, DateTimeOffset.UnixEpoch, "UDP", source, destination, 20, 20, [0xA1], 1), null, null);

    [Fact]
    public void Links_ListEveryFlowIncludingLinesBeyondTheVisibleLimit()
    {
        var origin = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9000);
        var rows = Enumerable.Range(1, 60).Select(host => Packet(origin, new IPEndPoint(IPAddress.Parse("192.0.2." + (host + 1)), 80)))
            .Append(Packet(origin, origin)).ToArray();
        var topology = new MapReplayTopology(rows);
        Assert.Equal(42, topology.ObserveThrough(rows.Length - 1, overview: true).Edges.Length);
        // 表示する線の上限を超えた通信も、箱の配置を決める材料として返す。同じ箱の中の通信も含む。
        var links = topology.Links.ToArray();
        Assert.Equal(61, links.Length);
        Assert.Equal(60, links.Count(link => link.Left != link.Right));
        Assert.All(links, link => Assert.Contains(topology.Participants, node => node.Key == link.Left));
    }
}
