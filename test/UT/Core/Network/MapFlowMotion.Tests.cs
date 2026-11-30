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

    [Fact]
    public void Sample_DiagonalDistanceUsesEuclideanLength()
    {
        MapPoint[] points = [new(0, 0), new(3, 4), new(8, 4)];
        Assert.Equal((3.0, 4.0), MapFlowMotion.Sample(points, 0.5, false));
        Assert.Equal((3.0, 4.0), MapFlowMotion.Sample(points, 0.5, true));
    }
}
