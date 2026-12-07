using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageReferenceGraphTests
{
    [Fact]
    public void Build_GroupsDirectReferencesAndPlacesTheCommonTypesToTheRight()
    {
        var result = MessageReferenceLayout.Build([Definition("request", false, Ref("body", "packet"), Ref("backup", "packet", repeat: true)),
            Definition("packet", true, Ref("header", "header")), Definition("header", true)]);
        Assert.Equal(new[] { ("request", 0), ("packet", 1), ("header", 2) }, result.Nodes.Select(node => (node.Name, node.Column)));
        var direct = Assert.Single(result.Edges, edge => edge.Source == "request" && edge.Target == "packet");
        Assert.Equal(["body", "backup"], direct.Fields);
        Assert.Contains(result.Edges, edge => edge.Source == "packet" && edge.Target == "header");
        Assert.DoesNotContain(result.Edges, edge => edge.Source == "request" && edge.Target == "header");
    }

    [Fact]
    public void Build_FocusIncludesAncestorsAndDescendantsButNotUnrelatedNeighbors()
    {
        var relevant = MessageReferenceLayout.Build([Definition("request", false, Ref("data", "packet"), Ref("other", "extra")),
            Definition("packet", true, Ref("header", "header")), Definition("header", true), Definition("extra", true),
            Definition("otherMessage", false)], "packet");
        Assert.Equal(["request", "packet", "header"], relevant.Nodes.Select(node => node.Name));
        Assert.Equal(2, relevant.Edges.Count);
    }

    [Fact]
    public void Build_KeepsMissingTypesAndCyclesVisibleWithoutRecursing()
    {
        var result = MessageReferenceLayout.Build([Definition("a", true, Ref("self", "a"), Ref("child", "b")),
            Definition("b", true, Ref("parent", "a"), Ref("unknown", "unregistered"))], "a");
        Assert.Null(Assert.Single(result.Nodes, node => node.Name == "unregistered").Definition);
        Assert.Contains(result.Edges, edge => edge.Source == "a" && edge.Target == "a");
        Assert.Contains(result.Edges, edge => edge.Source == "b" && edge.Target == "a");
        Assert.Equal(4, result.Edges.Count);
    }

    private static MessageField Ref(string field, string target, bool repeat = false) =>
        new() { Name = field, Kind = repeat ? "Repeat" : "Struct", Structure = target };

    private static MessageFormat Definition(string name, bool common, params MessageField[] fields) =>
        new() { Name = name, IsStructure = common, Fields = [.. fields] };
}
