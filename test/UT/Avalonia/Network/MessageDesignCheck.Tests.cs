using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageDesignCheckTests
{
    private static MessageField Number(string name, int bits = 8, string? whenField = null, string? whenEquals = null) =>
        new() { Name = name, Bits = bits, WhenField = whenField, WhenEquals = whenEquals };

    private static MessageField Bytes(string name, int bytes) => new() { Name = name, Kind = "Hex", Bytes = bytes };

    private static MessageField Text(string name, string lengthFrom) => new() { Name = name, Kind = "Text", LengthFrom = lengthFrom };

    private static MessageFormat Message(string name, params MessageField[] fields) => new() { Name = name, Fields = [.. fields] };

    private static MessageFormat Structure(string name, params MessageField[] fields) => new() { Name = name, IsStructure = true, Fields = [.. fields] };

    private static IReadOnlyList<DesignFinding> Check(MessageFormat definition, params MessageFormat[] others) =>
        MessageDesignCheck.Check(definition, [definition, .. others]);

    private static string[] Codes(IEnumerable<DesignFinding> findings) => [.. findings.Select(finding => finding.Code)];

    [Fact]
    public void Check_ReportsNothingForAnAlignedMessageOfWholeWords()
    {
        var message = Message("status", Number("kind"), Number("flags"), Number("seq", 16), Number("value", 32));

        Assert.Empty(Check(message));
        Assert.Equal("", MessageDesignCheck.Summary([]));
    }

    [Fact]
    public void Check_ReportsWhyADefinitionCannotBeSavedAsAnErrorAndStillChecksTheLayout()
    {
        var message = Message("status", Number("flag", 3), Bytes("data", 2));

        var findings = Check(message);

        var error = Assert.Single(findings, finding => finding.Level == DesignLevel.Error);
        Assert.Equal(("MD001", "status", (string?)null), (error.Code, error.Definition, error.Field));
        Assert.Contains("あと 5 ビット", error.Text);
        // 保存できない定義でも、どこに予備が要るかは分かるようにする。
        Assert.Contains(findings, finding => finding.Code == "MD101" && finding.Field == "data");
        Assert.Equal(DesignLevel.Error, findings[0].Level);
        // 項目のない定義も、保存できない理由だけを返す。
        Assert.Equal(["MD001"], Codes(Check(Message("empty"))));
    }

    [Fact]
    public void Check_WarnsWhenAByteUnitFieldStartsInTheMiddleOfAByte()
    {
        var message = Message("note", Number("len", 12), Text("text", "len"), Number("reserved", 4), Number("crc", 16));

        var findings = Check(message);

        var text = Assert.Single(findings, finding => finding.Code == "MD101" && finding.Field == "text");
        Assert.Equal(DesignLevel.Warning, text.Level);
        Assert.Contains("4 ビット目", text.Text);
        Assert.Contains("4 ビットの予備", text.Text);
        // 予備でそろえた後ろの数値は、バイト境界から始まる。
        Assert.DoesNotContain(findings, finding => finding.Code == "MD101" && finding.Field == "crc");
        // ビット単位の数値（12 ビットなど）は、途中から始まってもよい。
        Assert.DoesNotContain(Check(Message("bits", Number("a", 4), Number("b", 12))), finding => finding.Code == "MD101");
        // 8 の倍数の幅の数値は、バイト単位の項目として扱う。
        Assert.Contains(Check(Message("word", Number("a", 4), Number("b", 16), Number("c", 4))), finding => finding.Code == "MD101" && finding.Field == "b");
    }

    [Fact]
    public void Check_FollowsEmbeddedTypesAndBranchesWhenLookingForFieldsThatStartMidByte()
    {
        var flags = Structure("flags", Number("ready", 1), Number("mode", 2));
        var message = Message("frame", new MessageField { Name = "head", Kind = "Struct", Structure = "flags" }, Bytes("body", 2), Number("pad", 5));

        var findings = MessageDesignCheck.Check(message, [flags, message]);

        Assert.Contains(findings, finding => finding.Code == "MD101" && finding.Field == "body" && finding.Text.Contains("3 ビット目"));
        // 共通型の側には、大きさがバイト単位でないことを知らせる。
        var odd = Assert.Single(MessageDesignCheck.Check(flags, [flags, message]), finding => finding.Code == "MD203");
        Assert.Contains("3 ビット", odd.Text);
        // 分岐の片方だけがずれるときは、ずれることがあると知らせる。
        var branched = Message("choice", Number("kind"), Number("a", 4, "kind", "1"), Number("b", 8, "kind", "2"), Bytes("tail", 1), Number("pad", 4));
        Assert.Contains(Check(branched), finding => finding.Code == "MD101" && finding.Field == "tail" && finding.Text.Contains("分岐や回数によって"));
    }

    [Fact]
    public void Check_SuggestsNaturalBoundariesOnlyForNumbersWhosePlaceIsFixed()
    {
        var message = Message("status", Number("kind"), Number("seq", 16), Number("len", 8), Text("text", "len"), Number("tail", 32));

        var findings = Check(message);

        var seq = Assert.Single(findings, finding => finding.Code == "MD201");
        Assert.Equal(("seq", DesignLevel.Info), (seq.Field, seq.Level));
        Assert.Contains("2 バイト境界", seq.Text);
        Assert.Contains("1 バイトの予備", seq.Text);
        // 可変長の後ろの数値は位置が決まらないので、境界は見ない（後ろにあること自体を知らせる）。
        Assert.Contains(findings, finding => finding.Code == "MD209" && finding.Field == "tail");
    }

    [Fact]
    public void Check_SuggestsWholeWordsForFixedMessagesOnly()
    {
        var odd = Assert.Single(Check(Message("status", Number("kind"), Number("value", 16))), finding => finding.Code == "MD202");
        Assert.Contains("3 バイト", odd.Text);
        Assert.Contains("あと 1 バイト", odd.Text);
        Assert.Null(odd.Field);
        // 可変長を含むメッセージと共通型は、全体の大きさを見ない。
        Assert.DoesNotContain(Check(Message("note", Number("len"), Text("text", "len"))), finding => finding.Code == "MD202");
        Assert.DoesNotContain(Check(Structure("part", Number("kind"))), finding => finding.Code == "MD202");
    }

    [Fact]
    public void Check_WarnsWhenTheCountedRangeDoesNotFitTheUnitOfTheSizeField()
    {
        var message = Message("frame", new MessageField { Name = "size", Bits = 16, Role = "Size", SizeUnit = 2 }, Number("kind"), Number("value", 16), Number("flags", 16));

        var size = Assert.Single(Check(message), finding => finding.Code == "MD102");

        Assert.Equal("size", size.Field);
        Assert.Contains("7 バイト", size.Text);
        Assert.Contains("あと 1 バイト", size.Text);
        // 割り切れる大きさなら知らせない。
        message.Fields.Add(Number("reserved"));
        Assert.DoesNotContain(Check(message), finding => finding.Code == "MD102");
    }

    [Fact]
    public void Check_WarnsWhenPaddingForScatteredBitFieldsCouldBeSaved()
    {
        var scattered = Message("status",
            Number("a", 3), Number("reserved", 5), Number("value", 16), Number("b", 2), Number("reserved2", 6), Number("c", 3), Number("reserved3", 5));

        var saving = Assert.Single(Check(scattered), finding => finding.Code == "MD103");

        Assert.Equal("reserved", saving.Field);
        Assert.Contains("3 か所", saving.Text);
        Assert.Contains("合計 16 ビット", saving.Text);
        Assert.Contains("2 バイト減らせます", saving.Text);
        // 1 か所にまとまっていれば知らせない。
        Assert.DoesNotContain(Check(Message("packed", Number("a", 3), Number("b", 2), Number("c", 3), Number("value", 16))), finding => finding.Code == "MD103");
    }

    [Fact]
    public void Check_ComparesCountersAndLengthsWithTheValuesTheyMustHold()
    {
        var small = Message("list", Number("count", 2), Number("pad", 6),
            new MessageField { Name = "items", Kind = "Repeat", Bits = 8, CountFrom = "count", MaxCount = 5 });
        var wide = Message("list", Number("count", 32),
            new MessageField { Name = "items", Kind = "Repeat", Bits = 8, CountFrom = "count", MaxCount = 5 }, Number("len", 32), Text("text", "len"));

        var tooSmall = Assert.Single(Check(small), finding => finding.Code == "MD104");
        Assert.Contains("3 までしか表せません", tooSmall.Text);
        Assert.Equal(DesignLevel.Warning, tooSmall.Level);
        var tooWide = Check(wide).Where(finding => finding.Code == "MD205").ToArray();
        Assert.Equal(["count", "len"], tooWide.Select(finding => finding.Field));
        Assert.Contains("8 ビットで足ります", tooWide[0].Text);
        Assert.Contains("24 ビットで足ります", tooWide[1].Text);
    }

    [Fact]
    public void Check_WarnsAboutMessageIdsThatAreMissingOrShared()
    {
        var header = Structure("header", new MessageField { Name = "protocol", Role = "ProtocolId", Default = "1" },
            new MessageField { Name = "id", Bits = 16, Role = "MessageId" }, Number("reserved"));
        MessageFormat WithId(string name, string? id) => Message(name, new MessageField
        {
            Name = "header", Kind = "Struct", Structure = "header", Values = id is null ? null : new() { ["id"] = id }
        });
        var first = WithId("first", "0x21");
        var second = WithId("second", "33");
        var third = WithId("third", "34");
        var undecided = WithId("undecided", null);
        MessageFormat[] all = [header, first, second, third, undecided];

        var same = Assert.Single(MessageDesignCheck.Check(first, all), finding => finding.Code == "MD105");
        Assert.Contains("「second」", same.Text);
        Assert.Contains("メッセージID=33", same.Text);
        Assert.DoesNotContain(MessageDesignCheck.Check(third, all), finding => finding.Code == "MD105");
        var missing = Assert.Single(MessageDesignCheck.Check(undecided, all), finding => finding.Code == "MD106");
        Assert.Equal("header", missing.Field);
        Assert.Contains("「header.id」", missing.Text);
        // 共通型の側では、値がメッセージごとに決まるものとして扱う。
        Assert.DoesNotContain(MessageDesignCheck.Check(header, all), finding => finding.Code is "MD105" or "MD106");
    }

    [Fact]
    public void Check_LooksAtPaddingValuesAndByteOrder()
    {
        var message = Message("status", new MessageField { Name = "reserved", Default = "0xFF" }, Number("spare"), Number("a", 16),
            new MessageField { Name = "b", Bits = 16, LittleEndian = true }, Number("c", 32), new MessageField { Name = "yobi", Default = "0" });

        var findings = Check(message);

        Assert.Contains(findings, finding => finding.Code == "MD107" && finding.Field == "reserved");
        Assert.DoesNotContain(findings, finding => finding.Code == "MD107" && finding.Field == "yobi");
        var order = Assert.Single(findings, finding => finding.Code == "MD108");
        Assert.Equal("b", order.Field);
        Assert.Contains("LE：1 個", order.Text);
        // 続いている予備は、先頭で 1 回だけ知らせる。
        var adjacent = Assert.Single(findings, finding => finding.Code == "MD204");
        Assert.Equal("reserved", adjacent.Field);
        Assert.True(MessageDesignCheck.IsPadding(new() { Name = "x", Names = ProtocolNames.Create("予備", null, null, null) }));
        Assert.True(MessageDesignCheck.IsPadding(Number("header.Reserved2")));
        Assert.False(MessageDesignCheck.IsPadding(Number("reservation")));
        Assert.False(MessageDesignCheck.IsPadding(Bytes("reserved", 2)));
    }

    [Fact]
    public void Check_SuggestsRepeatsAndCommonTypesAndFindsUnusedTypes()
    {
        var first = Message("first", Number("kind"), Number("seq", 32), Number("v1", 16), Number("v2", 16), Number("v3", 16), Number("end"));
        var second = Message("second", Number("kind"), Number("seq", 32), Bytes("body", 4), Number("end"));
        var unused = Structure("unused", Number("x"));
        var used = Structure("used", Number("x"));
        var holder = Message("holder", new MessageField { Name = "items", Kind = "Repeat", Structure = "used", Count = 2 });
        MessageFormat[] all = [first, second, unused, used, holder];

        var findings = MessageDesignCheck.Check(first, all);

        var repeat = Assert.Single(findings, finding => finding.Code == "MD206");
        Assert.Equal("v1", repeat.Field);
        Assert.Contains("「v1」から「v3」まで", repeat.Text);
        var prefix = Assert.Single(findings, finding => finding.Code == "MD207");
        Assert.Contains("「second」", prefix.Text);
        Assert.Contains("先頭の 2 項目（kind・seq）", prefix.Text);
        Assert.Contains(MessageDesignCheck.Check(unused, all), finding => finding.Code == "MD208");
        Assert.DoesNotContain(MessageDesignCheck.Check(used, all), finding => finding.Code == "MD208");
        // 2 個だけ並ぶ項目や、1 ビットのフラグの並びは、そのままでよい。
        Assert.DoesNotContain(Check(Message("pair", Number("x", 16), Number("y", 16), Number("f1", 1), Number("f2", 1), Number("f3", 1), Number("f4", 29))),
            finding => finding.Code == "MD206");
    }

    [Fact]
    public void Check_LeavesOutTheRulesThatAreTurnedOffButNeverTheErrors()
    {
        var message = Message("status", Number("flag", 3), Bytes("data", 2));
        var codes = MessageDesignCheck.Rules.Select(rule => rule.Code).ToHashSet();

        var findings = MessageDesignCheck.Check(message, [message], codes);

        Assert.Equal(["MD001"], Codes(findings));
        Assert.False(MessageDesignCheck.CanTurnOff(MessageDesignCheck.Invalid));
        Assert.All(MessageDesignCheck.Rules.Skip(1), rule => Assert.True(MessageDesignCheck.CanTurnOff(rule)));
        // 番号は重ならず、どの決まりにも題と、もとにした決まりの説明がある。
        Assert.Equal(MessageDesignCheck.Rules.Count, codes.Count);
        Assert.All(MessageDesignCheck.Rules, rule => Assert.True(rule.Title.Length > 0 && rule.Basis.Length > 0));
    }

    [Fact]
    public void CheckAll_ListsFindingsByDefinitionAndSummaryCountsThemByLevel()
    {
        var broken = Message("broken", Number("flag", 3));
        var odd = Message("odd", Number("kind"), Number("value", 16));

        var findings = MessageDesignCheck.CheckAll([broken, odd]);

        Assert.Equal(["broken", "odd", "odd"], findings.Select(finding => finding.Definition));
        Assert.Equal("エラー 1・情報 2", MessageDesignCheck.Summary(findings));
        Assert.Equal("警告", MessageDesignCheck.LevelName(DesignLevel.Warning));
    }

    [Theory]
    [InlineData("33", "33")]
    [InlineData("0x21", "33")]
    [InlineData("0XFF", "255")]
    [InlineData(" 7 ", "7")]
    [InlineData("", null)]
    [InlineData("0x", null)]
    [InlineData("abc", null)]
    [InlineData("-1", null)]
    public void Number_ReadsDecimalAndHexadecimalValues(string text, string? expected)
    {
        Assert.Equal(expected, MessageDesignCheck.Number(text)?.ToString());
    }
}
