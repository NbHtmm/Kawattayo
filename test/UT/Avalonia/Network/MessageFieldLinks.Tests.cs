using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageFieldLinksTests
{
    private static MessageField Number(string name, int bits = 8) => new() { Name = name, Bits = bits };

    private static Dictionary<string, MessageFormat> Map(params MessageFormat[] items) => items.ToDictionary(item => item.Name);

    private static List<MessageField> Linked() =>
    [
        Number("count"),
        new() { Name = "items", Kind = "Repeat", Bits = 8, CountFrom = "count", MaxCount = 4 },
        Number("len", 16),
        new() { Name = "data", Kind = "Hex", LengthFrom = "len" },
        Number("sel"),
        new() { Name = "a", Bits = 8, WhenField = "sel", WhenEquals = "1" },
        new() { Name = "b", Bits = 8, WhenField = "sel", WhenEquals = "2" },
        Number("plain")
    ];

    [Fact]
    public void Related_FindsTheFieldsLinkedByCountLengthAndBranchInBothDirections()
    {
        var fields = Linked();
        string[] Names(string selected) => MessageFieldLinks.Related(fields, fields.Single(field => field.Name == selected)).Select(field => field.Name).ToArray();

        Assert.Equal(["items"], Names("count"));
        Assert.Equal(["count"], Names("items"));
        Assert.Equal(["data"], Names("len"));
        Assert.Equal(["len"], Names("data"));
        Assert.Equal(["a", "b"], Names("sel"));
        Assert.Equal(["sel"], Names("a"));
        Assert.Empty(Names("plain"));
    }

    [Fact]
    public void Related_ReturnsNothingWithoutASelectionOrForAFieldOutsideTheDefinition()
    {
        var fields = Linked();

        Assert.Empty(MessageFieldLinks.Related(fields, null));
        Assert.Empty(MessageFieldLinks.Related(fields, Number("count")));
    }

    [Fact]
    public void Describe_ExplainsWhatTheFieldDecidesAndWhatDecidesIt()
    {
        var fields = Linked();
        string Text(string selected) => MessageFieldLinks.Describe(fields, fields.Single(field => field.Name == selected));

        Assert.Equal("「items」の回数を決めます。", Text("count"));
        Assert.Equal("回数は「count」の値で決まります。", Text("items"));
        Assert.Equal("「data」の長さを決めます。", Text("len"));
        Assert.Equal("長さは「len」の値で決まります。", Text("data"));
        Assert.Equal("値（1・2）で送る項目が変わります。", Text("sel"));
        Assert.Equal("「sel」が 1 の場合だけ送ります。", Text("a"));
        Assert.Equal("", Text("plain"));
    }

    [Fact]
    public void InnerFields_ExpandsTheSharedTypeInSendingOrderWithItsDefaults()
    {
        var inner = new MessageFormat { Name = "inner", IsStructure = true, Fields = [Number("id")] };
        var header = new MessageFormat
        {
            Name = "header", IsStructure = true,
            Fields =
            [
                new() { Name = "kind", Bits = 8, Default = "7", Role = "MessageId" },
                new() { Name = "size", Bits = 16, Role = "Size" },
                new() { Name = "core", Kind = "Struct", Structure = "inner", Bits = 8, Values = new() { ["id"] = "9" } },
                new() { Name = "list", Kind = "Repeat", Structure = "inner", Bits = 8, Count = 2 }
            ]
        };

        var leaves = MessageFieldLinks.InnerFields("header", Map(inner, header), out string problem);

        Assert.Equal("", problem);
        Assert.Equal(["kind", "size", "core.id", "list[0].id", "list[1].id"], leaves!.Select(leaf => leaf.Name));
        Assert.Equal("7", leaves![0].Default);
        Assert.Equal("Size", leaves[1].Role);
        Assert.Equal("9", leaves[2].Default);
    }

    [Fact]
    public void InnerFields_ReturnsNullWithAReasonWhenTheSharedTypeIsMissingOrBroken()
    {
        var broken = new MessageFormat { Name = "broken", IsStructure = true, Fields = [new() { Name = "x", Kind = "Hex" }] };
        var message = new MessageFormat { Name = "message", Fields = [Number("x")] };
        var map = Map(broken, message);

        Assert.Null(MessageFieldLinks.InnerFields(null, map, out string unset));
        Assert.Contains("共通型を選ぶ", unset);
        Assert.Null(MessageFieldLinks.InnerFields("message", map, out _));
        Assert.Null(MessageFieldLinks.InnerFields("broken", map, out string problem));
        Assert.StartsWith("共通型に誤りがあるため", problem);
    }

    [Fact]
    public void PruneValues_DropsTheValuesOfFieldsTheNewSharedTypeDoesNotHave()
    {
        var header = new MessageFormat { Name = "header", IsStructure = true, Fields = [Number("kind")] };
        var field = new MessageField { Name = "h", Kind = "Struct", Structure = "header", Bits = 8, Values = new() { ["kind"] = "1", ["gone"] = "2" } };
        var only = new MessageField { Name = "h", Kind = "Struct", Structure = "header", Bits = 8, Values = new() { ["gone"] = "2" } };
        var unknown = new MessageField { Name = "h", Kind = "Struct", Structure = "missing", Bits = 8, Values = new() { ["gone"] = "2" } };

        MessageFieldLinks.PruneValues(field, Map(header));
        MessageFieldLinks.PruneValues(only, Map(header));
        MessageFieldLinks.PruneValues(unknown, Map(header));

        Assert.Equal(["kind"], field.Values!.Keys);
        Assert.Null(only.Values);
        // 中の項目が分からない間は、値を残して検証で知らせる。
        Assert.Equal(["gone"], unknown.Values!.Keys);
    }

    [Fact]
    public void RenameValueKeys_FollowsARenamedFieldThroughNestedTypesAndRepeats()
    {
        var inner = new MessageFormat { Name = "inner", IsStructure = true, Fields = [Number("ident")] };
        var header = new MessageFormat
        {
            Name = "header", IsStructure = true,
            Fields =
            [
                Number("kind"),
                new() { Name = "core", Kind = "Struct", Structure = "inner", Bits = 8, Values = new() { ["id"] = "9" } },
                new() { Name = "list", Kind = "Repeat", Structure = "inner", Bits = 8, Count = 2 }
            ]
        };
        var user = new MessageField
        {
            Name = "hdr", Kind = "Struct", Structure = "header", Bits = 8,
            Values = new() { ["kind"] = "1", ["core.id"] = "2", ["list[1].id"] = "3" }
        };
        var message = new MessageFormat { Name = "message", Fields = [user] };
        MessageFormat[] all = [inner, header, message];

        // inner の id を ident に変えたあと（定義の項目名は先に変わっている）。
        Assert.True(MessageFieldLinks.RenameValueKeys(all, "inner", "id", "ident"));

        Assert.Equal(["kind", "core.ident", "list[1].ident"], user.Values!.Keys.OrderBy(key => key.Length));
        Assert.Equal("2", user.Values["core.ident"]);
        Assert.Equal(["ident"], header.Fields[1].Values!.Keys);
        Assert.False(MessageFieldLinks.RenameValueKeys(all, "inner", "id", "ident"));

        // 途中の階層（header の core）の名前を変えたとき。
        header.Fields[1].Name = "main";
        Assert.True(MessageFieldLinks.RenameValueKeys(all, "header", "core", "main"));
        Assert.Equal("2", user.Values["main.ident"]);
        Assert.DoesNotContain("core.ident", user.Values.Keys);
    }

    [Fact]
    public void RenamePath_FollowsAFieldOfASharedTypeFromTheMessageThatEmbedsIt()
    {
        var inner = new MessageFormat { Name = "inner", IsStructure = true, Fields = [Number("ident")] };
        var header = new MessageFormat { Name = "header", IsStructure = true, Fields = [Number("kind"), new() { Name = "core", Kind = "Struct", Structure = "inner", Bits = 8 }] };
        var message = new MessageFormat { Name = "message", Fields = [new() { Name = "hdr", Kind = "Struct", Structure = "header", Bits = 8 }, Number("id")] };
        MessageFormat[] all = [inner, header, message];

        Assert.Equal("hdr.core.ident", MessageFieldLinks.RenamePath("hdr.core.id", "message", all, "inner", "id", "ident"));
        // メッセージに直接置いた同じ名前の項目や、関係のない経路は変えない。
        Assert.Equal("id", MessageFieldLinks.RenamePath("id", "message", all, "inner", "id", "ident"));
        Assert.Equal("hdr.kind", MessageFieldLinks.RenamePath("hdr.kind", "message", all, "inner", "id", "ident"));
        Assert.Null(MessageFieldLinks.RenamePath("hdr.kind", "message", all, "header", "kind", null));
        Assert.Equal("x.y", MessageFieldLinks.RenamePath("x.y", "unknown", all, "header", "kind", "k"));
    }

    [Fact]
    public void RenameValueKeys_DropsTheValuesOfARemovedFieldAndClearsAnEmptySet()
    {
        var header = new MessageFormat { Name = "header", IsStructure = true, Fields = [Number("kind")] };
        var user = new MessageField { Name = "hdr", Kind = "Struct", Structure = "header", Bits = 8, Values = new() { ["kind"] = "1", ["gone"] = "2" } };
        var other = new MessageField { Name = "o", Kind = "Struct", Structure = "another", Bits = 8, Values = new() { ["gone"] = "5" } };
        var message = new MessageFormat { Name = "message", Fields = [user, other] };

        Assert.True(MessageFieldLinks.RenameValueKeys([header, message], "header", "gone", null));
        Assert.Equal(["kind"], user.Values!.Keys);
        // 別の共通型を埋め込んだ項目の、同じ名前の値には触れない。
        Assert.Equal(["gone"], other.Values!.Keys);

        Assert.True(MessageFieldLinks.RenameValueKeys([header, message], "header", "kind", null));
        Assert.Null(user.Values);
    }
}
