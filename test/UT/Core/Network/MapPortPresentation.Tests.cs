using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class MapPortPresentationTests
{
    [Fact]
    public void Create_NoEdgesRetainsAllEndpointsInDetailsOnly()
    {
        var node = new MapNode("local", "Server", null,
            Enumerable.Range(3000, 48).Select(port => Pin("UDP", port)).ToArray());
        var result = MapPortPresentation.Create(new([node], [], 0), new());
        Assert.Empty(Assert.Single(result.Diagram.Nodes).Pins);
        Assert.Equal(48, result.Inactive(node.Key).Count());
        Assert.Equal(48, node.Pins.Length);
    }

    [Fact]
    public void Create_ObservedUdpPromotesSpecificAddressAndDoesNotCountItsWildcard()
    {
        var bind = Pin("UDP", 3000, IPAddress.Any);
        var promoted = Pin("UDP", 3000);
        var other = Pin("UDP", 3001);
        var tcp = Pin("TCP", 3000, IPAddress.Any);
        var node = new MapNode("local", "Server", null, [bind, promoted, other, tcp]);
        var peer = new MapNode("peer", "Client", null, [Pin("UDP", 4000)]);
        var edge = Edge(node, promoted, peer, peer.Pins[0], "flow");
        var result = MapPortPresentation.Create(new([node, peer], [edge], 0), new());
        Assert.Equal(promoted, Assert.Single(result.Diagram.Nodes[0].Pins));
        Assert.Equal(new[] { other, tcp }, result.Inactive(node.Key));
    }

    [Fact]
    public void Create_CollapsedBundleMembersAreNotCountedAsInactive()
    {
        var left = new MapNode("left", "One", null, [Pin("TCP", 3000), Pin("TCP", 3001)]);
        var right = new MapNode("right", "Two", null, [Pin("TCP", 4000), Pin("TCP", 4001)]);
        var graph = new MapGraph([left, right], [Edge(left, left.Pins[0], right, right.Pins[0], "a"),
            Edge(left, left.Pins[1], right, right.Pins[1], "b")], 0);
        var bundles = new MapLinkBundles();
        var result = MapPortPresentation.Create(bundles.Apply(graph), bundles);
        Assert.Empty(result.Inactive(left.Key));
        Assert.Single(result.Diagram.Nodes[0].Pins);
        Assert.Equal(2, bundles.Members(Assert.Single(result.Diagram.Edges)).Count);
    }

    [Fact]
    public void Create_SelfBundleAggregatesLivePinsButKeepsEachPinForReplay()
    {
        var node = new MapNode("local", "Server", null, [Pin("TCP", 3000), Pin("TCP", 3001), Pin("TCP", 4000), Pin("TCP", 4001)]);
        var graph = new MapGraph([node], [Edge(node, node.Pins[0], node, node.Pins[2], "a"),
            Edge(node, node.Pins[1], node, node.Pins[3], "b")], 0);
        var bundles = new MapLinkBundles();
        var result = MapPortPresentation.Create(bundles.Apply(graph), bundles);
        Assert.Empty(Assert.Single(result.Diagram.Nodes).Pins);
        Assert.Empty(result.Inactive(node.Key));
        Assert.Equal(node.Pins, result.SelfOnly(node.Key));
        var replay = MapPortPresentation.Create(bundles.Apply(graph), bundles, keepSelfPins: true);
        Assert.Equal(4, Assert.Single(replay.Diagram.Nodes).Pins.Length);
        Assert.Empty(replay.SelfOnly(node.Key));
    }

    [Fact]
    public void Create_PortWithSelfAndOtherProcessTrafficStaysVisible()
    {
        var both = Pin("UDP", 3000);
        var onlySelf = Pin("UDP", 3001);
        var unused = Pin("UDP", 3002);
        var node = new MapNode("local", "Server", null, [both, onlySelf, unused]);
        var peer = new MapNode("peer", "Same EXE, different PID", null, [Pin("UDP", 4000)]);
        var graph = new MapGraph([node, peer],
            [Edge(node, both, node, onlySelf, "self"), Edge(node, both, peer, peer.Pins[0], "other")], 0);
        var result = MapPortPresentation.Create(graph, new());
        Assert.Equal(both, Assert.Single(result.Diagram.Nodes[0].Pins));
        Assert.Equal(onlySelf, Assert.Single(result.SelfOnly(node.Key)));
        Assert.Equal(unused, Assert.Single(result.Inactive(node.Key)));
    }

    private static MapPin Pin(string protocol, int port, IPAddress? ip = null)
    {
        var endpoint = new IPEndPoint(ip ?? IPAddress.Loopback, port);
        return new(CommunicationMap.PinKey(protocol, endpoint), endpoint, protocol, "");
    }

    private static MapEdge Edge(MapNode left, MapPin a, MapNode right, MapPin b, string key) =>
        new(key, left.Key, a.Key, right.Key, b.Key, MapServer.Unknown, a.Protocol);
}
