using Xunit;

namespace ShareFileWatch;

public sealed class MapPaneNodeTests
{
    [Fact]
    public void DifferentPositionsAreNotTheSameLayout()
    {
        var current = MapPaneNode.Split("horizontal", MapPaneNode.Tab("Graph"), MapPaneNode.Tab("Packets"));
        var same = MapPaneNode.Split("horizontal", MapPaneNode.Tab("Graph"), MapPaneNode.Tab("Packets"));
        var changed = MapPaneNode.Split("vertical", MapPaneNode.Tab("Graph"), MapPaneNode.Tab("Packets"));
        Assert.True(current.SameLayout(same));
        Assert.False(current.SameLayout(changed));
    }

    [Fact]
    public void EmptyWorkspaceIsValidAndHasNoVisiblePanes()
    {
        Assert.True(Validate(MapPaneNode.Empty));
        Assert.False(MapPaneNode.Empty.Contains("Graph"));
    }

    [Fact]
    public void SplitCannotRepeatTheSamePaneAcrossBranches()
    {
        Assert.False(Validate(MapPaneNode.Split("horizontal", MapPaneNode.Tab("Graph"), MapPaneNode.Tab("Graph"))));
    }

    [Fact]
    public void UnknownPaneOrUnknownActiveTabIsRejected()
    {
        Assert.False(Validate(MapPaneNode.Tab("Details")));
        Assert.False(Validate(MapPaneNode.Tab("Graph") with { Active = "Packets" }));
    }

    [Fact]
    public void InvalidSplitterProportionIsRejected()
    {
        Assert.False(Validate(MapPaneNode.Tab("Graph") with { Weight = double.PositiveInfinity }));
    }

    private static bool Validate(MapPaneNode value) => value.IsValid(["Graph", "Packets"], []);
}
