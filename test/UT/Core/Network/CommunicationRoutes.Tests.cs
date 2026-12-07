using System.Net;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class CommunicationRoutesTests
{
    [Fact]
    public void Route_ManualPositionMovesThePinsAndKeepsLocalLinesInsideTheMovedBoundary()
    {
        static MapNode Node(string key, int port) =>
            new(key, key, null, [new("p", new(System.Net.IPAddress.Loopback, port), "TCP", "")]);
        const string remote = "remote:192.0.2.18";
        MapNode[] nodes = [Node("a", 1010), Node("obstacle", 1020), Node("b", 1030), Node(remote, 1040)];
        MapEdge[] edges = [new("local", "a", "p", "b", "p", MapServer.Unknown),
            new("outside", "a", "p", remote, "p", MapServer.Unknown)];
        var before = new CommunicationMapLayout().Place(new(nodes, edges, 0));
        var positions = new Dictionary<string, MapPoint>
        {
            ["a"] = new(72, 80), ["obstacle"] = new(230, 110), ["b"] = new(375, 205)
        };
        var layout = CommunicationRoutes.Route(new(nodes, edges, 0), before, false, 560, positions);
        Assert.Equal(560, layout.ExternalZoneStart);
        Assert.Equal(72, layout.Boxes["a"].X);
        Assert.Equal(80, layout.Boxes["a"].Y);
        Assert.True(layout.Boxes[remote].X > 560);
        var local = layout.Routes["local"];
        Assert.Equal(layout.Boxes["a"].Pins["p"].Point, local[0]);
        Assert.Equal(layout.Boxes["b"].Pins["p"].Point, local[^1]);
        Assert.All(local, point => Assert.True(point.X < 560));
        Assert.All(local.Zip(local.Skip(1)), part =>
            Assert.True(part.First.X == part.Second.X || part.First.Y == part.Second.Y));
        Assert.Contains(layout.Routes["outside"], point => point.X > 560);
        var resized = CommunicationRoutes.Route(new(nodes, edges, 0), before, false, 560, positions,
            sizes: new Dictionary<string, MapBoxSize> { ["a"] = new(164, 99) });
        var bigger = resized.Boxes["a"];
        Assert.Equal(164, bigger.Width);
        Assert.Equal(99, bigger.Height);
        Assert.Equal(bigger.Pins["p"].Point, resized.Routes["local"][0]);
        Assert.Equal(new MapBoxSize(138, 60), CommunicationRoutes.Resize(bigger, -1000, -1000));
        var straight = CommunicationRoutes.Route(new(nodes, edges, 0), before, false, 560, positions, straightOnly: true);
        Assert.All(straight.Routes.Values, route => Assert.Equal(2, route.Length));
        Assert.Equal(straight.Boxes["a"].Pins["p"].Point, straight.Routes["local"][0]);
        Assert.Equal(straight.Boxes["b"].Pins["p"].Point, straight.Routes["local"][1]);
    }

    [Fact]
    public void AdjustInternalBoundary_PreservesTheWholeClusterAndSplitsAddedSpace()
    {
        MapBox[] boxes = [new(44, 30, 138, 60, new Dictionary<string, MapPinPlacement>()),
            new(320, 210, 170, 60, new Dictionary<string, MapPinPlacement>())];
        Assert.Equal((650, 50), CommunicationRoutes.AdjustInternalBoundary(boxes, 550, 650));
        // 最小幅では両端の余白を残し、箱の並びは崩さない。
        Assert.Equal((498, -20), CommunicationRoutes.AdjustInternalBoundary(boxes, 550, 200));
    }

    [Fact]
    public void SelfLinkRoute_RunsOutsideTheBoxBetweenOppositeSidesAndLoopsOnASinglePin()
    {
        var right = new MapPinPlacement(new(238, 130), MapPinSide.Right);
        var left = new MapPinPlacement(new(100, 130), MapPinSide.Left);
        var box = new MapBox(100, 100, 138, 60, new Dictionary<string, MapPinPlacement> { ["r"] = right, ["l"] = left });
        var opposite = CommunicationRoutes.SelfLinkRoute(box, "r", "l");
        Assert.Equal(right.Point, opposite[0]);
        Assert.Equal(left.Point, opposite[^1]);
        Assert.All(opposite.Zip(opposite.Skip(1)), segment =>
        {
            var a = segment.First;
            var b = segment.Second;
            Assert.True(Math.Max(a.X, b.X) <= box.X || Math.Min(a.X, b.X) >= box.X + box.Width ||
                Math.Max(a.Y, b.Y) <= box.Y || Math.Min(a.Y, b.Y) >= box.Y + box.Height);
        });

        var loop = CommunicationRoutes.SelfLinkRoute(box, "r", "r");
        Assert.Equal(right.Point, loop[0]);
        Assert.Equal(right.Point, loop[^1]);
        Assert.All(loop.Skip(1).SkipLast(1), point => Assert.True(point.X > box.X + box.Width));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Route_ManualDenseRoutesLeaveAndEnterTheirPinFacesAndFitWithinCanvas(bool hybrid)
    {
        const string host = "remote:192.0.2.25";
        var pins = Enumerable.Range(0, 8).Select(i => Pin($"p{i}", 1000 + i)).ToArray();
        MapNode[] nodes = [new("a", "A", null, pins), new("b", "B", null, pins), new("c", "C", null, pins),
            new(host, "Host", null, pins)];
        MapEdge[] edges = [.. Enumerable.Range(0, 8).Select(i => new MapEdge($"e{i}", "a", pins[i].Key,
            i < 4 ? "b" : "c", pins[7 - i].Key, MapServer.Unknown)), new("outside", "b", "p0", host, "p0", MapServer.Unknown)];
        var graph = new MapGraph(nodes, edges, 0);
        var drawing = CommunicationRoutes.Route(graph, new CommunicationMapLayout().Place(graph), hybrid, 630,
            new Dictionary<string, MapPoint> { ["a"] = new(265, 250), ["b"] = new(65, 300), ["c"] = new(300, 60), [host] = new(710, 315) });
        Assert.Equal(edges.Length, drawing.Routes.Count);
        foreach (var edge in edges)
        {
            var path = drawing.Routes[edge.Key];
            var left = drawing.Boxes[edge.LeftNode].Pins[edge.LeftPin];
            var right = drawing.Boxes[edge.RightNode].Pins[edge.RightPin];
            Assert.Equal(left.Point, path[0]);
            Assert.Equal(right.Point, path[^1]);
            Assert.True(left.Faces(path[1]));
            Assert.True(right.Faces(path[^2]));
            Assert.All(path, p =>
            {
                Assert.InRange(p.X, 0, drawing.Width - 1);
                Assert.InRange(p.Y, 0, drawing.Height - 1);
                if (edge.RightNode != host) Assert.True(p.X < drawing.ExternalZoneStart);
            });
        }
    }

    [Fact]
    public void Route_SavedExternalPositionIsAbsoluteAndIsClampedToExternalArea()
    {
        const string host = "remote:192.0.2.30";
        var graph = new MapGraph([new("a", "Local", null, []), new(host, "External", null, [])], [], 0);
        var places = new Dictionary<string, (int, int)> { ["a"] = (0, 0), [host] = (2, 0) };
        var positions = new Dictionary<string, MapPoint> { [host] = new(760, 180) };
        var drawing = CommunicationRoutes.Route(graph, places, boundary: 650, positions: positions);
        Assert.Equal((760, 180), (drawing.Boxes[host].X, drawing.Boxes[host].Y));

        positions[host] = new(500, 180);
        drawing = CommunicationRoutes.Route(graph, places, boundary: 650, positions: positions);
        Assert.Equal((650 + CommunicationRoutes.ManualGap, 180), (drawing.Boxes[host].X, drawing.Boxes[host].Y));
    }

    [Theory]
    [InlineData(600, 350)]
    [InlineData(350, 600)]
    public void Route_BoundaryMovementReflowsInternalAndRemoteBoxes(int before, int after)
    {
        var nodes = new[] { new MapNode("local", "local", null, []), new MapNode("remote:192.0.2.1", "remote", null, []) };
        var places = new Dictionary<string, (int, int)> { ["local"] = (1, 0), ["remote:192.0.2.1"] = (2, 0) };
        var graph = new MapGraph(nodes, [], 0);
        var first = CommunicationRoutes.Route(graph, places, boundary: before);
        var second = CommunicationRoutes.Route(graph, places, boundary: after);
        var a = first.Boxes["local"];
        var b = second.Boxes["local"];
        Assert.Equal(Math.Sign(after - before), Math.Sign(b.X - a.X));
        Assert.Equal(a.Y, b.Y);
        Assert.True(b.X + b.Width + CommunicationRoutes.ManualGap <= after);
        Assert.Equal(after - before, second.Boxes["remote:192.0.2.1"].X - first.Boxes["remote:192.0.2.1"].X);
    }

    [Theory]
    [InlineData(440, 60, (int)MapPinSide.Left, (int)MapPinSide.Right, false)]
    [InlineData(240, 290, (int)MapPinSide.Top, (int)MapPinSide.Bottom, false)]
    [InlineData(440, 60, (int)MapPinSide.Left, (int)MapPinSide.Right, true)]
    public void Route_ManualMoveReassignsBothPinsAndReconnectsTheLine(int x, int y,
        int sourceSide, int targetSide, bool straightOnly)
    {
        var a = new MapPin("a", new(IPAddress.Loopback, 2001), "TCP", "");
        var b = new MapPin("b", new(IPAddress.Loopback, 2002), "TCP", "");
        var graph = new MapGraph([new("a", "a", null, [a]), new("b", "b", null, [b])],
            [new("line", "a", "a", "b", "b", MapServer.Unknown)], 0);
        var baseline = new Dictionary<string, (int, int)> { ["a"] = (0, 0), ["b"] = (1, 0) };
        var drawing = CommunicationRoutes.Route(graph, baseline, preferStraight: false, boundary: 740,
            positions: new Dictionary<string, MapPoint> { ["a"] = new(x, y), ["b"] = new(240, 60) },
            straightOnly: straightOnly);

        var source = drawing.Boxes["a"].Pins["a"];
        var target = drawing.Boxes["b"].Pins["b"];
        Assert.Equal(sourceSide, (int)source.Side);
        Assert.Equal(targetSide, (int)target.Side);
        Assert.Equal(source.Point, drawing.Routes["line"][0]);
        Assert.Equal(target.Point, drawing.Routes["line"][^1]);
    }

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Route_ManuallyPlacedDenseParallelLinksDoNotCrossWithReversedPortNumbers(bool straightOnly)
    {
        const int count = 12;
        var upper = Enumerable.Range(0, count).Select(i => Pin($"near:{i:D2}", 5000 + i)).ToArray();
        var lower = Enumerable.Range(0, count).Select(i => Pin($"far:{count - i:D2}", 9000 - i)).ToArray();
        var edges = upper.Select((pin, i) => new MapEdge($"link:{i:D2}", "a", pin.Key, "b", lower[i].Key, MapServer.Unknown)).ToArray();
        var graph = new MapGraph([new("a", "Upper", null, upper), new("b", "Lower", null, lower)], edges, 0);
        var drawing = CommunicationRoutes.Route(graph, new Dictionary<string, (int, int)> { ["a"] = (0, 0), ["b"] = (0, 1) },
            preferStraight: false, boundary: 750,
            positions: new Dictionary<string, MapPoint> { ["a"] = new(80, 60), ["b"] = new(80, 230) },
            straightOnly: straightOnly);

        Assert.Equal(80, drawing.Boxes["a"].X);
        Assert.Equal(230, drawing.Boxes["b"].Y);
        Assert.Equal(count, drawing.Routes.Count);
        for (int i = 0; i < edges.Length; i++)
        {
            var edge = edges[i];
            var route = drawing.Routes[edge.Key];
            Assert.Equal(drawing.Boxes["a"].Pins[edge.LeftPin].Point, route[0]);
            Assert.Equal(drawing.Boxes["b"].Pins[edge.RightPin].Point, route[^1]);
            Assert.Equal(2, route.Length);
            for (int j = 0; j < i; j++) AssertClear(drawing, edge.Key, edges[j].Key);
        }
    }

    [Fact]
    public void Route_StraightPinsFindAShortClearLineWithoutMovingBoxes()
    {
        var graph = new MapGraph([new("a", "Wide", null, [Pin("a", 100)]),
            new("b", "Peer", null, [Pin("b", 200)]), new("block", "Block", null, [])],
            [new("wire", "a", "a", "b", "b", MapServer.Unknown)], 0);
        var drawing = CommunicationRoutes.Route(graph,
            new Dictionary<string, (int, int)> { ["a"] = (1, 2), ["b"] = (0, 0), ["block"] = (1, 1) },
            boundary: 900, positions: new Dictionary<string, MapPoint>
            {
                ["a"] = new(250, 370), ["b"] = new(120, 80), ["block"] = new(270, 210)
            }, sizes: new Dictionary<string, MapBoxSize> { ["a"] = new(400, 60) }, straightOnly: true);

        var box = drawing.Boxes["a"];
        var pin = box.Pins["a"];
        Assert.Equal((250, 370, 400), (box.X, box.Y, box.Width));
        var wire = drawing.Routes["wire"];
        Assert.Equal(new[] { pin.Point, drawing.Boxes["b"].Pins["b"].Point }, wire);
        // 箱の左側にある通路を通り、上面の近い端を使って従来の左面より距離を短くする。
        Assert.All(wire, point => Assert.True(point.X < drawing.Boxes["block"].X));
        Assert.InRange(MapFlowMotion.Distance(wire[0], wire[1]), 230, 235);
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

        Assert.All(drawing.Routes["internal"], p => Assert.True(p.X < drawing.ExternalZoneStart));
        Assert.True(drawing.Routes["internal"].Length > 2);
        Assert.Contains(drawing.Routes["external"], p => p.X >= drawing.ExternalZoneStart);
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

    [Theory]
    [InlineData(5)]
    [InlineData(12)]
    public void Route_ExpandsCrowdedSideWithoutIncreasingOtherBoxSizes(int count)
    {
        var pins = Enumerable.Range(0, count).Select(i => Pin($"p{i}", 8000 + i)).ToArray();
        var graph = new MapGraph([new("server", "Server", null, pins),
            new("below", "Below", null, []), new("sibling", "Sibling", null, [])], [], 0);
        var drawing = CommunicationRoutes.Route(graph, new Dictionary<string, (int, int)>
        {
            ["server"] = (0, 0), ["below"] = (0, 1), ["sibling"] = (1, 0)
        });
        var crowded = drawing.Boxes["server"];
        var small = drawing.Boxes["below"];
        Assert.Equal(small.Width, crowded.Width);
        Assert.True(crowded.Height > small.Height);
        Assert.True(crowded.Y + crowded.Height + 30 <= small.Y);
        Assert.Equal(small.Height, drawing.Boxes["sibling"].Height);
        var placements = crowded.Pins.Values.OrderBy(pin => pin.Point.Y).ToArray();
        Assert.Equal(count, placements.Length);
        Assert.All(placements, pin => Assert.Equal(crowded.X + crowded.Width, pin.Point.X));
        Assert.All(placements.Zip(placements.Skip(1)), pair => Assert.True(pair.Second.Point.Y - pair.First.Point.Y >= 20));
        Assert.InRange(placements[^1].Point.Y, crowded.Y, crowded.Y + crowded.Height - 12);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Route_WiderHorizontalEdgesKeepInternalDetoursInsideTheDynamicBoundary(bool preferStraight)
    {
        var ports = Enumerable.Range(0, 10).Select(i => Pin($"p{i}", 6000 + i)).ToArray();
        var counterpart = Enumerable.Range(0, 10).Select(i => Pin($"q{i}", 7000 + i)).ToArray();
        var nodes = new MapNode[] { new("a", "A", null, ports), new("block", "Block", null, []),
            new("b", "B", null, counterpart.Append(Pin("out", 8000)).ToArray()),
            new("remote:192.0.2.22", "Remote", null, [Pin("in", 443)]) };
        var edges = ports.Select((p, i) => new MapEdge($"internal{i}", "a", p.Key, "b", counterpart[i].Key, MapServer.Unknown))
            .Append(new("external", "b", "out", "remote:192.0.2.22", "in", MapServer.Unknown)).ToArray();
        var drawing = CommunicationRoutes.Route(new(nodes, edges, 0), new Dictionary<string, (int, int)>
        {
            ["a"] = (1, 0), ["block"] = (1, 1), ["b"] = (1, 2), ["remote:192.0.2.22"] = (2, 2)
        }, preferStraight);

        Assert.True(drawing.Boxes["a"].Width > drawing.Boxes["block"].Width);
        Assert.True(drawing.Boxes["a"].X + drawing.Boxes["a"].Width < drawing.ExternalZoneStart);
        Assert.True(drawing.ExternalZoneStart < drawing.Boxes["remote:192.0.2.22"].X);
        var ordered = drawing.Boxes["a"].Pins.Values.OrderBy(pin => pin.Point.X).ToArray();
        Assert.All(ordered, pin => Assert.Equal(MapPinSide.Bottom, pin.Side));
        Assert.All(ordered.Zip(ordered.Skip(1)), pair => Assert.True(pair.Second.Point.X - pair.First.Point.X >= 20));
        Assert.All(edges.Take(10), edge =>
        {
            var route = drawing.Routes[edge.Key];
            Assert.Equal(drawing.Boxes["a"].Pins[edge.LeftPin].Point, route[0]);
            Assert.Equal(drawing.Boxes["b"].Pins[edge.RightPin].Point, route[^1]);
            Assert.All(route, point => Assert.True(point.X < drawing.ExternalZoneStart));
            if (!preferStraight)
                Assert.All(route.Zip(route.Skip(1)), pair => Assert.True(pair.First.X == pair.Second.X || pair.First.Y == pair.Second.Y));
        });
        Assert.Contains(drawing.Routes["external"], point => point.X >= drawing.ExternalZoneStart);
    }

    [Fact]
    public void Route_UsesTheGivenColumnsAndKeepsTheCanvasSizeWhileBoxesAppear()
    {
        static MapNode Node(string key) => new(key, key, null, [new("p", new(IPAddress.Loopback, 1000), "TCP", "")]);
        MapNode[] nodes = [Node("hub"), Node("left"), Node("far")];
        MapEdge[] edges = [new("l", "hub", "p", "left", "p", MapServer.Unknown), new("f", "hub", "p", "far", "p", MapServer.Unknown)];
        var places = new Dictionary<string, (int, int)> { ["hub"] = (1, 0), ["left"] = (0, 0), ["far"] = (4, 2) };
        var shape = new MapGridShape(5, 5, 3);
        var drawing = CommunicationRoutes.Route(new(nodes, edges, 0), places, shape: shape);
        Assert.True(drawing.Boxes["far"].X > drawing.Boxes["hub"].X + 3 * drawing.Boxes["hub"].Width);
        // 外部の区画を持たない図では、境界をすべての箱の右に置く。
        Assert.True(drawing.ExternalZoneStart > drawing.Boxes["far"].X + drawing.Boxes["far"].Width);
        Assert.Equal(2, drawing.Routes.Count);
        Assert.All(drawing.Routes.Values.SelectMany(route => route), point => Assert.True(point.X < drawing.ExternalZoneStart));

        // 箱が 1 つしか出ていない時点でも、計画した列と行の分の大きさを保ち、箱の位置を変えない。
        var early = CommunicationRoutes.Route(new([nodes[0]], [], 0), places, shape: shape);
        Assert.Equal((drawing.Boxes["hub"].X, drawing.Boxes["hub"].Y), (early.Boxes["hub"].X, early.Boxes["hub"].Y));
        Assert.Equal(drawing.Height, early.Height);
        Assert.Equal(drawing.ExternalZoneStart, early.ExternalZoneStart);
        // 列数の指定がなければ、従来どおり 3 列目の手前を境界にする。
        var standard = CommunicationRoutes.Route(new([nodes[0], nodes[1]], [edges[0]], 0), places);
        Assert.True(standard.ExternalZoneStart < early.ExternalZoneStart);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Route_FacesPinsSidewaysToPeersInOtherColumnsHoweverFarTheRowsAre(bool preferStraight)
    {
        static MapNode Node(string key, params string[] pins) => new(key, key, null,
            pins.Select((pin, i) => new MapPin(pin, new(IPAddress.Loopback, 2000 + i), "TCP", "")).ToArray());
        MapNode[] nodes = [Node("hub", "down", "side", "same"), Node("below", "p"), Node("near", "p"), Node("stack", "p")];
        MapEdge[] edges = [new("down", "hub", "down", "below", "p", MapServer.Unknown),
            new("side", "hub", "side", "near", "p", MapServer.Unknown), new("same", "hub", "same", "stack", "p", MapServer.Unknown)];
        var drawing = CommunicationRoutes.Route(new(nodes, edges, 0), new Dictionary<string, (int, int)>
        {
            ["hub"] = (1, 0), ["below"] = (2, 5), ["near"] = (0, 0), ["stack"] = (1, 2)
        }, preferStraight);
        // 5 行下でも、隣の列の相手には右の面から出して、列の間の通路を通す。
        Assert.Equal(MapPinSide.Right, drawing.Boxes["hub"].Pins["down"].Side);
        Assert.Equal(MapPinSide.Left, drawing.Boxes["below"].Pins["p"].Side);
        Assert.Equal(MapPinSide.Left, drawing.Boxes["hub"].Pins["side"].Side);
        Assert.Equal(MapPinSide.Right, drawing.Boxes["near"].Pins["p"].Side);
        // 同じ列の相手だけ、上下の面でつなぐ。
        Assert.Equal(MapPinSide.Bottom, drawing.Boxes["hub"].Pins["same"].Side);
        Assert.Equal(MapPinSide.Top, drawing.Boxes["stack"].Pins["p"].Side);
        Assert.Equal(3, drawing.Routes.Count);
        var down = drawing.Routes["down"];
        Assert.Equal(drawing.Boxes["hub"].Pins["down"].Point, down[0]);
        Assert.Equal(drawing.Boxes["below"].Pins["p"].Point, down[^1]);
    }
}
