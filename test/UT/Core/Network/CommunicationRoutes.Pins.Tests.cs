using System.Net;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class CommunicationRoutesPinsTests
{
    [Fact]
    public void ImproveStraightPins_RepairsAReversedBankInOneFaceOrderWithoutMovingBoxes()
    {
        const int count = 12;
        var left = Node("a", count);
        var right = Node("b", count);
        var wires = Enumerable.Range(0, count).Select(i =>
            new MapEdge($"wire:{i:D2}", left.Key, left.Pins[i].Key, right.Key, right.Pins[i].Key, MapServer.Unknown)).ToArray();
        var graph = new MapGraph([left, right], wires, 0);
        var boxes = new Dictionary<string, MapBox>
        {
            [left.Key] = new(40, 40, 140, 280, left.Pins.Select((pin, i) => (pin, i)).ToDictionary(
                p => p.pin.Key, p => new MapPinPlacement(new(180, 60 + 20 * p.i), MapPinSide.Right))),
            [right.Key] = new(360, 40, 140, 280, right.Pins.Select((pin, i) => (pin, i)).ToDictionary(
                p => p.pin.Key, p => new MapPinPlacement(new(360, 60 + 20 * (count - 1 - p.i)), MapPinSide.Left)))
        };

        Assert.Equal(66, CountInversions());
        CommunicationRoutes.ImproveStraightPins(graph, boxes);
        Assert.Equal(0, CountInversions());
        Assert.Equal((40, 40, 140, 280), Geometry(boxes["a"]));
        Assert.Equal((360, 40, 140, 280), Geometry(boxes["b"]));
        foreach (var box in boxes.Values)
        {
            var ordered = box.Pins.Values.Select(p => p.Point.Y).Order().ToArray();
            Assert.All(ordered.Zip(ordered.Skip(1)), p => Assert.True(p.Second - p.First >= 20));
        }

        int CountInversions() => (from i in Enumerable.Range(0, count)
            from j in Enumerable.Range(0, i)
            let a = boxes[left.Key].Pins[left.Pins[i].Key].Point.Y - boxes[left.Key].Pins[left.Pins[j].Key].Point.Y
            let b = boxes[right.Key].Pins[right.Pins[i].Key].Point.Y - boxes[right.Key].Pins[right.Pins[j].Key].Point.Y
            where a * b < 0 select i).Count();
    }

    [Fact]
    public void ImproveStraightPins_SlidesOnTheSameFaceToAvoidABoxWithoutBendingTheLine()
    {
        var left = Node("a", 1);
        var right = Node("b", 1);
        var graph = new MapGraph([left, right, Node("block", 0)],
            [new("wire", "a", "p0", "b", "p0", MapServer.Unknown)], 0);
        var boxes = new Dictionary<string, MapBox>
        {
            ["a"] = new(20, 30, 100, 150, new Dictionary<string, MapPinPlacement> { ["p0"] = new(new(120, 100), MapPinSide.Right) }),
            ["b"] = new(320, 30, 100, 150, new Dictionary<string, MapPinPlacement> { ["p0"] = new(new(320, 100), MapPinSide.Left) }),
            ["block"] = new(200, 85, 60, 20, new Dictionary<string, MapPinPlacement>())
        };
        CommunicationRoutes.ImproveStraightPins(graph, boxes);
        var a = boxes["a"].Pins["p0"];
        var b = boxes["b"].Pins["p0"];
        Assert.Equal(MapPinSide.Right, a.Side);
        Assert.Equal(MapPinSide.Left, b.Side);
        double Y(int x) => a.Point.Y + (b.Point.Y - a.Point.Y) * (x - a.Point.X) / (double)(b.Point.X - a.Point.X);
        Assert.True(Math.Min(Y(200), Y(260)) >= 105 || Math.Max(Y(200), Y(260)) <= 85);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Route_ManualWideBoxUsesTheFacingEdgeAndShortestAlignedPins(bool straightOnly)
    {
        var graph = new MapGraph([Node("a", 1), Node("b", 1)],
            [new("wire", "a", "p0", "b", "p0", MapServer.Unknown)], 0);
        var places = new Dictionary<string, (int, int)> { ["a"] = (0, 0), ["b"] = (0, 1) };
        var positions = new Dictionary<string, MapPoint> { ["a"] = new(60, 60), ["b"] = new(65, 200) };
        var sizes = new Dictionary<string, MapBoxSize> { ["a"] = new(600, 80) };
        var drawing = CommunicationRoutes.Route(graph, places, preferStraight: false, boundary: 950, positions: positions,
            straightOnly: straightOnly, sizes: sizes);
        var a = drawing.Boxes["a"].Pins["p0"];
        var b = drawing.Boxes["b"].Pins["p0"];

        Assert.Equal(MapPinSide.Bottom, a.Side);
        Assert.Equal(MapPinSide.Top, b.Side);
        Assert.Equal(a.Point.X, b.Point.X);
        Assert.Equal(new[] { a.Point, b.Point }, drawing.Routes["wire"]);
        var repeated = CommunicationRoutes.Route(graph, places, preferStraight: false, boundary: 950, positions: positions,
            straightOnly: straightOnly, sizes: sizes);
        Assert.Equal(drawing.Routes["wire"], repeated.Routes["wire"]);
    }

    [Fact]
    public void ImproveStraightPins_PrefersShorterWireWhenObstacleAndCrossingScoresAreEqual()
    {
        var graph = new MapGraph([Node("a", 1), Node("b", 1)],
            [new("wire", "a", "p0", "b", "p0", MapServer.Unknown)], 0);
        var boxes = new Dictionary<string, MapBox>
        {
            ["a"] = new(20, 30, 100, 150, new Dictionary<string, MapPinPlacement> { ["p0"] = new(new(120, 50), MapPinSide.Right) }),
            ["b"] = new(320, 30, 100, 150, new Dictionary<string, MapPinPlacement> { ["p0"] = new(new(320, 130), MapPinSide.Left) })
        };

        CommunicationRoutes.ImproveStraightPins(graph, boxes);
        var a = boxes["a"].Pins["p0"];
        var b = boxes["b"].Pins["p0"];
        Assert.Equal((MapPinSide.Right, MapPinSide.Left), (a.Side, b.Side));
        Assert.Equal(a.Point.Y, b.Point.Y);
        CommunicationRoutes.ImproveStraightPins(graph, boxes);
        Assert.Equal(a, boxes["a"].Pins["p0"]);
        Assert.Equal(b, boxes["b"].Pins["p0"]);
    }

    private static MapNode Node(string key, int count) => new(key, key, null, Enumerable.Range(0, count)
        .Select(i => new MapPin($"p{i}", new IPEndPoint(IPAddress.Loopback, 5000 + i), "TCP", "")).ToArray());

    private static (int, int, int, int) Geometry(MapBox box) => (box.X, box.Y, box.Width, box.Height);
}
