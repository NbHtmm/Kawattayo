using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class MapReplayParticipantsTests
{
    [Fact]
    public void ObserveThrough_OverviewShowsFutureBoxesPinsAndWires_ButHighlightsOnlyTheCurrentPacket()
    {
        var rows = new[] { Row(1, "1", "計測機", "127.0.0.1", "127.0.0.2"),
            Row(2, "2", "表示機", "127.0.0.1", "127.0.0.3") };
        var sut = new MapReplayTopology(rows);

        var first = sut.ObserveThrough(0);
        Assert.Single(first.Edges);
        Assert.Equal(2, first.Nodes.Length);
        var all = sut.ObserveThrough(0, overview: true);
        Assert.Equal(2, all.Edges.Length);
        Assert.NotEqual(MapDataDirection.None, all.Edges.Single(edge => edge.Key == rows[0].FlowKey).Data);
        Assert.Equal(MapDataDirection.None, all.Edges.Single(edge => edge.Key == rows[1].FlowKey).Data);
        Assert.Equal(4, all.Nodes.Length);
        var next = Assert.Single(all.Nodes, node => node.Machine == "2");
        Assert.Equal("表示機", next.MachineLabel);
        Assert.Single(next.Pins);
        var future = all.Edges.Single(edge => edge.Key == rows[1].FlowKey);
        string peer = future.LeftNode == next.Key ? future.RightNode : future.LeftNode;
        Assert.Equal(next.Key, sut.OwnedNeighbor(peer));
        Assert.Null(sut.OwnedNeighbor(next.Key));
        var last = sut.ObserveThrough(1, overview: true);
        Assert.Equal(2, last.Edges.Length);
        Assert.Same(all.Nodes, last.Nodes);
        Assert.NotEqual(MapDataDirection.None, last.Edges.Single(edge => edge.Key == rows[1].FlowKey).Data);
        Assert.Equal(2, sut.ObserveThrough(0).Nodes.Length);
    }

    [Fact]
    public void DevicesAtSamePidAndExePathHaveDifferentNodes()
    {
        var sut = new MapReplayTopology([Row(1, "1", "左側", "127.0.0.1", "127.0.0.2"),
            Row(2, "2", "右側", "127.0.0.1", "127.0.0.2")]);

        var graph = sut.ObserveThrough(1, overview: true);
        Assert.Equal(2, graph.Edges.Length);
        var processes = graph.Nodes.Where(node => node.Process is not null).ToArray();
        Assert.Equal(new[] { "1", "2" }, processes.Select(node => node.Machine));
        Assert.Equal(2, processes.Select(node => node.Key).Distinct().Count());
    }

    [Fact]
    public void ObserveThrough_OverviewStillKeepsCurrentFlowWhenRenderingLimitIsReached()
    {
        var first = Row(1, "1", "計測機", "127.0.0.1", "127.0.0.2");
        var second = Row(2, "2", "表示機", "127.0.0.1", "127.0.0.3");
        var topology = new MapReplayTopology([first, second]);

        var graph = topology.ObserveThrough(1, limit: 1, overview: true);
        Assert.Equal(1, graph.Omitted);
        Assert.Equal(second.FlowKey, Assert.Single(graph.Edges).Key);
        Assert.NotEmpty(Assert.Single(graph.Nodes, node => node.Machine == "2").Pins);
    }

    private static MapReplayRow Row(int number, string machine, string label, string source, string destination)
    {
        var packet = new MapReplayPacket(number, DateTimeOffset.UnixEpoch.AddSeconds(number), "UDP",
            new(IPAddress.Parse(source), 5010), new(IPAddress.Parse(destination), 5011), 24, 24, [], 0);
        return new("packets.pcap", packet, new(10, 5, "Station.exe", @"C:\Station.exe")
            { Machine = machine, MachineLabel = label }, null) { Machine = machine, MachineLabel = label };
    }
}
