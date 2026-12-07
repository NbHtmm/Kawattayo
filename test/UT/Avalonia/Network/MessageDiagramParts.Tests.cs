using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageDiagramPartsTests
{
    private static readonly Dictionary<string, MessageFormat> None = [];

    private static MessageField Number(string name, int bits = 8, string? whenField = null, string? whenEquals = null) =>
        new() { Name = name, Bits = bits, WhenField = whenField, WhenEquals = whenEquals };

    private static string[] Names(IEnumerable<MessageField> fields) => fields.Select(field => field.Name).ToArray();

    [Fact]
    public void Create_MakesFieldsThatFormAValidMessageForEveryPart()
    {
        var header = new MessageFormat { Name = "header", IsStructure = true, Fields = [Number("kind")] };
        var message = new MessageFormat { Name = "message", Fields = [] };
        var parts = MessageDiagramParts.For([header, message], message);
        // 1 ビットのフラグを含めても送れる形になるように、8 個並べてバイトの区切りに合わせる。
        foreach (var part in parts)
        {
            int copies = part.Id == "bit" ? 8 : 1;
            for (int i = 0; i < copies; i++)
            {
                var added = MessageDiagramParts.Create(part, Names(message.Fields));
                MessageDiagramParts.Insert(message.Fields, added, message.Fields.Count, null, null, MessageDiagramParts.IsBranch(part));
            }
        }

        var expanded = new FormatSchema([header, message]).Expand(message).Format;
        _ = new MessageCodec(expanded);
        Assert.Equal(message.Fields.Count, Names(message.Fields).Distinct().Count());
        Assert.Contains(message.Fields, field => field is { Kind: "Struct", Structure: "header", Name: "header" });
        Assert.Contains(message.Fields, field => field is { Kind: "Hex", LengthFrom: "data2_len", Name: "data2", Bytes: 0 });
        Assert.Contains(message.Fields, field => field is { Kind: "Repeat", CountFrom: "items2_count", MaxCount: 4, Count: 0 });
    }

    [Fact]
    public void Create_AvoidsNamesInUseAndReturnsTheBodyLast()
    {
        Assert.Equal(["field3"], Names(MessageDiagramParts.Create(MessageDiagramParts.Basic[0], ["field1", "field2"])));
        Assert.Equal(["data"], Names(MessageDiagramParts.Create(MessageDiagramParts.Basic.Single(part => part.Id == "hex"), ["field1"])));
        Assert.Equal(["text2_len", "text2"], Names(MessageDiagramParts.Create(MessageDiagramParts.Basic.Single(part => part.Id == "lentext"), ["text"])));
        Assert.Equal(["items_count2", "items"],
            Names(MessageDiagramParts.Create(MessageDiagramParts.Basic.Single(part => part.Id == "countrepeat"), ["items_count"])));
    }

    [Fact]
    public void Create_TurnsStructureNamesIntoUsableFieldNames()
    {
        var part = new DiagramPart("struct:x", "共通型", "", "common.header[" + new string('a', 40));
        var field = Assert.Single(MessageDiagramParts.Create(part, []));

        Assert.Equal("common.header[" + new string('a', 40), field.Structure);
        Assert.Equal(36, field.Name.Length);
        Assert.StartsWith("common_header_", field.Name);
    }

    [Fact]
    public void For_ListsBasicHeaderAndPaddingPartsThenSharedTypesExceptTheOneBeingEdited()
    {
        var header = new MessageFormat { Name = "header", IsStructure = true };
        var body = new MessageFormat { Name = "body", IsStructure = true };
        var message = new MessageFormat { Name = "message" };

        var parts = MessageDiagramParts.For([header, message, body], body);

        Assert.Equal(MessageDiagramParts.Basic.Concat(MessageDiagramParts.Branch).Concat(MessageDiagramParts.Header).Concat(MessageDiagramParts.Padding).Select(part => part.Id).Append("struct:header"),
            parts.Select(part => part.Id));
        Assert.Equal("header", parts[^1].Structure);
    }

    [Fact]
    public void Create_MakesHeaderPartsWithARoleAndReadableNames()
    {
        MessageField Part(string id) => Assert.Single(MessageDiagramParts.Create(MessageDiagramParts.Header.Single(part => part.Id == id), ["message_id"]));

        Assert.True(Part("protocolid") is { Name: "protocol_id", Kind: "UInt", Bits: 8, Role: "ProtocolId", Names.Japanese: "プロトコルID" });
        // 同じ名前があるときは、番号を付けて重ならないようにする。
        Assert.True(Part("messageid") is { Name: "message_id2", Bits: 16, Role: "MessageId", Names.Japanese: "メッセージID" });
        Assert.True(Part("size") is { Name: "message_size", Bits: 16, Role: "Size", SizeBody: false, SizeUnit: 0, Default: null });
    }

    [Fact]
    public void CreatePadding_MakesAReservedNumberOfTheGivenSize()
    {
        var field = Assert.Single(MessageDiagramParts.CreatePadding(5, ["reserved", "type"]));

        Assert.True(field is { Name: "reserved2", Kind: "UInt", Bits: 5, Names.Japanese: "予備", Default: null, IsHeader: false });
        Assert.Equal(16, Assert.Single(MessageDiagramParts.Create(MessageDiagramParts.Padding.Single(part => part.Id == "pad16"), [])).Bits);
    }

    [Fact]
    public void PaddingBits_ReturnsTheBitsMissingUpToTheBoundary()
    {
        Assert.Equal(0, MessageDiagramParts.PaddingBits(0, 8));
        Assert.Equal(5, MessageDiagramParts.PaddingBits(3, 8));
        Assert.Equal(0, MessageDiagramParts.PaddingBits(16, 8));
        Assert.Equal(8, MessageDiagramParts.PaddingBits(24, 16));
        Assert.Equal(29, MessageDiagramParts.PaddingBits(35, 32));
    }

    [Fact]
    public void OffsetAt_CountsFromTheStartAndRestartsAfterVariablePartsAndBranches()
    {
        List<MessageField> fields =
        [
            Number("sel"), Number("x", 4, "sel", "1"), Number("x2", 2, "sel", "1"), Number("y", 16, "sel", "2"), Number("z"),
            new() { Name = "data", Kind = "Hex", LengthFrom = "z" }, Number("f", 4)
        ];

        Assert.Equal(0, MessageDiagramParts.OffsetAt(fields, None, 0, null, null));
        Assert.Equal(8, MessageDiagramParts.OffsetAt(fields, None, 1, "sel", "1"));
        Assert.Equal(12, MessageDiagramParts.OffsetAt(fields, None, 2, "sel", "1"));
        Assert.Equal(14, MessageDiagramParts.OffsetAt(fields, None, 3, "sel", "1"));
        // 別の値の分岐は、分岐の手前と同じ位置から始まる。
        Assert.Equal(8, MessageDiagramParts.OffsetAt(fields, None, 3, "sel", "2"));
        Assert.Equal(24, MessageDiagramParts.OffsetAt(fields, None, 4, "sel", "2"));
        // 分岐の後ろと可変長の後ろは、そこから数え直す。
        Assert.Equal(0, MessageDiagramParts.OffsetAt(fields, None, 4, null, null));
        Assert.Equal(8, MessageDiagramParts.OffsetAt(fields, None, 5, null, null));
        Assert.Equal(0, MessageDiagramParts.OffsetAt(fields, None, 6, null, null));
        Assert.Equal(4, MessageDiagramParts.OffsetAt(fields, None, 99, null, null));
    }

    [Fact]
    public void OffsetAt_KeepsThePositionInsideTheByteAfterAVariablePartThatStartsMidByte()
    {
        List<MessageField> fields = [Number("len", 12), new() { Name = "text", Kind = "Text", LengthFrom = "len" }, Number("flag", 1)];

        // 可変長の大きさはバイト単位なので、4 ビット目から始まれば、後ろも 4 ビット目から続く。
        Assert.Equal(4, MessageDiagramParts.OffsetAt(fields, None, 2, null, null));
        Assert.Equal(5, MessageDiagramParts.OffsetAt(fields, None, 3, null, null));
        Assert.Equal(3, MessageDiagramParts.PaddingBits(MessageDiagramParts.OffsetAt(fields, None, 3, null, null), 8));
    }

    [Fact]
    public void Create_MakesASelectorAndTwoCasesForTheBranchPart()
    {
        var part = MessageDiagramParts.Branch.Single();
        var added = MessageDiagramParts.Create(part, ["kind", "case1"]);

        Assert.True(MessageDiagramParts.IsBranch(part));
        Assert.False(MessageDiagramParts.IsBranch(MessageDiagramParts.Basic[0]));
        Assert.Equal(["kind2", "case2", "case3"], Names(added));
        Assert.Equal([(null, null), ("kind2", "1"), ("kind2", "2")], added.Select(field => ((string?)field.WhenField, (string?)field.WhenEquals)));
        Assert.All(added, field => Assert.Equal(("UInt", 8), (field.Kind, field.Bits)));
    }

    [Fact]
    public void Insert_KeepsTheConditionsOfTheBranchPartAndSetsThePlaceOnTheOthers()
    {
        List<MessageField> fields = [Number("sel"), Number("a", 8, "sel", "1"), Number("tail")];
        var branch = MessageDiagramParts.Create(MessageDiagramParts.Branch.Single(), Names(fields));

        // 分岐の中へは入れず、続いている分岐の後ろへ送る。
        Assert.Equal(2, MessageDiagramParts.AfterBranches(fields, 1));
        Assert.Equal(2, MessageDiagramParts.AfterBranches(fields, 2));
        Assert.Equal(0, MessageDiagramParts.AfterBranches(fields, 0));
        Assert.Equal(3, MessageDiagramParts.AfterBranches(fields, 99));
        MessageDiagramParts.Insert(fields, branch, 2, null, null, keepOwnConditions: true);

        Assert.Equal(["sel", "a", "kind", "case1", "case2", "tail"], Names(fields));
        Assert.Equal([null, "sel", null, "kind", "kind", null], fields.Select(field => field.WhenField));
        Assert.Equal([null, "1", null, "1", "2", null], fields.Select(field => field.WhenEquals));
        _ = new MessageCodec(new FormatSchema([new MessageFormat { Name = "m", Fields = fields }]).Expand(new MessageFormat { Name = "m", Fields = fields }).Format);
        // 条件のない部品は、入れた場所の分岐の条件になる。
        var plain = MessageDiagramParts.Create(MessageDiagramParts.Basic[0], Names(fields));
        MessageDiagramParts.Insert(fields, plain, 2, "sel", "1");
        Assert.Equal(("sel", "1"), (fields[2].WhenField, fields[2].WhenEquals));
    }

    [Fact]
    public void PaddingIndex_FindsWhereARunOfBitFieldsEndsOffTheByteBoundary()
    {
        // ビットの並びの途中ではなく、バイト単位の項目の手前に入れる。
        Assert.Equal(2, MessageDiagramParts.PaddingIndex([Number("a", 3), Number("b", 2), Number("c", 16)], None, null, 8));
        // バイト列・文字列はビットの続きから詰めて送れるため、手前ではなく末尾でそろえる。
        Assert.Equal(2, MessageDiagramParts.PaddingIndex([Number("a", 3), new() { Name = "d", Kind = "Hex", Bytes = 2 }], None, null, 8));
        Assert.Equal(3, MessageDiagramParts.PaddingIndex(
            [Number("len", 12), new() { Name = "text", Kind = "Text", LengthFrom = "len" }, Number("flag", 1)], None, null, 8));
        // 長さを選んでいても、詰めて送る文字列との間には入れず、その並びの終わりへ入れる。文字列を選べば、その直後へ入れる。
        List<MessageField> packed = [Number("a", 3), Number("pad", 5), Number("len", 12), new() { Name = "text", Kind = "Text", LengthFrom = "len" }, Number("flag", 1)];
        Assert.Equal(5, MessageDiagramParts.PaddingIndex(packed, None, packed[2], 8));
        Assert.Equal(4, MessageDiagramParts.PaddingIndex(packed, None, packed[3], 8));
        // 2 バイト・4 バイト境界にそろえるときは、選んだ項目の直後へ入れる。
        Assert.Equal(3, MessageDiagramParts.PaddingIndex(packed, None, packed[2], 16));
        // 共通型の手前は、これまでどおり並びの終わりとみなす。
        Assert.Equal(1, MessageDiagramParts.PaddingIndex([Number("a", 3), new() { Name = "s", Kind = "Struct", Structure = "x" }], None, null, 8));
        // 続くビットの項目でそろうなら、入れる場所はない。
        Assert.Equal(-1, MessageDiagramParts.PaddingIndex([Number("a", 3), Number("b", 5), Number("c", 16)], None, null, 8));
        // 末尾がずれているときは末尾へ入れる。
        Assert.Equal(2, MessageDiagramParts.PaddingIndex([Number("a", 3), Number("b", 2)], None, null, 8));
        Assert.Equal(-1, MessageDiagramParts.PaddingIndex([], None, null, 8));
    }

    [Fact]
    public void PaddingIndex_PrefersThePlaceAfterTheSelectedFieldWhenItIsOffTheBoundary()
    {
        List<MessageField> fields = [Number("a", 3), Number("b", 5), Number("c", 3)];

        Assert.Equal(1, MessageDiagramParts.PaddingIndex(fields, None, fields[0], 8));
        // 選んだ項目の後ろがそろっているときは、ずれている場所を探す。
        Assert.Equal(3, MessageDiagramParts.PaddingIndex(fields, None, fields[1], 8));
    }

    [Fact]
    public void PaddingIndex_TreatsEachBranchSeparatelyAndUsesTheEndForWordBoundaries()
    {
        List<MessageField> branches = [Number("sel"), Number("x", 4, "sel", "1"), Number("y", 4, "sel", "2"), Number("z")];
        // 分岐が変わるところでは、ビットの並びが途切れる。
        Assert.Equal(2, MessageDiagramParts.PaddingIndex(branches, None, null, 8));

        List<MessageField> words = [Number("a"), Number("b", 16)];
        // 2 バイト・4 バイトの区切りは、途中ではなく末尾でそろえる。
        Assert.Equal(2, MessageDiagramParts.PaddingIndex(words, None, null, 16));
        Assert.Equal(1, MessageDiagramParts.PaddingIndex(words, None, words[0], 16));
        Assert.Equal(-1, MessageDiagramParts.PaddingIndex([Number("a", 16), Number("b", 16)], None, null, 32));
    }

    [Fact]
    public void Insert_PutsFieldsAtThePlaceAndGivesThemTheConditionOfThatPlace()
    {
        var fields = new List<MessageField> { Number("kind"), Number("a", 8, "kind", "1") };

        MessageDiagramParts.Insert(fields, [Number("x_len", 16), Number("x")], 2, "kind", "1");
        MessageDiagramParts.Insert(fields, [Number("tail", 8, "old", "9")], 99, "", "ignored");

        Assert.Equal(["kind", "a", "x_len", "x", "tail"], Names(fields));
        Assert.All(fields.Skip(1).Take(3), field => Assert.Equal(("kind", "1"), (field.WhenField, field.WhenEquals)));
        Assert.Equal((null, null), (fields[4].WhenField, fields[4].WhenEquals));
    }

    [Fact]
    public void Move_ReordersOneFieldAndTakesTheConditionOfWhereItLands()
    {
        var kind = Number("kind");
        var a = Number("a", 8, "kind", "1");
        var b = Number("b");
        var c = Number("c");
        var fields = new List<MessageField> { kind, a, b, c };

        // 後ろの項目を分岐の末尾へ入れると、その分岐の項目になる。
        Assert.True(MessageDiagramParts.Move(fields, [c], 2, "kind", "1"));
        Assert.Equal(["kind", "a", "c", "b"], Names(fields));
        Assert.Equal(("kind", "1"), (c.WhenField, c.WhenEquals));

        // 前の項目を後ろへ動かすときは、抜いた分だけ位置を詰める。
        Assert.True(MessageDiagramParts.Move(fields, [a], 4, null, null));
        Assert.Equal(["kind", "c", "b", "a"], Names(fields));
        Assert.Equal((null, null), (a.WhenField, a.WhenEquals));

        // 同じ場所へ戻したとき、知らない項目を渡したときは、変えない。
        Assert.False(MessageDiagramParts.Move(fields, [b], 2, null, null));
        Assert.False(MessageDiagramParts.Move(fields, [b], 3, null, null));
        Assert.False(MessageDiagramParts.Move(fields, [Number("other")], 0, null, null));
        Assert.False(MessageDiagramParts.Move(fields, [], 0, null, null));
        Assert.Equal(["kind", "c", "b", "a"], Names(fields));
    }

    [Fact]
    public void Move_CarriesAWholeBranchWithoutChangingItsCondition()
    {
        var kind = Number("kind");
        var a = Number("a", 8, "kind", "1");
        var b = Number("b", 8, "kind", "1");
        var tail = Number("tail");
        var end = Number("end");
        var fields = new List<MessageField> { kind, a, b, tail, end };

        Assert.True(MessageDiagramParts.Move(fields, [a, b], 5, null, null, keepCondition: true));

        Assert.Equal(["kind", "tail", "end", "a", "b"], Names(fields));
        Assert.All(new[] { a, b }, field => Assert.Equal(("kind", "1"), (field.WhenField, field.WhenEquals)));
    }

    [Fact]
    public void Resize_ChangesBitsBytesOrRepeatCountAndStaysInRange()
    {
        var number = Number("n", 8);
        Assert.True(MessageDiagramParts.Resize(number, 12, None));
        Assert.Equal(12, number.Bits);
        Assert.False(MessageDiagramParts.Resize(number, 12, None));
        Assert.True(MessageDiagramParts.Resize(number, -5, None));
        Assert.Equal(1, number.Bits);
        Assert.True(MessageDiagramParts.Resize(number, int.MaxValue, None));
        Assert.Equal(MessageCodec.MaxIntegerBits, number.Bits);

        // バイト列・文字列は、近いバイト数に丸める。
        var bytes = new MessageField { Name = "b", Kind = "Hex", Bytes = 4 };
        Assert.True(MessageDiagramParts.Resize(bytes, 44, None));
        Assert.Equal(6, bytes.Bytes);
        Assert.True(MessageDiagramParts.Resize(bytes, 0, None));
        Assert.Equal(1, bytes.Bytes);
        Assert.True(MessageDiagramParts.Resize(bytes, int.MaxValue, None));
        Assert.Equal(Format.MaxMessageBytes, bytes.Bytes);

        // 繰り返しは、1 回分の大きさで割った回数にする。
        var repeat = new MessageField { Name = "r", Kind = "Repeat", Bits = 12, Count = 2 };
        Assert.True(MessageDiagramParts.Resize(repeat, 60, None));
        Assert.Equal((5, 12), (repeat.Count, repeat.Bits));
        Assert.True(MessageDiagramParts.Resize(repeat, 100000, None));
        Assert.Equal(8333, repeat.Count);
        Assert.True(MessageDiagramParts.Resize(repeat, int.MaxValue, None));
        Assert.Equal(FormatSchema.MaxFixedRepeat, repeat.Count);
    }

    [Fact]
    public void Resize_LeavesVariableAndEmbeddedFieldsAlone()
    {
        var header = new MessageFormat { Name = "header", IsStructure = true, Fields = [Number("kind"), Number("seq", 16)] };
        var definitions = new Dictionary<string, MessageFormat> { ["header"] = header };
        var variable = new MessageField { Name = "v", Kind = "Text", LengthFrom = "len" };
        var embedded = new MessageField { Name = "h", Kind = "Struct", Structure = "header" };
        var counted = new MessageField { Name = "c", Kind = "Repeat", Bits = 8, CountFrom = "n", MaxCount = 4 };
        var unknown = new MessageField { Name = "u", Kind = "Repeat", Structure = "missing", Count = 2 };
        var headers = new MessageField { Name = "hs", Kind = "Repeat", Structure = "header", Count = 2 };

        foreach (var field in new[] { variable, embedded, counted, unknown })
        {
            Assert.False(MessageDiagramParts.CanResize(field, definitions));
            Assert.False(MessageDiagramParts.Resize(field, 64, definitions));
        }
        Assert.Equal((0, 4, 2), (variable.Bytes, counted.MaxCount, unknown.Count));
        // 共通型を並べる繰り返しは、共通型 1 つ分ずつ増減する。
        Assert.True(MessageDiagramParts.CanResize(headers, definitions));
        Assert.Equal(24, MessageDiagramParts.StepBits(headers, definitions));
        Assert.True(MessageDiagramParts.Resize(headers, 72, definitions));
        Assert.Equal(3, headers.Count);
        Assert.Equal(1, MessageDiagramParts.StepBits(Number("n"), definitions));
        Assert.Equal(8, MessageDiagramParts.StepBits(variable, definitions));
    }

    [Fact]
    public void UniqueName_NumbersFromOneOnlyWhenAsked()
    {
        Assert.Equal("data", MessageDiagramParts.UniqueName("data", []));
        Assert.Equal("data3", MessageDiagramParts.UniqueName("data", ["data", "data2"]));
        Assert.Equal("field1", MessageDiagramParts.UniqueName("field", [], numbered: true));
        Assert.Equal("field2", MessageDiagramParts.UniqueName("field", ["field1"], numbered: true));
    }
}
