using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class MapReplayParticipantsTests
{
    [Fact]
    public void ObserveThrough_AllParticipantsShowsFutureBoxesButNotFuturePortsOrWires()
    {
        var rows = new[] { Row(1, "1", "計測機", "127.0.0.1", "127.0.0.2"),
            Row(2, "2", "表示機", "127.0.0.1", "127.0.0.3") };
        var sut = new MapReplayTopology(rows);

        var first = sut.ObserveThrough(0);
        Assert.Single(first.Edges);
        Assert.Equal(2, first.Nodes.Length);
        var all = sut.ObserveThrough(0, allParticipants: true);
        Assert.Single(all.Edges);
        Assert.Equal(4, all.Nodes.Length);
        var next = Assert.Single(all.Nodes, node => node.Machine == "2");
        Assert.Equal("表示機", next.MachineLabel);
        Assert.Empty(next.Pins);
        var last = sut.ObserveThrough(1, allParticipants: true);
        Assert.Equal(2, last.Edges.Length);
        Assert.NotEmpty(Assert.Single(last.Nodes, node => node.Machine == "2").Pins);
        Assert.Equal(2, sut.ObserveThrough(0).Nodes.Length);
    }

    [Fact]
    public void DevicesAtSamePidAndExePathHaveDifferentNodes()
    {
        var sut = new MapReplayTopology([Row(1, "1", "左側", "127.0.0.1", "127.0.0.2"),
            Row(2, "2", "右側", "127.0.0.1", "127.0.0.2")]);

        var graph = sut.ObserveThrough(1, allParticipants: true);
        Assert.Equal(2, graph.Edges.Length);
        var processes = graph.Nodes.Where(node => node.Process is not null).ToArray();
        Assert.Equal(new[] { "1", "2" }, processes.Select(node => node.Machine));
        Assert.Equal(2, processes.Select(node => node.Key).Distinct().Count());
    }

    private static MapReplayRow Row(int number, string machine, string label, string source, string destination)
    {
        var packet = new MapReplayPacket(number, DateTimeOffset.UnixEpoch.AddSeconds(number), "UDP",
            new(IPAddress.Parse(source), 5010), new(IPAddress.Parse(destination), 5011), 24, 24, [], 0);
        return new("packets.pcap", packet, new(10, 5, "Station.exe", @"C:\Station.exe")
            { Machine = machine, MachineLabel = label }, null) { Machine = machine, MachineLabel = label };
    }
}
