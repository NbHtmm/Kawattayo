using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapSetLayoutTests
{
    [Fact]
    public void Key_DistinguishesFullPathsAndSameExeInstances()
    {
        Assert.NotEqual(MapSetLayout.Key(@"C:\A\App.exe", 0), MapSetLayout.Key(@"C:\B\App.exe", 0));
        Assert.NotEqual(MapSetLayout.Key(@"C:\A\App.exe", 0), MapSetLayout.Key(@"C:\A\App.exe", 1));
        Assert.Equal(MapSetLayout.MissingKey(MapSetLayout.Key(@"C:\a\app.exe", 0)),
            MapSetLayout.MissingKey(MapSetLayout.Key(@"C:\A\APP.EXE", 0)));
        Assert.Equal(new MapPoint(24, 20000), MapSetLayout.Clamp(new(-1, int.MaxValue)));
    }
}
