using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageDefinitionViewEditorTests
{
    [Fact]
    public void RangeText_ShowsTheUnitAndRangeShortEnoughForOneLine()
    {
        Assert.Equal("ビット（0～255）", MessageDefinitionView.RangeText(new() { Name = "x", Bits = 8 }));
        Assert.Equal("ビット（0～4,294,967,295）", MessageDefinitionView.RangeText(new() { Name = "x", Bits = 32 }));
        // 桁の多い範囲は、べき乗で短く示す。
        Assert.Equal("ビット（0～2^33−1）", MessageDefinitionView.RangeText(new() { Name = "x", Bits = 33 }));
        Assert.Equal("ビット（0～2^64−1）", MessageDefinitionView.RangeText(new() { Name = "x", Bits = 64 }));
        Assert.Equal("ビット（1～" + MessageCodec.MaxIntegerBits + "）", MessageDefinitionView.RangeText(new() { Name = "x", Bits = 0 }));
        Assert.Equal("ビット（0～65,535）", MessageDefinitionView.RangeText(new() { Name = "x", Kind = "Repeat", Bits = 16, Count = 2 }));
        Assert.Equal("バイト（16進 8 桁）", MessageDefinitionView.RangeText(new() { Name = "x", Kind = "Hex", Bytes = 4 }));
        Assert.Equal("バイト（UTF-8）", MessageDefinitionView.RangeText(new() { Name = "x", Kind = "Text", Bytes = 9 }));
        Assert.Equal("", MessageDefinitionView.RangeText(new() { Name = "x", Kind = "Struct", Structure = "header" }));
    }

    [Fact]
    public void RangeTip_GivesTheDetailsThatDoNotFitInTheCell()
    {
        Assert.Null(MessageDefinitionView.RangeTip(new() { Name = "x", Bits = 32 }));
        Assert.Equal("0～8,589,934,591", MessageDefinitionView.RangeTip(new() { Name = "x", Bits = 33 }));
        Assert.Equal("0～18,446,744,073,709,551,615", MessageDefinitionView.RangeTip(new() { Name = "x", Bits = 64 }));
        Assert.Null(MessageDefinitionView.RangeTip(new() { Name = "x", Bits = 65 }));
        Assert.Equal("UTF-8 で 9 バイトまで（英数字 9 文字・全角 約 3 文字）", MessageDefinitionView.RangeTip(new() { Name = "x", Kind = "Text", Bytes = 9 }));
        Assert.Null(MessageDefinitionView.RangeTip(new() { Name = "x", Kind = "Hex", Bytes = 4 }));
    }

    [Fact]
    public void FieldColumnsText_WidensEveryTextColumnWithTheTextSizeButNotTheColourMark()
    {
        Assert.Equal("60,10,120,104,0,152,306,78,0,124,32,46,62", MessageDefinitionView.FieldColumnsText(english: false, scale: 1));
        Assert.Equal("60,10,120,104,104,152,306,78,0,124,32,46,62", MessageDefinitionView.FieldColumnsText(english: true, scale: 1));
        Assert.Equal("90,10,180,156,0,228,459,117,0,186,48,69,93", MessageDefinitionView.FieldColumnsText(english: false, scale: 1.5));
        Assert.Equal("90,10,180,156,0,228,459,117,348,186,48,69,93", MessageDefinitionView.FieldColumnsText(english: false, scale: 1.5, ranges: true));
    }
}
