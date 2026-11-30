using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapFlowMotionTests
{
    [Theory]
    [InlineData(0, false, 0, 0)]
    [InlineData(0.25, false, 25, 0)]
    [InlineData(0.95, false, 90, 5)]
    [InlineData(0.05, true, 90, 5)]
    [InlineData(1, true, 0, 0)]
    [InlineData(2, false, 90, 10)]
    public void Sample_MovesByDistanceIncludingTurnsAndReverse(double fraction, bool reverse, double x, double y)
    {
        MapPoint[] coordinates = [new(0, 0), new(0, 0), new(90, 0), new(90, 10)];
        var actual = MapFlowMotion.Sample(coordinates, fraction, reverse);
        Assert.Equal(x, actual.X, 5);
        Assert.Equal(y, actual.Y, 5);
    }
}
