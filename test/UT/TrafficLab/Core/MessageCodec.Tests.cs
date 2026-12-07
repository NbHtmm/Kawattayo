using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageCodecTests
{
    private static MessageCodec Codec(params MessageField[] fields)
    {
        var format = new MessageFormat { Name = "m", Fields = [.. fields] };
        return new MessageCodec(new FormatSchema([format]).Expand(format).Format);
    }

    private static MessageField Size(string name, int bits, bool body = false, int unit = 0) =>
        new() { Name = name, Bits = bits, Role = "Size", SizeBody = body, SizeUnit = unit };

    private static DecodedFrame Read(MessageCodec codec, byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        return codec.Read(stream, datagram: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Repeat1201_SurvivesDefinitionRoundTripAndPreservesLastValue(bool counted)
    {
        var repeat = new MessageField { Name = "items", Kind = "Repeat", Bits = 16, Count = counted ? 0 : 1201,
            CountFrom = counted ? "n" : null, MaxCount = counted ? 1201 : 0 };
        var message = new MessageFormat { Name = "m", Fields = counted ? [new() { Name = "n", Bits = 16 }, repeat] : [repeat] };
        var definitions = ProtocolDocument.Parse(Format.Utf8.GetBytes(ProtocolDocument.Write([message])));
        var codec = new MessageCodec(new FormatSchema(definitions).Expand(definitions[0]).Format);
        var values = Enumerable.Range(0, 1201).ToDictionary(i => $"items[{i}]", i => (i + 1).ToString());
        if (counted) values.Add("n", "1201");
        var data = codec.Encode(values);
        Assert.Equal(1201 * 2 + (counted ? 2 : 0), data.Length);
        Assert.Equal(new byte[] { 0x04, 0xB1 }, data[^2..]);
        Assert.Equal("1201", Read(codec, data).Values["items[1200]"]);
        Assert.Equal(data, codec.Encode(Read(codec, data).Values));
        Assert.ThrowsAny<IOException>(() => Read(codec, data[..^1]));
        if (counted)
        {
            data[1]++;
            Assert.Throws<InvalidDataException>(() => Read(codec, data));
        }
    }

    [Fact]
    public void Layout_TwoVariableRepeatsOver4096Combinations_SaveReloadAndRoundTrip()
    {
        var message = new MessageFormat
        {
            Name = "two-repeats", MaxWireBytes = 2408,
            Fields = [Size("size", 16), new() { Name = "n1", Bits = 16 },
                new() { Name = "a", Kind = "Repeat", CountFrom = "n1", MaxCount = 1201 },
                new() { Name = "n2", Bits = 16 },
                new() { Name = "b", Kind = "Repeat", CountFrom = "n2", MaxCount = 1201 }]
        };

        // 1202 × 1202 通りでも、バイト境界と最大サイズで有効と判定できる。
        string json = ProtocolDocument.Write([message]);
        var definitions = ProtocolDocument.Parse(Format.Utf8.GetBytes(json));
        var codec = new MessageCodec(new FormatSchema(definitions).Expand(definitions.Single()).Format);
        byte[] empty = codec.Encode(new() { ["n1"] = "0", ["n2"] = "0" });
        Assert.Equal(6, empty.Length);
        Assert.Equal("6", Read(codec, empty).Values["size"]);
        var input = new Dictionary<string, string> { ["n1"] = "1201", ["n2"] = "1201" };
        for (int i = 0; i < 1201; i++)
        {
            input[$"a[{i}]"] = "17";
            input[$"b[{i}]"] = "34";
        }

        byte[] full = codec.Encode(input);
        Assert.Equal(2408, full.Length);
        Assert.Equal("17", Read(codec, full).Values["a[1200]"]);
        Assert.Equal("34", Read(codec, full).Values["b[1200]"]);

        message.MaxWireBytes = 2407;
        Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([message]));
        message.MaxWireBytes = 2408;
        message.Fields[0].Bits = 8;
        Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([message]));
    }

    [Fact]
    public void Layout_ManyBitPackedStructures_ValidatesWholeRepeatElement()
    {
        var packed = new MessageFormat
        {
            Name = "packed", IsStructure = true,
            Fields = [new() { Name = "left", Bits = 3 }, new() { Name = "right", Bits = 5 }]
        };
        var message = new MessageFormat
        {
            Name = "packed-repeats", MaxWireBytes = 2408,
            Fields = [Size("size", 16), new() { Name = "n1", Bits = 16 },
                new() { Name = "a", Kind = "Repeat", Structure = packed.Name, CountFrom = "n1", MaxCount = 1201 },
                new() { Name = "n2", Bits = 16 },
                new() { Name = "b", Kind = "Repeat", Structure = packed.Name, CountFrom = "n2", MaxCount = 1201 }]
        };

        var definitions = ProtocolDocument.Parse(Format.Utf8.GetBytes(ProtocolDocument.Write([packed, message])));
        var loaded = definitions.Last();
        var codec = new MessageCodec(new FormatSchema(definitions).Expand(loaded).Format);
        byte[] data = codec.Encode(new() { ["n1"] = "1", ["n2"] = "0", ["a[0].left"] = "5", ["a[0].right"] = "17" });
        Assert.Equal(new byte[] { 0, 7, 0, 1, 0b10110001, 0, 0 }, data);

        packed.Fields[1].Bits = 4;
        Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([packed, message]));
    }

    [Fact]
    public void Layout_ManyIndependentConditions_AcceptsByteAlignedCasesButNotMisalignedCases()
    {
        var fields = new List<MessageField>();
        for (int i = 0; i < 13; i++)
        {
            fields.Add(new() { Name = $"flag{i}", Bits = 1 });
            fields.Add(new() { Name = $"opt{i}", Bits = 8, WhenField = $"flag{i}", WhenEquals = "1" });
        }

        fields.Add(new() { Name = "pad", Bits = 3 });
        fields.Add(new() { Name = "tail", Bits = 16, LittleEndian = true });
        Assert.NotNull(Codec(fields.ToArray()));
        // いずれかの条件でバイト境界がずれるなら、計算を省いて受け付けない。
        fields[1].Bits = 7;
        Assert.Throws<InvalidDataException>(() => Codec(fields.ToArray()));
    }

    [Fact]
    public void Encode_FillsTheMessageSizeIncludingTheHeaderInBytes()
    {
        var codec = Codec(new() { Name = "id", Bits = 8 }, Size("size", 16), new() { Name = "len", Bits = 8 },
            new() { Name = "data", Kind = "Hex", LengthFrom = "len" });

        byte[] data = codec.Encode(new() { ["id"] = "7", ["data"] = "AABBCC" });

        // 全体 7 バイト。可変長の中身に合わせてサイズも変わる。
        Assert.Equal([7, 0, 7, 3, 0xAA, 0xBB, 0xCC], data);
        Assert.Equal([7, 0, 4, 0], codec.Encode(new() { ["id"] = "7", ["data"] = "" }));
        Assert.Equal("7", Read(codec, data).Values["size"]);
        Assert.True(codec.IsAutomatic("size") && codec.IsAutomatic("len") && !codec.IsAutomatic("id") && !codec.IsAutomatic("none"));
    }

    [Fact]
    public void Encode_CountsOnlyTheFieldsAfterTheHeaderWhenAskedAndUsesWordUnits()
    {
        var codec = Codec(new() { Name = "id", Bits = 8 }, Size("size", 8, body: true, unit: 2), new() { Name = "a", Bits = 16 },
            new() { Name = "len", Bits = 8 }, new() { Name = "data", Kind = "Hex", LengthFrom = "len" });

        // size より後ろは a(2) + len(1) + data(3) = 6 バイト = 3 ワード。
        Assert.Equal([1, 3, 0, 5, 3, 1, 2, 3], codec.Encode(new() { ["id"] = "1", ["a"] = "5", ["data"] = "010203" }));
        // ワード単位にならない大きさは送らない。
        var error = Assert.Throws<InvalidDataException>(() => codec.Encode(new() { ["id"] = "1", ["a"] = "5", ["data"] = "0102" }));
        Assert.Contains("2 バイト単位", error.Message);
    }

    [Fact]
    public void Encode_IgnoresAValueGivenForTheSizeAndRejectsVariableDataThatDoesNotFit()
    {
        var error = Assert.Throws<InvalidDataException>(() =>
            Codec(Size("size", 2), new() { Name = "pad", Bits = 6 }, new() { Name = "data", Kind = "Hex", Bytes = 4 }));
        Assert.Contains("5 バイト", error.Message);
        Assert.Contains("3 ビット以上", error.Message);
        Assert.Contains("「size」", error.Message);

        // 実際に可変データを与えるまでは範囲が決まらない。登録はできるが、全体256バイトは8ビットに入らない。
        var variable = Codec(Size("size", 8), new() { Name = "len", Bits = 8 }, new() { Name = "data", Kind = "Hex", LengthFrom = "len" });
        Assert.Equal(255, variable.Encode(new() { ["data"] = new string('0', 253 * 2) }).Length);
        Assert.Contains("9 ビット以上", Assert.Throws<InvalidDataException>(() =>
            variable.Encode(new() { ["data"] = new string('0', 254 * 2) })).Message);
        var tooLong = new byte[256];
        tooLong[1] = 254;
        Assert.Contains("9 ビット以上", Assert.Throws<InvalidDataException>(() => Read(variable, tooLong)).Message);
        var small = Codec(Size("size", 8), new() { Name = "x", Bits = 8 });
        Assert.Equal([2, 9], small.Encode(new() { ["size"] = "200", ["x"] = "9" }));
        // 送信値として指定することはできない（照合では指定できる）。
        Assert.Throws<InvalidDataException>(() => small.Normalize(new() { ["size"] = "2" }));
        small.Normalize(new() { ["size"] = "0x02" }, allowLength: true);
    }

    [Fact]
    public void Constructor_VerifiesTheWidthUsingBodyScopeAndWordUnits()
    {
        var largeBody = new MessageField { Name = "body", Kind = "Hex", Bytes = 510 };
        var codec = Codec(new() { Name = "prefix", Bits = 8 }, Size("words", 8, body: true, unit: 2), largeBody);
        byte[] data = codec.Encode(new() { ["prefix"] = "0", ["body"] = new string('0', 1020) });
        Assert.Equal(512, data.Length);
        Assert.Equal(255, data[1]);
        Assert.Throws<InvalidDataException>(() =>
            Codec(new() { Name = "prefix", Bits = 8 }, Size("words", 8, unit: 2), largeBody));
        largeBody.Bytes = 512;
        Assert.Contains("9 ビット以上", Assert.Throws<InvalidDataException>(() =>
            Codec(Size("words", 8, body: true, unit: 2), largeBody)).Message);
    }

    [Fact]
    public void Constructor_FindsOverflowInAReachableBranchAndVariableRepeat()
    {
        var kind = new MessageField { Name = "kind", Bits = 8 };
        var branchSize = Size("size", 8);
        branchSize.WhenField = "kind";
        branchSize.WhenEquals = "1";
        var branch = new MessageField { Name = "body", Kind = "Hex", Bytes = 254, WhenField = "kind", WhenEquals = "2" };
        // 大きい分岐でサイズ欄を送らないなら幅を調べない。
        _ = Codec(kind, branchSize, branch);
        branch.WhenEquals = "1";
        Assert.Throws<InvalidDataException>(() => Codec(kind, branchSize, branch));

        var repeat = new MessageField { Name = "items", Kind = "Repeat", Bits = 8, CountFrom = "n", MaxCount = 254 };
        var counter = new MessageField { Name = "n", Bits = 8 };
        Assert.Contains("256 バイト", Assert.Throws<InvalidDataException>(() => Codec(Size("size", 8), counter, repeat)).Message);
        repeat.MaxCount = 253;
        _ = Codec(Size("size", 8), counter, repeat);
    }

    [Fact]
    public void Constructor_RejectsExcessiveLayoutWorkOnlyWhenBoundsCannotProveSafety()
    {
        var fixedRows = Enumerable.Range(0, 17).Select(i =>
            new MessageField { Name = $"fixed_{i}", Kind = "Repeat", Bits = 8, Count = FormatSchema.MaxRepeat }).ToArray();
        Assert.True(Codec(fixedRows).Fields.Count > 8192);
        MessageField[] counted = [.. fixedRows, new() { Name = "n", Bits = 16 },
            new() { Name = "varying", Kind = "Repeat", Bits = 8, CountFrom = "n", MaxCount = 2047 }];
        Assert.True(Codec(counted).Fields.Count > 32_768);
        counted[^1].Bits = 1;
        Assert.Contains("2048 通りの条件", Assert.Throws<InvalidDataException>(() => Codec(counted)).Message);
    }

    [Fact]
    public void Codec_UsesTheLargeCeilingAndWorksWithoutASizeField()
    {
        int length = Format.MaxMessageBytes;
        var codec = Codec(new MessageField { Name = "payload", Kind = "Hex", Bytes = length });
        var data = new byte[length];
        data[^1] = 0xA5;
        var decoded = Read(codec, data);
        Assert.EndsWith("A5", decoded.Values["payload"]);
        Assert.Equal(data, codec.Encode(decoded.Values));
        Assert.Throws<EndOfStreamException>(() => Read(codec, data[..^1]));

        var variable = Codec(new() { Name = "len", Bits = 24 }, new() { Name = "payload", Kind = "Hex", LengthFrom = "len" });
        Assert.Throws<InvalidDataException>(() => variable.Encode(decoded.Values));
        byte[] lengthPrefix = [(byte)(length >> 16), (byte)(length >> 8), (byte)length];
        Assert.Throws<InvalidDataException>(() => Read(variable, lengthPrefix));
    }

    [Fact]
    public void VariableMaximumIsCheckedOnBothEncodeAndReadInBytes()
    {
        var codec = Codec(new() { Name = "n", Bits = 8 },
            new() { Name = "value", Kind = "Text", LengthFrom = "n", MaxBytes = 3 });
        Assert.Equal("日", Read(codec, codec.Encode(new() { ["value"] = "日" })).Values["value"]);
        Assert.Contains("最大 3 バイト", Assert.Throws<InvalidDataException>(() =>
            codec.Encode(new() { ["value"] = "日本" })).Message);
        // 本文が届くのを待たず、長さ欄が上限を超えた時点で拒否する。
        Assert.Contains("最大 3 バイト", Assert.Throws<InvalidDataException>(() => Read(codec, [4])).Message);
    }

    [Fact]
    public void Read_RejectsDataWhoseStatedSizeDiffersFromTheRealSize()
    {
        var codec = Codec(new() { Name = "id", Bits = 8 }, Size("size", 8), new() { Name = "x", Bits = 8 });

        Assert.Equal("3", Read(codec, [1, 3, 9]).Values["size"]);
        Assert.Throws<InvalidDataException>(() => Read(codec, [1, 4, 9]));
        Assert.Throws<InvalidDataException>(() => Read(codec, [1, 0, 9]));
    }

    [Fact]
    public void Read_ChecksTheSizeOfTheBranchThatWasActuallySent()
    {
        var codec = Codec(new() { Name = "kind", Bits = 8 }, Size("size", 8), new() { Name = "a", Bits = 8, WhenField = "kind", WhenEquals = "1" },
            new() { Name = "b", Bits = 32, WhenField = "kind", WhenEquals = "2" });

        Assert.Equal([1, 3, 5], codec.Encode(new() { ["kind"] = "1", ["a"] = "5" }));
        Assert.Equal([2, 6, 0, 0, 0, 5], codec.Encode(new() { ["kind"] = "2", ["b"] = "5" }));
        Assert.Equal([3, 2], codec.Encode(new() { ["kind"] = "3" }));
        Assert.Equal("6", Read(codec, [2, 6, 0, 0, 0, 5]).Values["size"]);
        Assert.Throws<InvalidDataException>(() => Read(codec, [2, 3, 0, 0, 0, 5]));
    }

    [Fact]
    public void Constructor_TellsHowManyBitsAreMissingWhenTheFormatDoesNotEndOnAByte()
    {
        var error = Assert.Throws<InvalidDataException>(() => Codec(new() { Name = "id", Bits = 8 }, new() { Name = "flag", Bits = 1 }));

        Assert.Contains("バイトの区切りで終わっていません（あと 7 ビット）", error.Message);
        // 大きさが範囲を外れる形は、別の理由として伝える。
        Assert.Contains("固定部分が1～", Assert.Throws<InvalidDataException>(() => Codec(new() { Name = "a", Kind = "Hex", Bytes = Format.MaxMessageBytes }, new() { Name = "b", Kind = "Hex", Bytes = 1 })).Message);
    }

    [Fact]
    public void Encode_PacksAVariableTextRightAfterBitsWithoutPadding()
    {
        var codec = Codec(new() { Name = "len", Bits = 4 }, new() { Name = "text", Kind = "Text", LengthFrom = "len" }, new() { Name = "tail", Bits = 4 });

        // 0010 | 0100 0001 | 0100 0010 | 1111
        byte[] data = codec.Encode(new() { ["text"] = "AB", ["tail"] = "15" });

        Assert.True(codec.UnalignedBytes);
        Assert.Equal([0x24, 0x14, 0x2F], data);
        var values = Read(codec, data).Values;
        Assert.Equal(("2", "AB", "15"), (values["len"], values["text"], values["tail"]));
        // 長さ 0 のときは、前後のビットだけが並ぶ。
        Assert.Equal([0x0F], codec.Encode(new() { ["text"] = "", ["tail"] = "15" }));
        Assert.Equal("", Read(codec, [0x0F]).Values["text"]);
    }

    [Fact]
    public void Encode_PacksAFixedByteFieldThatStartsInTheMiddleOfAByte()
    {
        var codec = Codec(new() { Name = "flag", Bits = 1 }, new() { Name = "data", Kind = "Hex", Bytes = 2 }, new() { Name = "pad", Bits = 7 });

        byte[] data = codec.Encode(new() { ["flag"] = "0", ["data"] = "FFFF", ["pad"] = "0" });

        Assert.Equal([0x7F, 0xFF, 0x80], data);
        Assert.Equal("FFFF", Read(codec, data).Values["data"]);
        Assert.Equal("A55A", Read(codec, codec.Encode(new() { ["flag"] = "1", ["data"] = "A55A", ["pad"] = "127" })).Values["data"]);
        // 途中で切れたデータは、足りないものとして扱う。
        Assert.Throws<EndOfStreamException>(() => Read(codec, [0x7F, 0xFF]));
    }

    [Fact]
    public void Constructor_KeepsByteAlignedFormatsAsBeforeAndStillAlignsLittleEndianNumbers()
    {
        Assert.False(Codec(new() { Name = "id", Bits = 8 }, new() { Name = "data", Kind = "Hex", Bytes = 2 }).UnalignedBytes);

        var error = Assert.Throws<InvalidDataException>(() => Codec(
            new() { Name = "flag", Bits = 4 }, new() { Name = "value", Bits = 16, LittleEndian = true }, new() { Name = "pad", Bits = 4 }));
        Assert.Contains("LE", error.Message);
    }
}
