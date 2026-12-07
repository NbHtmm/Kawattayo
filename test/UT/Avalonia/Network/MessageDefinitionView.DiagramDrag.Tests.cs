using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageDefinitionViewDiagramDragTests
{
    [Fact]
    public void ScrollStep_ScrollsFasterNearerTheEdgeAndStaysStillInTheMiddle()
    {
        // 表示領域の中ほどでは送らない。
        Assert.Equal(0, MessageDefinitionView.ScrollStep(150, 300));
        Assert.Equal(0, MessageDefinitionView.ScrollStep(26, 300));
        Assert.Equal(0, MessageDefinitionView.ScrollStep(274, 300));
        // 端に近いほど、また端の外へ出るほど速く送る（上限あり）。
        Assert.Equal(-2, MessageDefinitionView.ScrollStep(24, 300));
        Assert.Equal(-13, MessageDefinitionView.ScrollStep(0, 300));
        Assert.Equal(-26, MessageDefinitionView.ScrollStep(-500, 300));
        Assert.Equal(2, MessageDefinitionView.ScrollStep(276, 300));
        Assert.Equal(13, MessageDefinitionView.ScrollStep(300, 300));
        Assert.Equal(26, MessageDefinitionView.ScrollStep(900, 300));
    }

    [Fact]
    public void ScrollStep_KeepsAMiddleZoneInAVerySmallViewport()
    {
        // 両端の帯が重なる大きさでも、上へ送る帯・止まる帯・下へ送る帯に分ける。
        Assert.True(MessageDefinitionView.ScrollStep(2, 30) < 0);
        Assert.Equal(0, MessageDefinitionView.ScrollStep(15, 30));
        Assert.True(MessageDefinitionView.ScrollStep(28, 30) > 0);
    }
}
