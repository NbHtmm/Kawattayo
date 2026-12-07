using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageStructureForkTests
{
    private static MessageFormat Common(string name, params MessageField[] fields) =>
        new() { Name = name, IsStructure = true, Fields = [.. fields] };

    [Fact]
    public void Fork_CopiesSharedDependenciesOnlyOnceAndNeverRewritesOriginals()
    {
        var leaf = Common("leaf", new MessageField { Name = "value", Bits = 8 });
        var root = Common("root", new MessageField { Name = "a", Kind = "Struct", Structure = leaf.Name },
            new MessageField { Name = "b", Kind = "Repeat", Structure = leaf.Name, Count = 2 });
        var collision = Common("root_copy", new MessageField { Name = "value", Bits = 8 });

        var copies = MessageStructureFork.Create([root, leaf, collision], root);

        Assert.Equal(2, copies.Length);
        Assert.Equal("root_copy2", copies[0].Name);
        Assert.All(copies[0].Fields, f => Assert.Equal(copies[1].Name, f.Structure));
        Assert.All(root.Fields, f => Assert.Equal(leaf.Name, f.Structure));
        copies[1].Fields[0].Bits = 16;
        Assert.Equal(8, leaf.Fields[0].Bits);
    }

    [Fact]
    public void Fork_RejectsInvalidReferenceWithoutMutatingOriginals()
    {
        var a = Common("a", new MessageField { Name = "next", Kind = "Struct", Structure = "b" });
        var b = Common("b", new MessageField { Name = "previous", Kind = "Struct", Structure = "a" });
        Assert.Contains("循環参照", Assert.Throws<InvalidDataException>(() => MessageStructureFork.Create([a, b], a)).Message);
        Assert.Contains("見つかりません", Assert.Throws<InvalidDataException>(() => MessageStructureFork.Create([a], a)).Message);
        Assert.Equal("b", a.Fields[0].Structure);
        Assert.Equal("a", b.Fields[0].Structure);
    }
}
