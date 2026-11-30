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
}
