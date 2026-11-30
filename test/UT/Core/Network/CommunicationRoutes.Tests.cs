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
            pair => Math.Min(pair.first.First.X, pair.first.Second.X) <= Math.Max(pair.second.First.X, pair.second.Second.X) &&
                Math.Min(pair.second.First.X, pair.second.Second.X) <= Math.Max(pair.first.First.X, pair.first.Second.X) &&
                Math.Min(pair.first.First.Y, pair.first.Second.Y) <= Math.Max(pair.second.First.Y, pair.second.Second.Y) &&
                Math.Min(pair.second.First.Y, pair.second.Second.Y) <= Math.Max(pair.first.First.Y, pair.first.Second.Y));
    }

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
}
