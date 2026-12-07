using ShareFileWatch;
using Xunit;

public sealed class DesktopAppearanceTests
{
    [Fact]
    public void ToPixels_ConvertsPointsAndKeepsTheSizeInTheSupportedRange()
    {
        Assert.Equal(40.0 / 3, DesktopAppearance.ToPixels(10), 6);
        Assert.Equal(12, DesktopAppearance.ToPixels(1), 6);
        Assert.Equal(22 * 4.0 / 3, DesktopAppearance.ToPixels(99), 6);
    }

    [Fact]
    public void TextScale_IsTheDefaultWhenNoApplicationIsRunning()
    {
        Assert.Equal(1, DesktopAppearance.TextScale());
    }
}
