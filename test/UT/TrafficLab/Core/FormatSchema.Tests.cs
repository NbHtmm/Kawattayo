using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class FormatSchemaTests
{
    private static MessageField Number(string name, int bits = 8, string? role = null) => new() { Name = name, Bits = bits, Role = role };

    [Fact]
    public void ReferenceRangesComposeAcrossThreeLevelsAndSurvivePortableJson()
    {
        var leaf = new MessageFormat { Name = "leaf", IsStructure = true, Fields =
            [new() { Name = "locked", MinValue = "1", MaxValue = "4" }, Number("byParent"), Number("byMessage"), Number("unlimited")] };
        var inner = new MessageField { Name = "inner", Kind = "Struct", Structure = "leaf",
            Ranges = new() { ["byParent"] = new("2", "6") } };
        var middle = new MessageFormat { Name = "middle", IsStructure = true, Fields = [inner] };
        var outer = new MessageField { Name = "outer", Kind = "Struct", Structure = "middle",
            Ranges = new() { ["inner.byMessage"] = new("3", "8") } };
        var message = new MessageFormat { Name = "m", Fields = [outer] };
        var json = ProtocolDocument.Write([leaf, middle, message]);
        Assert.Contains("\"version\": 12", json);
        var loaded = ProtocolDocument.Parse(Format.Utf8.GetBytes(json));
        var expanded = Assert.Single(ProtocolDocument.Resolve(loaded));
        Assert.Equal(new[] { (1, 4), (2, 6), (3, 8), (0, 255) }, expanded.Fields.Select(field =>
        {
            var range = MessageCodec.NumericBounds(field);
            return ((int)range.Min, (int)range.Max);
        }));
        var codec = new MessageCodec(expanded);
        var good = new Dictionary<string, string> { ["outer.inner.locked"] = "1", ["outer.inner.byParent"] = "6", ["outer.inner.byMessage"] = "8", ["outer.inner.unlimited"] = "0" };
        Assert.Equal(new byte[] { 1, 6, 8, 0 }, codec.Encode(good));
        good["outer.inner.byMessage"] = "9";
        Assert.Throws<InvalidDataException>(() => codec.Encode(good));
        Assert.Throws<InvalidDataException>(() => codec.Read(new MemoryStream(new byte[] { 1, 7, 8, 0 }), datagram: true));
        Assert.Null(leaf.Fields[1].MaxValue);
        Assert.Null(leaf.Fields[2].MaxValue);

        outer.Ranges["inner.byParent"] = new("3", "5");
        Assert.Contains("指定済み", Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([leaf, middle, message])).Message);
        outer.Ranges.Remove("inner.byParent");
        outer.Ranges["inner.locked"] = new("1", "4");
        Assert.Contains("指定済み", Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([leaf, middle, message])).Message);
        outer.Ranges.Remove("inner.locked");
        outer.Ranges["inner.absent"] = new("0", "1");
        Assert.Contains("inner.absent", Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([leaf, middle, message])).Message);
        outer.Ranges.Remove("inner.absent");
        outer.Ranges["inner.byMessage"] = new("3", "");
        Assert.Contains("両方", Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([leaf, middle, message])).Message);
    }

    [Fact]
    public void ReferenceRangeCanBoundLengthAndAllOccurrencesOfRepeatedType()
    {
        var payload = new MessageFormat { Name = "payload", IsStructure = true, Fields =
            [Number("length"), new() { Name = "bytes", Kind = "Hex", LengthFrom = "length" }] };
        var list = new MessageFormat { Name = "list", IsStructure = true, Fields =
            [new() { Name = "items", Kind = "Repeat", Count = 2, Structure = "payload" }] };
        var body = new MessageField { Name = "body", Kind = "Struct", Structure = "list",
            Ranges = new() { ["items[].length"] = new("1", "2") } };
        var message = new MessageFormat { Name = "m", MaxWireBytes = 6, Fields = [body] };
        var json = ProtocolDocument.Write([payload, list, message]);
        Assert.Contains("items[].length", json);
        var defs = ProtocolDocument.Parse(Format.Utf8.GetBytes(json));
        var format = Assert.Single(ProtocolDocument.Resolve(defs));
        Assert.Null(defs.Single(def => def.Name == "payload").Fields[0].MaxValue);
        Assert.Equal(new long?[] { 2, 2 }, format.Fields.Where(f => f.LengthFrom is not null).Select(f => f.MaxBytes));
        Assert.Equal(new long?[] { 1, 1 }, format.Fields.Where(f => f.LengthFrom is not null).Select(f => f.MinBytes));
        var codec = new MessageCodec(format);
        var values = new Dictionary<string, string> { ["body.items[0].bytes"] = "AABB", ["body.items[1].bytes"] = "CC" };
        Assert.Equal(new byte[] { 2, 0xaa, 0xbb, 1, 0xcc }, codec.Encode(values));
        values["body.items[1].bytes"] = "001122";
        Assert.Throws<InvalidDataException>(() => codec.Encode(values));
    }

    private static MessageFormat Header() => new()
    {
        Name = "header", IsStructure = true,
        Fields =
        [
            Number("protocol", 8, "ProtocolId"), Number("id", 16, "MessageId"), new() { Name = "size", Bits = 16, Role = "Size" },
            new() { Name = "note", Bits = 8, Default = "9" }
        ]
    };

    private static MessageFormat Message(string name, Dictionary<string, string>? values, params MessageField[] body) => new()
    {
        Name = name, Fields = [new() { Name = "h", Kind = "Struct", Structure = "header", Values = values }, .. body]
    };

    [Fact]
    public void SizeBudget_SerializesCompactlyAndValidatesTechnicalLimitWithoutLargeAllocations()
    {
        var compact = new MessageFormat
        {
            Name = "compact", MaxWireBytes = 8192,
            Fields = [new() { Name = "items", Kind = "Repeat", Count = 8192, Bits = 8 }]
        };
        string json = ProtocolDocument.Write([compact]);
        Assert.Contains("\"count\": 8192", json);
        Assert.Contains("\"maxWireBytes\": 8192", json);
        Assert.DoesNotContain("items[0]", json);
        Assert.True(json.Length < 750);
        var loaded = ProtocolDocument.Parse(Format.Utf8.GetBytes(json)).Single();
        Assert.Equal(8192L, loaded.MaxWireBytes);
        Assert.Equal(8192, new FormatSchema([loaded]).Expand(loaded).Format.Fields.Count);
        loaded.MaxWireBytes = 8191;
        Assert.Contains("8191", Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([loaded])).Message);

        var chunk = new MessageFormat
        {
            Name = "chunk", IsStructure = true,
            Fields = Enumerable.Range(0, 8).Select(i => new MessageField
                { Name = "section" + i, Kind = "Hex", Bytes = Format.MaxMessageBytes }).ToList()
        };
        var huge = new MessageFormat
        {
            Name = "huge", MaxWireBytes = Format.MaxConfiguredMessageBytes,
            Fields = [new() { Name = "chunks", Kind = "Repeat", Count = 2048, Structure = chunk.Name }]
        };
        json = ProtocolDocument.Write([chunk, huge]);
        Assert.Contains("17179869184", json);
        Assert.Equal(Format.MaxConfiguredMessageBytes, ProtocolDocument.Parse(Format.Utf8.GetBytes(json)).Last().MaxWireBytes);
        var codec = new MessageCodec(new FormatSchema([chunk, huge]).Expand(huge).Format);
        Assert.Contains("一括変換", Assert.Throws<InvalidDataException>(() => codec.Encode(new())).Message);
        huge.MaxWireBytes -= 1;
        Assert.Contains("17179869183", Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([chunk, huge])).Message);
        huge.MaxWireBytes = Format.MaxConfiguredMessageBytes + 1;
        Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([chunk, huge]));
    }

    [Fact]
    public void SizeBudget_ChecksVariableMaximumAgainstExplicitWireLimitAndSizeField()
    {
        var message = new MessageFormat
        {
            Name = "sized", MaxWireBytes = 300,
            Fields = [new() { Name = "size", Role = "Size", Bits = 8 },
                new() { Name = "len", Bits = 16 },
                new() { Name = "data", Kind = "Hex", LengthFrom = "len", MaxBytes = 512 }]
        };
        Assert.Contains("9 ビット", Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([message])).Message);
        message.MaxWireBytes = 255;
        Assert.NotEmpty(ProtocolDocument.Write([message]));
    }

    [Fact]
    public void Expand_LargeFixedRepeatUsesTheNewPerMessageBudget()
    {
        var block = new MessageFormat
        {
            Name = "block", IsStructure = true,
            Fields = [new() { Name = "samples", Kind = "Repeat", Count = FormatSchema.MaxRepeat, Bits = 8 }]
        };
        var message = new MessageFormat
        {
            Name = "large",
            Fields = [new() { Name = "blocks", Kind = "Repeat", Count = 64, Structure = block.Name }]
        };
        var schema = new FormatSchema([block, message]);

        var expanded = schema.Expand(message).Format;
        Assert.Equal(131_072, expanded.Fields.Count);
        Assert.Equal("blocks[63].samples[2047]", expanded.Fields[^1].Name);
        var codec = new MessageCodec(expanded);
        var input = expanded.Fields.ToDictionary(field => field.Name, field => "0");
        input[expanded.Fields[^1].Name] = "255";
        byte[] data = codec.Encode(input);
        Assert.Equal(131_072, data.Length);
        Assert.Equal("255", codec.Read(new MemoryStream(data), datagram: true).Values[expanded.Fields[^1].Name]);

        message.Fields.Add(Number("extra"));
        Assert.Contains("131072", Assert.Throws<InvalidDataException>(() => schema.Expand(message)).Message);
    }

    [Fact]
    public void Expand_UsesTheValuesOfEachMessageForTheSharedHeader()
    {
        var header = Header();
        var first = Message("first", new() { ["protocol"] = "0x10", ["id"] = "1" });
        var second = Message("second", new() { ["id"] = "2", ["note"] = "" });
        var schema = new FormatSchema([header, first, second]);

        var a = schema.Expand(first).Format.Fields.ToDictionary(field => field.Name, field => field.Default);
        var b = schema.Expand(second).Format.Fields.ToDictionary(field => field.Name, field => field.Default);

        // 同じ共通型でも、メッセージごとに決めた値が入る。決めていない項目は共通型の初期値のまま。
        Assert.Equal(("0x10", "1", "9"), (a["h.protocol"], a["h.id"], a["h.note"]));
        Assert.Equal((null, "2", "9"), (b["h.protocol"], b["h.id"], b["h.note"]));
        // 共通型そのものは変わらない。
        Assert.Null(header.Fields[1].Default);
    }

    [Fact]
    public void Expand_LetsTheOuterDefinitionDecideValuesOfANestedType()
    {
        var inner = new MessageFormat { Name = "inner", IsStructure = true, Fields = [Number("x"), Number("y")] };
        var outer = new MessageFormat
        {
            Name = "outer", IsStructure = true,
            Fields = [new() { Name = "in", Kind = "Struct", Structure = "inner", Values = new() { ["x"] = "1", ["y"] = "2" } }]
        };
        var message = new MessageFormat
        {
            Name = "message", Fields = [new() { Name = "o", Kind = "Struct", Structure = "outer", Values = new() { ["in.x"] = "7" } }]
        };

        var leaves = new FormatSchema([inner, outer, message]).Expand(message).Format.Fields;

        Assert.Equal([("o.in.x", "7"), ("o.in.y", "2")], leaves.Select(leaf => (leaf.Name, leaf.Default)));
    }

    [Fact]
    public void Expand_RejectsValuesThatDoNotFitOrDoNotExist()
    {
        var header = Header();
        void Fails(Dictionary<string, string> values) =>
            Assert.Throws<InvalidDataException>(() => new FormatSchema([header, Message("m", values)]).Expand(Message("m", values)));

        Fails(new() { ["protocol"] = "256" });
        Fails(new() { ["missing"] = "1" });
        // 自動で入るメッセージサイズには、値を決められない。
        Fails(new() { ["size"] = "4" });
        // メッセージごとの値は、共通型を埋め込む項目だけが持てる。
        var plain = new MessageFormat { Name = "plain", Fields = [new() { Name = "x", Bits = 8, Values = new() { ["a"] = "1" } }] };
        Assert.Throws<InvalidDataException>(() => new FormatSchema([plain]).Expand(plain));
    }

    [Fact]
    public void Expand_TreatsRolesAsHeadersAndCountsTheSizeFromTheRightPlace()
    {
        var header = Header();
        header.Fields[2].SizeBody = true;
        header.Fields[2].SizeUnit = 2;
        var message = Message("m", null, Number("a", 16), new() { Name = "whole", Bits = 8, Role = "Size" }, Number("b"));

        var leaves = new FormatSchema([header, message]).Expand(message).Format.Fields;

        Assert.Equal(["h.protocol", "h.id", "h.size", "h.note", "a", "whole", "b"], leaves.Select(leaf => leaf.Name));
        // 役割のある項目は、印を付けなくてもヘッダとして扱う。
        Assert.Equal([true, true, true, false, false, true, false], leaves.Select(leaf => leaf.IsHeader));
        // ヘッダを含めないサイズは、その項目を含む共通型の後ろ（a）から数える。全体のサイズは先頭から数える。
        Assert.Equal((4, 2), (leaves[2].SizeStart, leaves[2].SizeUnit));
        Assert.Equal((0, 1), (leaves[5].SizeStart, leaves[5].SizeUnit));
        Assert.All(leaves.Where(leaf => leaf.Role != "Size"), leaf => Assert.Equal(-1, leaf.SizeStart));
    }

    [Fact]
    public void Expand_RejectsMisplacedRolesAndSizeSettings()
    {
        void Fails(params MessageField[] fields)
        {
            var format = new MessageFormat { Name = "m", Fields = [.. fields] };
            Assert.Throws<InvalidDataException>(() => new FormatSchema([format]).Expand(format));
        }

        Fails(new MessageField { Name = "x", Kind = "Hex", Bytes = 2, Role = "MessageId" });
        Fails(new MessageField { Name = "x", Bits = 8, Role = "Unknown" });
        Fails(new MessageField { Name = "x", Bits = 8, SizeUnit = 2 });
        Fails(new MessageField { Name = "x", Bits = 8, Role = "Size", SizeUnit = 3 });
        Fails(new MessageField { Name = "x", Bits = 8, Role = "Size", Default = "1" });
        // 自動で入るサイズは、長さ・分岐・回数の判定に使えない。
        Fails(new MessageField { Name = "x", Bits = 8, Role = "Size" }, new MessageField { Name = "d", Kind = "Hex", LengthFrom = "x" });
        Fails(new MessageField { Name = "x", Bits = 8, Role = "Size" }, new MessageField { Name = "d", Bits = 8, WhenField = "x", WhenEquals = "1" });
    }
}
