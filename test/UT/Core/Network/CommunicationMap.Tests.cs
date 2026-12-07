using System.Net;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class CommunicationMapTests
{
    [Fact]
    public void Build_ExternalSetMemberIncludesOnlyItsTrafficWithoutSelectedLocalProcess()
    {
        var local = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 40000);
        var host = new IPEndPoint(IPAddress.Parse("198.51.100.5"), 443);
        var other = new IPEndPoint(IPAddress.Parse("198.51.100.6"), 443);
        var process = new MapProcess(15, "fixture", null, 1);
        var now = DateTimeOffset.UtcNow;
        var snapshot = new MapSnapshot(now, [new(15, "TCP", local, host, 5), new(15, "TCP", local, other, 5)],
            new Dictionary<int, MapProcess> { [15] = process }, [], false);
        MapTraffic[] events = [new(now, 15, "UDP", local, host, true, 8), new(now, 15, "UDP", local, other, true, 8)];
        var graph = CommunicationMap.Build(snapshot, new HashSet<int>(), traffic: events,
            externalMembers: new HashSet<string> { "remote:198.51.100.5" });
        Assert.Equal(2, graph.Edges.Length);
        Assert.All(graph.Edges, edge => Assert.Equal("remote:198.51.100.5", edge.RightNode));
        Assert.DoesNotContain(graph.Nodes, node => node.Key == "remote:198.51.100.6");
    }

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly IPEndPoint Client = IPEndPoint.Parse("127.0.0.1:53001");
    private static readonly IPEndPoint Server = IPEndPoint.Parse("127.0.0.1:5000");
    private static readonly IPEndPoint Remote = IPEndPoint.Parse("192.0.2.1:443");
    private static MapSnapshot Snapshot(params MapSocket[] sockets) => new(Now, sockets,
        new Dictionary<int, MapProcess> { [10] = new(10, "client", null, Now.UtcTicks - 10), [20] = new(20, "server", null, Now.UtcTicks - 10) }, [], false);

    [Fact]
    public void LoopbackAndWildcardListener_FormOneEdgeWithRolesButNoTrafficDirection()
    {
        var graph = CommunicationMap.Build(Snapshot(new(10, "TCP", Client, Server, 5),
            new(20, "TCP", Server, Client, 5), new(20, "TCP", new(IPAddress.Any, 5000), null, 2)),
            new HashSet<int> { 10, 20 });
        var line = Assert.Single(graph.Edges);
        Assert.Equal(MapServer.Right, line.Server);
        Assert.Equal(MapDataDirection.None, line.Data);
        Assert.Equal(2, graph.Nodes.Length);
    }

    [Fact]
    public void UdpBinding_DoesNotCreateEdgeUntilTrafficIsObserved()
    {
        var snapshot = Snapshot(new(10, "UDP", Client, null, 0), new(20, "UDP", Server, null, 0));
        HashSet<int> pids = [10, 20];
        Assert.Empty(CommunicationMap.Build(snapshot, pids).Edges);
        MapTraffic[] samples = [new(Now, 10, "UDP", Client, Server, true, 64),
            new(Now, 20, "UDP", Server, Client, true, 16)];
        var edge = Assert.Single(CommunicationMap.Build(snapshot, pids, traffic: samples).Edges);
        Assert.Equal(MapServer.Unknown, edge.Server);
        Assert.Equal(MapDataDirection.ToLeft | MapDataDirection.ToRight, edge.Data);
    }

    [Fact]
    public void ExternalTcp_StaysDirectionlessUntilActualReceive()
    {
        var snapshot = Snapshot(new MapSocket(10, "TCP", Client, Remote, 5));
        var line = Assert.Single(CommunicationMap.Build(snapshot, new HashSet<int> { 10 }, traffic:
            [new(Now, 10, "TCP", Remote, Client, false, 12)]).Edges);
        Assert.Equal(MapServer.Unknown, line.Server);
        Assert.Equal(MapDataDirection.ToLeft, line.Data);
        Assert.StartsWith("remote:", line.RightNode);
    }

    [Fact]
    public void SamePidFromBeforeStart_IsExcluded()
    {
        var snapshot = Snapshot(new MapSocket(10, "UDP", Client, null, 0));
        Assert.Empty(CommunicationMap.Build(snapshot, new HashSet<int> { 10 }, traffic:
            [new(Now.AddSeconds(-1), 10, "UDP", Client, Server, true, 12)]).Edges);
    }

    [Fact]
    public void IncrementalLayout_KeepsOldSlotsWhenNewPeerAppears()
    {
        var layout = new CommunicationMapLayout();
        HashSet<int> pids = [10, 20];
        var first = CommunicationMap.Build(Snapshot(new MapSocket(10, "TCP", Client, Remote, 5)), pids);
        var positions = layout.Place(first).ToDictionary();
        var second = CommunicationMap.Build(Snapshot(new(10, "TCP", Client, Remote, 5),
            new(20, "TCP", Server, IPEndPoint.Parse("192.0.2.8:443"), 5)), pids);
        var placed = layout.Place(second);
        foreach (var old in positions)
        {
            Assert.Equal(old.Value, placed[old.Key]);
        }
        Assert.Equal(2, placed["remote:192.0.2.8"].Lane);
    }

    [Fact]
    public void Layout_PutsHubNearCenterAndKeepsExternalHostsSeparate()
    {
        MapNode[] nodes = new[] { "another", "client-a", "client-b", "hub", "logger", "remote:192.0.2.5" }
            .Select(key => new MapNode(key, key, null, [])).ToArray();
        var graph = new MapGraph(nodes, [
            Edge("1", "hub", "client-a"), Edge("2", "hub", "client-b"),
            Edge("3", "hub", "logger"), Edge("4", "hub", "remote:192.0.2.5"),
            Edge("5", "another", "client-a"), Edge("6", "another", "client-a"),
            Edge("7", "another", "client-a"), Edge("8", "another", "client-a")], 0);
        var layout = new CommunicationMapLayout();

        var placed = layout.Place(graph).ToDictionary();
        Assert.Equal((1, 1), placed["hub"]);
        Assert.Equal((2, 1), placed["remote:192.0.2.5"]);
        Assert.InRange(Math.Abs(placed["client-a"].Slot - placed["hub"].Slot), 0, 1);
        Assert.Equal(nodes.Length, placed.Values.Distinct().Count());
        Assert.Equal(placed.OrderBy(p => p.Key), layout.Place(graph with { Nodes = nodes.Reverse().ToArray(),
            Edges = graph.Edges.Reverse().ToArray() }, reset: true).OrderBy(p => p.Key));

        static MapEdge Edge(string key, string left, string right) => new(key, left, "a", right, "b", MapServer.Unknown);
    }

    [Fact]
    public void Layout_SwapsBoxesToEliminateCrossingsInSmallGraph()
    {
        var nodes = new[] { "a", "b", "c", "d", "e", "f" }.Select(key => new MapNode(key, key, null, [])).ToArray();
        (string From, string To)[] endpoints = [("a", "c"), ("a", "d"), ("a", "e"), ("a", "f"), ("b", "c"), ("b", "d")];
        var edges = endpoints.Select(p => new MapEdge(p.From + p.To, p.From, "out", p.To, "in", MapServer.Unknown)).ToArray();
        var placed = new CommunicationMapLayout().Place(new MapGraph(nodes, edges, 0));
        var segments = endpoints.Select(p => (A: placed[p.From], B: placed[p.To])).ToArray();

        Assert.DoesNotContain(from first in segments from second in segments select (first, second), p =>
            Side(p.first.A, p.first.B, p.second.A) * Side(p.first.A, p.first.B, p.second.B) < 0 &&
            Side(p.second.A, p.second.B, p.first.A) * Side(p.second.A, p.second.B, p.first.B) < 0);

        static int Side((int Lane, int Slot) a, (int Lane, int Slot) b, (int Lane, int Slot) p) =>
            (b.Lane - a.Lane) * (p.Slot - a.Slot) - (b.Slot - a.Slot) * (p.Lane - a.Lane);
    }

    [Fact]
    public void Build_UdpToOwnAdapterIsLocalButOtherLanIpIsExternal()
    {
        var now = DateTimeOffset.UtcNow;
        var own = IPAddress.Parse("192.0.2.10");
        var source = new IPEndPoint(own, 5100);
        var localTarget = new IPEndPoint(own, 6100);
        var remoteTarget = new IPEndPoint(IPAddress.Parse("192.0.2.20"), 6100);
        var snapshot = new MapSnapshot(now,
            [new(20, "UDP", localTarget, null, 0)],
            new Dictionary<int, MapProcess>
            {
                [10] = new(10, "Sender", null, now.AddMinutes(-1).UtcTicks),
                [20] = new(20, "Receiver", null, now.AddMinutes(-1).UtcTicks)
            }, [], false) { LocalAddresses = new HashSet<IPAddress> { own } };
        var graph = CommunicationMap.Build(snapshot, new HashSet<int> { 10 }, traffic:
            [new(now, 10, "UDP", source, localTarget, true, 5),
             new(now, 10, "UDP", source, remoteTarget, true, 5)]);
        Assert.Equal(2, graph.Edges.Length);
        Assert.Contains(graph.Nodes, n => n.Process?.Pid == 20);
        Assert.Contains(graph.Nodes, n => n.Key == "remote:192.0.2.20");
        Assert.DoesNotContain(graph.Nodes, n => n.Key == "remote:192.0.2.10");
    }

    [Fact]
    public void PlannedLayout_PutsBoxesAtPlannedPlacesWhateverOrderTheyAppear()
    {
        MapNode[] nodes = new[] { "hub", "x", "y", "z" }.Select(key => new MapNode(key, key, null, [])).ToArray();
        var plan = new MapLayoutPlan(new Dictionary<string, (int Lane, int Slot)>
        {
            ["hub"] = (1, 1), ["x"] = (2, 0), ["y"] = (0, 1), ["z"] = (2, 2)
        }, 3, 3);
        var layout = new CommunicationMapLayout();
        Assert.Equal(new MapGridShape(3, 2), layout.Shape);
        layout.UsePlan(plan);
        // 再生では外部の区画を持たない。まだ出ていない箱の行と列も確保する。
        Assert.Equal(new MapGridShape(3, 3, 3), layout.Shape);

        var late = layout.Place(new([nodes[3], nodes[0]], [], 0)).ToDictionary();
        Assert.Equal((2, 2), late["z"]);
        Assert.Equal((1, 1), late["hub"]);
        var extra = new MapNode("extra", "extra", null, []);
        var all = layout.Place(new([extra, .. nodes], [], 0));
        Assert.All(plan.Places, pair => Assert.Equal(pair.Value, all[pair.Key]));
        // 計画にない箱は、計画の行より下へ置く。
        Assert.Equal((0, 3), all["extra"]);

        layout.UsePlan(null);
        Assert.Equal(new MapGridShape(3, 2), layout.Shape);
    }

    [Fact]
    public void Layout_SpreadsManyExternalHostsOverSeveralColumnsAndKeepsThemWhenAHostAppears()
    {
        MapNode[] nodes = [new("app", "app", null, []),
            .. Enumerable.Range(1, 18).Select(i => new MapNode($"remote:192.0.2.{i}", "host", null, []))];
        MapEdge[] edges = nodes.Skip(1).Select(node => new MapEdge(node.Key, "app", "a", node.Key, "b", MapServer.Unknown)).ToArray();
        var layout = new CommunicationMapLayout();
        var placed = layout.Place(new(nodes, edges, 0)).ToDictionary();
        Assert.True(layout.Shape.Lanes > 3, $"lanes {layout.Shape.Lanes}");
        Assert.Equal(2, layout.Shape.ExternalLane);
        Assert.Equal(1, placed["app"].Lane);
        Assert.All(nodes.Skip(1), node => Assert.InRange(placed[node.Key].Lane, 2, layout.Shape.Lanes - 1));
        Assert.True(placed.Values.Max(place => place.Slot) < 17);

        var added = new MapNode("remote:192.0.2.99", "host", null, []);
        var next = layout.Place(new([.. nodes, added],
            [.. edges, new MapEdge("new", "app", "a", added.Key, "b", MapServer.Unknown)], 0));
        Assert.All(placed, pair => Assert.Equal(pair.Value, next[pair.Key]));
        Assert.InRange(next[added.Key].Lane, 2, layout.Shape.Lanes - 1);
        Assert.Equal(nodes.Length + 1, next.Values.Distinct().Count());
    }
}
