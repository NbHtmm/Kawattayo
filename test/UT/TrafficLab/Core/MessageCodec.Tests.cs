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
    public void Encode_IgnoresAValueGivenForTheSizeAndRejectsOneThatDoesNotFit()
    {
        var codec = Codec(Size("size", 2), new() { Name = "pad", Bits = 6 }, new() { Name = "data", Kind = "Hex", Bytes = 4 });

        // 5 バイトは 2 ビットに入らない。
        Assert.Throws<InvalidDataException>(() => codec.Encode(new() { ["pad"] = "0", ["data"] = "00000000" }));
        var small = Codec(Size("size", 8), new() { Name = "x", Bits = 8 });
        Assert.Equal([2, 9], small.Encode(new() { ["size"] = "200", ["x"] = "9" }));
        // 送信値として指定することはできない（照合では指定できる）。
        Assert.Throws<InvalidDataException>(() => small.Normalize(new() { ["size"] = "2" }));
        small.Normalize(new() { ["size"] = "0x02" }, allowLength: true);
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
        Assert.Contains("固定部分が1～", Assert.Throws<InvalidDataException>(() => Codec(new() { Name = "a", Kind = "Hex", Bytes = Format.MaxData }, new() { Name = "b", Kind = "Hex", Bytes = 1 })).Message);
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
