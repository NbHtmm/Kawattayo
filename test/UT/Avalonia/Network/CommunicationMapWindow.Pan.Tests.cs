using Avalonia;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class CommunicationMapWindowPanTests
{
    [Fact]
    public void PanOffset_FollowsThePointerAndStopsAtTheEdgesOfTheMap()
    {
        var extent = new Size(2000, 1200);
        var viewport = new Size(800, 600);
        // 左上へドラッグすると、図の右下が見える方向へ動く。
        Assert.Equal(new Vector(180, 90), CommunicationMapWindow.PanOffset(new(100, 50), new(-80, -40), extent, viewport));
        Assert.Equal(new Vector(0, 0), CommunicationMapWindow.PanOffset(new(100, 50), new(500, 500), extent, viewport));
        Assert.Equal(new Vector(1200, 600), CommunicationMapWindow.PanOffset(new(100, 50), new(-5000, -5000), extent, viewport));
        // 図が表示領域に収まる向きには動かさない。
        Assert.Equal(new Vector(0, 30), CommunicationMapWindow.PanOffset(default, new(-30, -30), new(700, 900), viewport));
    }
}
