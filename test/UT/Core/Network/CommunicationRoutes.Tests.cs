using System.Net;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class CommunicationRoutesTests
{
    [Fact]
    public void Route_PinsEndOnBoxesAndDetoursAroundTheMiddleBox()
    {
        MapPin a = new("a", IPEndPoint.Parse("127.0.0.1:1"), "TCP", "");
        MapPin b = new("b", IPEndPoint.Parse("127.0.0.1:2"), "TCP", "");
        var graph = new MapGraph([new("left", "left", null, [a]), new("middle", "middle", null, []), new("right", "right", null, [b])],
            [new("line", "left", "a", "right", "b", MapServer.Unknown)], 0);
        var points = CommunicationRoutes.Route(graph,
            new Dictionary<string, (int, int)> { ["left"] = (0, 0), ["middle"] = (1, 0), ["right"] = (2, 0) });
        var route = points.Routes["line"];
        Assert.Equal(points.Boxes["left"].Pins["a"].Point, route[0]);
        Assert.Equal(points.Boxes["right"].Pins["b"].Point, route[^1]);
        var box = points.Boxes["middle"];
        Assert.Contains(route, p => p.Y < box.Y || p.Y > box.Y + box.Height);
        Assert.All(route.Zip(route.Skip(1)), s => Assert.True(s.First.X == s.Second.X || s.First.Y == s.Second.Y));
    }

    [Fact]
    public void Route_OrdersPortsByPeerAndKeepsLongOutsideLinkClear()
    {
        var process = new MapNode("controller", "Controller", null, [Pin("local", 100), Pin("outside", 200), Pin("lower", 300, "UDP")]);
        var graph = new MapGraph([process, new("server", "Server", null, [Pin("accept", 400)]),
            new("remote", "External", null, [Pin("in", 500)]), new("viewer", "Viewer", null, [Pin("udp", 600, "UDP")])],
            [new("tcp", "controller", "local", "server", "accept", MapServer.Right),
             new("ext", "controller", "outside", "remote", "in", MapServer.Unknown),
             new("udp", "controller", "lower", "viewer", "udp", MapServer.Unknown, "UDP")], 0);

        var drawing = CommunicationRoutes.Route(graph, new Dictionary<string, (int, int)>
        {
            ["controller"] = (0, 0), ["server"] = (1, 0), ["remote"] = (2, 0), ["viewer"] = (0, 1)
        });
        var pins = drawing.Boxes["controller"].Pins;
        Assert.True(pins["outside"].Point.Y < pins["local"].Point.Y);
        Assert.True(pins["local"].Point.Y < pins["lower"].Point.Y);
        AssertClear(drawing, "ext", "tcp");
        AssertClear(drawing, "ext", "udp");
        AssertClear(drawing, "tcp", "udp");
    }

    [Fact]
    public void Route_ParallelLinksUseConsistentFacingPortOrder()
    {
        var graph = new MapGraph([new("a", "A", null, [Pin("first", 100), Pin("second", 200)]),
            new("b", "B", null, [Pin("high", 900), Pin("low", 800)])],
            [new("x", "a", "first", "b", "high", MapServer.Unknown),
             new("y", "a", "second", "b", "low", MapServer.Unknown)], 0);
        var places = new Dictionary<string, (int, int)> { ["a"] = (0, 0), ["b"] = (1, 0) };
        AssertClear(CommunicationRoutes.Route(graph, places), "x", "y");
    }

    private static MapPin Pin(string key, int port, string protocol = "TCP") =>
        new(key, new IPEndPoint(IPAddress.Loopback, port), protocol, "");

    private static void AssertClear(MapDrawing drawing, string one, string two)
    {
        var a = drawing.Routes[one];
        var b = drawing.Routes[two];
        Assert.DoesNotContain(from first in a.Zip(a.Skip(1)) from second in b.Zip(b.Skip(1)) select (first, second),
            pair => Intersects(pair.first.First, pair.first.Second, pair.second.First, pair.second.Second));
    }

    private static bool Intersects(MapPoint a, MapPoint b, MapPoint c, MapPoint d)
    {
        bool overlaps = Math.Min(a.X, b.X) <= Math.Max(c.X, d.X) && Math.Min(c.X, d.X) <= Math.Max(a.X, b.X) &&
            Math.Min(a.Y, b.Y) <= Math.Max(c.Y, d.Y) && Math.Min(c.Y, d.Y) <= Math.Max(a.Y, b.Y);
        return overlaps && Side(a, b, c) * Side(a, b, d) <= 0 && Side(c, d, a) * Side(c, d, b) <= 0;
    }

    private static int Side(MapPoint a, MapPoint b, MapPoint p) =>
        Math.Sign((b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Route_FacingPinsUseConfiguredStyle(bool preferStraight)
    {
        var graph = new MapGraph([new("a", "A", null, [Pin("pa", 100)]),
            new("b", "B", null, [Pin("pb", 200)])],
            [new("line", "a", "pa", "b", "pb", MapServer.Unknown)], 0);
        var drawing = CommunicationRoutes.Route(graph,
            new Dictionary<string, (int, int)> { ["a"] = (0, 0), ["b"] = (1, 1) }, preferStraight);
        var route = drawing.Routes["line"];
        Assert.Equal(drawing.Boxes["a"].Pins["pa"].Point, route[0]);
        Assert.Equal(drawing.Boxes["b"].Pins["pb"].Point, route[^1]);
        Assert.Equal(preferStraight, route.Length == 2);
        Assert.Equal(preferStraight, route.Zip(route.Skip(1)).Any(s => s.First.X != s.Second.X && s.First.Y != s.Second.Y));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Route_BoxesInSameLaneUseFacingTopAndBottomPins(bool preferStraight)
    {
        var graph = new MapGraph([new("a", "A", null, [Pin("p", 100)]),
            new("b", "B", null, [Pin("q", 200)])],
            [new("line", "a", "p", "b", "q", MapServer.Unknown)], 0);
        var drawing = CommunicationRoutes.Route(graph,
            new Dictionary<string, (int, int)> { ["a"] = (1, 0), ["b"] = (1, 1) }, preferStraight);
        var a = drawing.Boxes["a"].Pins["p"];
        var b = drawing.Boxes["b"].Pins["q"];
        Assert.Equal(MapPinSide.Bottom, a.Side);
        Assert.Equal(MapPinSide.Top, b.Side);
        Assert.Equal(a.Point.X, b.Point.X);
        Assert.Equal(new[] { a.Point, b.Point }, drawing.Routes["line"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Route_InternalDetoursStayLeftOfExternalBoundary(bool preferStraight)
    {
        var graph = new MapGraph([new("upper", "Upper", null, [Pin("a", 100), Pin("out", 101)]),
            new("lower", "Lower", null, [Pin("b", 200)]), new("blocking", "Blocking", null, []),
            new("remote:192.0.2.10", "External", null, [Pin("in", 443)])],
            [new("internal", "upper", "a", "lower", "b", MapServer.Unknown),
             new("external", "upper", "out", "remote:192.0.2.10", "in", MapServer.Unknown)], 0);
        var drawing = CommunicationRoutes.Route(graph, new Dictionary<string, (int, int)>
        {
            ["upper"] = (1, 0), ["blocking"] = (1, 1), ["lower"] = (1, 2), ["remote:192.0.2.10"] = (2, 1)
        }, preferStraight);

        Assert.All(drawing.Routes["internal"], p => Assert.True(p.X < CommunicationRoutes.ExternalZoneStart));
        Assert.True(drawing.Routes["internal"].Length > 2);
        Assert.Contains(drawing.Routes["external"], p => p.X >= CommunicationRoutes.ExternalZoneStart);
    }

    [Fact]
    public void Route_VerticalConnectionDetoursAroundOccupiedMiddleSlot()
    {
        var graph = new MapGraph([new("a", "A", null, [Pin("p", 100)]),
            new("blocking", "Blocking", null, []), new("b", "B", null, [Pin("q", 200)])],
            [new("line", "a", "p", "b", "q", MapServer.Unknown)], 0);
        var drawing = CommunicationRoutes.Route(graph,
            new Dictionary<string, (int, int)> { ["a"] = (1, 0), ["blocking"] = (1, 1), ["b"] = (1, 2) });
        var block = drawing.Boxes["blocking"];
        Assert.Contains(drawing.Routes["line"], p => p.X < block.X || p.X > block.X + block.Width);
    }
}
