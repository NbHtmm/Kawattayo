using System.Net;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class CommunicationMapTests
{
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
}
