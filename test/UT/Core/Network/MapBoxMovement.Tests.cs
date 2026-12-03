using Xunit;

namespace ShareFileWatch;

public sealed class MapBoxMovementTests
{
    private static MapBox Box(int x, int y) => new(x, y, 80, 45, new Dictionary<string, MapPinPlacement>());

    [Fact]
    public void RangeWorksInBothDirectionsAndIncludesPartiallyCoveredBoxes()
    {
        var boxes = new Dictionary<string, MapBox> { ["a"] = Box(40, 50), ["b"] = Box(170, 50), ["c"] = Box(60, 160) };
        Assert.Equal(new[] { "a", "b" }, MapBoxMovement.InRange(boxes, new(230, 75), new(90, 30)));
    }

    [Fact]
    public void BoundaryConstrainsEveryBoxByTheSameDelta()
    {
        MapMovingBox[] moving = [
            new("local", Box(180, 55), new(24, 24, 300, 500)),
            new("remote", Box(400, 110), new(360, 24, 800, 500))];
        Assert.True(MapBoxMovement.TryMove(moving, [], new(200, -100), out var right));
        Assert.Equal(new MapPoint(40, -31), right);
        Assert.True(MapBoxMovement.TryMove(moving, [], new(-200, 10), out var left));
        Assert.Equal(new MapPoint(-40, 10), left);
    }

    [Fact]
    public void CollisionRefusesWholeGroupInsteadOfShiftingIndividualBox()
    {
        var area = new MapBoxArea(24, 24, 900, 900);
        MapMovingBox[] moving = [new("a", Box(40, 40), area), new("b", Box(200, 40), area)];
        Assert.False(MapBoxMovement.TryMove(moving, [Box(360, 100)], new(160, 60), out _));
        Assert.True(MapBoxMovement.TryMove(moving, [Box(360, 100)], new(0, 60), out var delta));
        Assert.Equal(new MapPoint(0, 60), delta);
    }
}
