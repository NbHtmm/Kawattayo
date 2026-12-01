using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapLineBridgesTests
{
    [Fact]
    public void Decorate_GivesOnlyOneLineAnArchAndKeepsEndpoints()
    {
        MapPoint[] horizontal = [new(20, 82), new(150, 82)];
        MapPoint[] vertical = [new(80, 20), new(80, 150)];
        var routes = MapLineBridges.Decorate(Drawing(horizontal, vertical));
        var bridge = Assert.Single(routes["a"].Bridges);
        Assert.Empty(routes["b"].Bridges);
        Assert.Equal(new MapPoint(80, 75), bridge[4]);
        Assert.Equal(horizontal[0], routes["a"].Points[0]);
        Assert.Equal(horizontal[^1], routes["a"].Points[^1]);
        Assert.Equal(vertical, routes["b"].Points);
    }

    [Fact]
    public void Decorate_UsesCrossingAngleForStraightDiagonalRoutes()
    {
        var routes = MapLineBridges.Decorate(Drawing([new(20, 30), new(145, 130)],
            [new(35, 145), new(130, 20)]));
        var curved = Assert.Single(routes, pair => pair.Value.Bridges.Length != 0);
        Assert.Single(curved.Value.Bridges);
    }

    [Fact]
    public void Decorate_DoesNotBridgeSharedEndpointOrParallelOverlap()
    {
        var shared = Drawing([new(20, 60), new(90, 60)], [new(90, 60), new(90, 140)]);
        var parallel = Drawing([new(20, 60), new(90, 60)], [new(35, 60), new(145, 60)]);
        foreach (var drawing in new[] { shared, parallel })
            Assert.All(MapLineBridges.Decorate(drawing).Values, route => Assert.Empty(route.Bridges));
    }

    [Fact]
    public void Decorate_SkipsAnArchThatWouldCrossTheZoneBoundary()
    {
        var drawing = Drawing([new(20, 82), new(150, 82)], [new(80, 20), new(80, 150)]) with
        {
            ExternalZoneStart = 80
        };
        Assert.All(MapLineBridges.Decorate(drawing).Values, route => Assert.Empty(route.Bridges));
    }

    [Fact]
    public void Decorate_SwitchesToTheOtherLineNearAnEndpoint()
    {
        var routes = MapLineBridges.Decorate(Drawing([new(74, 82), new(150, 82)], [new(80, 20), new(80, 150)]));
        Assert.Empty(routes["a"].Bridges);
        Assert.Single(routes["b"].Bridges);
    }

    private static MapDrawing Drawing(MapPoint[] a, MapPoint[] b) => new(new Dictionary<string, MapBox>(),
        new Dictionary<string, MapPoint[]> { ["a"] = a, ["b"] = b }, 240, 190, 190);
}
