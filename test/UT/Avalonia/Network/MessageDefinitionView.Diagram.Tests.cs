using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageDefinitionViewDiagramTests
{
    [Fact]
    public void PositionText_CountsBytesAndBitsFromTheStartOrFromTheVariablePart()
    {
        var cells = new DiagramRow(DiagramRowKind.Cells, 32, Relative: false);
        Assert.Equal("先頭から 4 バイト目", MessageDefinitionView.PositionText(new(0, 1, 0, 8, true, true), cells));
        Assert.Equal("先頭から 6 バイト目", MessageDefinitionView.PositionText(new(0, 1, 16, 8, true, true), cells));
        Assert.Equal("先頭から 5 バイト目の 4 ビット目", MessageDefinitionView.PositionText(new(0, 1, 12, 4, true, true), cells));
        // 帯の位置は、帯が始まる場所で示す。バイトの途中から始まる帯は、その分だけ右から描く。
        Assert.Equal("先頭から 3 バイト目", MessageDefinitionView.PositionText(new(0, 1, 0, 32, true, true), new(DiagramRowKind.Band, 24, Relative: false)));
        Assert.Equal("先頭から 1 バイト目の 4 ビット目", MessageDefinitionView.PositionText(new(0, 1, 4, 28, true, true), new(DiagramRowKind.Band, 8, Relative: false)));
        Assert.Equal("手前の可変長の項目の後ろから 0 バイト目",
            MessageDefinitionView.PositionText(new(0, 1, 0, 16, true, true), new(DiagramRowKind.Cells, 0, Relative: true)));
    }
}
