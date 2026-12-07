using Avalonia;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageReferenceWiresTests
{
    [Fact]
    public void Arrange_AddsAnArchOnlyAtAnActualCrossingAndKeepsWireEndpoints()
    {
        var boxes = MainBoxes();
        var edges = new[] { Edge("first", "bottom"), Edge("second", "top") };
        var wires = MessageReferenceWires.Arrange(edges, boxes, 540, 236, 250, 9);
        var bridge = Assert.Single(wires.SelectMany(wire => wire.Path.Bridges));
        Assert.Equal(9, bridge.Length);
        Assert.Equal(new MapPoint(170, 44), wires[0].Path.Points[0]);
        Assert.Equal(new MapPoint(268, 184), wires[0].Path.Points[^1]);
        Assert.Equal(new MapPoint(170, 114), wires[1].Path.Points[0]);
        Assert.Equal(new MapPoint(268, 44), wires[1].Path.Points[^1]);
    }

    [Fact]
    public void Arrange_DoesNotBridgeWhenWiresOnlyShareASourceOrTarget()
    {
        var boxes = MainBoxes();
        foreach (var edges in new[] { new[] { Edge("first", "top"), Edge("first", "bottom") },
            new[] { Edge("first", "top"), Edge("second", "top") } })
        {
            Assert.All(MessageReferenceWires.Arrange(edges, boxes, 540, 236, 250, 9),
                wire => Assert.Empty(wire.Path.Bridges));
        }
    }

    private static Dictionary<string, Rect> MainBoxes() => new()
    {
        ["first"] = new(18, 18, 152, 52),
        ["second"] = new(18, 88, 152, 52),
        ["top"] = new(268, 18, 152, 52),
        ["bottom"] = new(268, 158, 152, 52)
    };

    private static MessageReferenceEdge Edge(string source, string target) => new(source, target, ["part"]);
}
