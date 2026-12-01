using Xunit;

namespace ShareFileWatch.Tests;

public sealed class OrthogonalRouterTests
{
    [Fact]
    public void Route_SpreadsParallelWiresAroundAnObstacleAndIgnoresInputOrder()
    {
        OrthogonalRouter.Obstacle[] boxes = [new(0, 40, 40, 210), new(120, 68, 280, 190), new(360, 40, 400, 210)];
        var wires = new[] { 105, 123, 145, 160 }.Select(y => new OrthogonalRouter.Wire(y.ToString(),
            new(new(40, y), MapPinSide.Right), new(new(360, y), MapPinSide.Left))).ToArray();
        var routes = OrthogonalRouter.Route(boxes, wires);
        var reordered = OrthogonalRouter.Route(boxes.Reverse().ToArray(), wires.Reverse().ToArray());

        Assert.Equal(wires.Length, routes.Count);
        foreach (var wire in wires)
        {
            var path = routes[wire.Id];
            Assert.Equal(path, reordered[wire.Id]);
            Assert.Equal(wire.Source.Point, path[0]);
            Assert.Equal(wire.Target.Point, path[^1]);
            Assert.True(path[1].X > path[0].X && path[^2].X < path[^1].X);
            Assert.All(Segments(path), segment =>
            {
                Assert.True(segment.A.X == segment.B.X || segment.A.Y == segment.B.Y);
                Assert.DoesNotContain(boxes, box => box.Hits(segment.A, segment.B));
            });
        }
        // 通路中央を横切る高さは全て別。ピンや箱を動かさず、同じレールに重ねない。
        var rails = routes.Values.Select(path => Segments(path)
            .Single(s => s.A.Y == s.B.Y && Math.Min(s.A.X, s.B.X) <= 200 && Math.Max(s.A.X, s.B.X) >= 200).A.Y);
        Assert.Equal(wires.Length, rails.Distinct().Count());
    }

    [Fact]
    public void Route_UsesTheLongerDetourWhenTheShortSideIsOutsideTheAllowedArea()
    {
        OrthogonalRouter.Obstacle[] boxes = [new(240, 30, 330, 70), new(60, 90, 310, 190), new(240, 225, 330, 265)];
        var wire = new OrthogonalRouter.Wire("internal", new(new(280, 70), MapPinSide.Bottom),
            new(new(280, 225), MapPinSide.Top), MaxX: 316);
        var path = OrthogonalRouter.Route(boxes, [wire])[wire.Id];

        Assert.Contains(path, point => point.X < 60);
        Assert.All(path, point => Assert.True(point.X <= 316));
        Assert.Equal(wire.Source.Point, path[0]);
        Assert.Equal(wire.Target.Point, path[^1]);
        Assert.DoesNotContain(Segments(path), segment => boxes.Any(box => box.Hits(segment.A, segment.B)));
    }

    [Fact]
    public void Route_RejectsABlockedPinWithoutAffectingTheOtherWire()
    {
        var blocked = new OrthogonalRouter.Wire("blocked", new(new(40, 80), MapPinSide.Right),
            new(new(220, 80), MapPinSide.Left));
        var clear = new OrthogonalRouter.Wire("clear", new(new(40, 125), MapPinSide.Right),
            new(new(220, 125), MapPinSide.Left));
        var result = OrthogonalRouter.Route([new(43, 60, 80, 99)], [blocked, clear]);
        Assert.Equal("clear", Assert.Single(result).Key);
    }

    private static IEnumerable<(MapPoint A, MapPoint B)> Segments(MapPoint[] path) =>
        path.Zip(path.Skip(1), (a, b) => (a, b));
}
