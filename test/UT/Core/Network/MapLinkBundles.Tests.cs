using System.Net;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapLinkBundlesTests
{
    [Fact]
    public void Apply_CombinesPortsOnlyWithinTheSameProcessPairAddressPairAndProtocol()
    {
        var loop = IPAddress.Loopback;
        var another = IPAddress.Parse("127.0.0.2");
        MapPin Pin(string key, int port, IPAddress addr, string protocol = "TCP") => new(key, new(addr, port), protocol, "");
        MapNode[] nodes = [
            new("a", "a", null, [Pin("a1", 1000, loop), Pin("a2", 1001, loop), Pin("u1", 1000, loop, "UDP")]),
            new("b", "b", null, [Pin("b1", 2000, loop), Pin("b2", 2001, loop), Pin("b3", 2002, another), Pin("u2", 2000, loop, "UDP")]),
            new("c", "c", null, [Pin("c1", 2000, loop)])];
        MapEdge[] edges = [
            new("1", "a", "a1", "b", "b1", MapServer.Right, Data: MapDataDirection.ToRight),
            new("2", "b", "b2", "a", "a2", MapServer.Left, Data: MapDataDirection.ToRight),
            new("3", "a", "a1", "b", "b3", MapServer.Right),
            new("4", "a", "u1", "b", "u2", MapServer.Unknown, "UDP"),
            new("5", "a", "a1", "c", "c1", MapServer.Right)];
        var projection = new MapLinkBundles();
        var display = projection.Apply(new(nodes, edges, 0));

        Assert.Same(nodes, display.Nodes);
        Assert.Equal(4, display.Edges.Length);
        var bundled = Assert.Single(display.Edges, edge => edge.Key.StartsWith("bundle:"));
        Assert.Equal(MapDataDirection.ToRight | MapDataDirection.ToLeft, bundled.Data);
        Assert.Equal(MapServer.Right, bundled.Server);
        var members = projection.Members(bundled);
        Assert.Equal(new[] { "1", "2" }, members.Select(m => m.Key));
        Assert.All(members, edge => Assert.Equal("a", edge.LeftNode));
        Assert.Equal("b2", members[1].RightPin);
        projection.Clear();
        Assert.Same(bundled, Assert.Single(projection.Members(bundled)));
    }
}
