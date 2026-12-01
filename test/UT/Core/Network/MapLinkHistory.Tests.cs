using System.Net;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapLinkHistoryTests
{
    [Fact]
    public void Apply_KeepsAFleetingConnectionThenGraysAndRevivesIt()
    {
        var now = DateTimeOffset.UtcNow;
        var history = new MapLinkHistory();
        var (graph, report) = Fixture(now);
        var shown = history.Apply("set:A", graph, [report], now, observing: true);
        Assert.False(Assert.Single(shown.Edges).IsIdle);
        MapGraph empty = new([], [], 0);
        shown = history.Apply("set:A", empty, [], now.AddSeconds(16), observing: true);
        Assert.True(Assert.Single(shown.Edges).IsHistorical);
        Assert.False(Assert.Single(shown.Edges).IsIdle);
        Assert.All(shown.Nodes, node => Assert.True(node.Historical));
        shown = history.Apply("set:A", empty, [], now.AddSeconds(31), observing: true);
        Assert.True(Assert.Single(shown.Edges).IsIdle);
        Assert.Empty(history.Apply("set:B", empty, [], now.AddSeconds(31), observing: true).Edges);
        var returnAt = now.AddSeconds(45);
        shown = history.Apply("set:A", graph, [report with { Time = returnAt }], returnAt, observing: true);
        Assert.False(Assert.Single(shown.Edges).IsHistorical);
        Assert.False(Assert.Single(shown.Edges).IsIdle);
        Assert.All(shown.Nodes, node => Assert.False(node.Historical));
    }

    [Fact]
    public void Apply_PollingCannotInferSilenceWhileASocketRemainsConnected()
    {
        var now = DateTimeOffset.UtcNow;
        var history = new MapLinkHistory();
        var (graph, report) = Fixture(now);
        var wrongOwner = report with { Pid = 999 };
        history.Apply("scope", graph, [], now, observing: false);
        var late = now.AddMinutes(1);
        Assert.False(Assert.Single(history.Apply("scope", graph, [], late, false).Edges).IsIdle);
        Assert.True(Assert.Single(history.Apply("scope", graph, [wrongOwner with { Time = late }], late, true).Edges).IsIdle);
        Assert.True(Assert.Single(history.Apply("scope", new([], [], 0), [], late, false).Edges).IsIdle);
    }

    private static (MapGraph, MapTraffic) Fixture(DateTimeOffset now)
    {
        IPEndPoint a = new(IPAddress.Loopback, 7070), b = new(IPAddress.Loopback, 8080);
        var p = new MapProcess(42, "Test", null, now.AddMinutes(-1).UtcTicks);
        string ap = CommunicationMap.PinKey("TCP", a), bp = CommunicationMap.PinKey("TCP", b);
        var e = new MapEdge("test", p.Key, ap, "b", bp, MapServer.Unknown);
        return (new([new(p.Key, "Test", p, [new(ap, a, "TCP", "")]),
            new("b", "Host", null, [new(bp, b, "TCP", "")])], [e], 0), new(now, p.Pid, "TCP", a, b, true, 20));
    }
}
