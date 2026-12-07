using System.Text;
using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageFramingTests
{
    private static MessageField Padding(int bytes) =>
        new() { Name = "align", Kind = "Padding", AlignmentBytes = bytes };

    private static MessageFormat Message(params MessageField[] fields) =>
        new() { Name = "message", Fields = [..fields] };

    private static MessageField Terminated(string delimiter, long min = 0, long max = 10, string kind = "Hex") =>
        new() { Name = "data", Kind = kind, TerminatorHex = delimiter, MinBytes = min, MaxBytes = max };

    [Theory]
    [InlineData(1, 8, "AB7F")]
    [InlineData(2, 8, "AB007F")]
    [InlineData(4, 24, "0000AB007F")]
    [InlineData(3, 24, "0000AB7F")]
    [InlineData(3, 3, "A000007F")]
    public void Padding_FillsToTheFrameBoundary(int align, int headerBits, string expected)
    {
        var format = Message(new() { Name = "header", Bits = headerBits }, Padding(align), new() { Name = "tail" });
        var codec = new MessageCodec(format);
        var fields = new Dictionary<string, string> { ["header"] = headerBits == 3 ? "5" : "171", ["tail"] = "127" };
        byte[] bytes = codec.Encode(fields);
        Assert.Equal(expected, Convert.ToHexString(bytes));
        Assert.True(codec.IsAutomatic("align"));
        Assert.Equal(fields, codec.Read(new MemoryStream(bytes), datagram: true).Values);
    }

    [Theory]
    [InlineData(1, "0329801234")]
    [InlineData(2, "032980001234")]
    public void Padding_AlignsAfterAThreeBitVariableRepeat(int alignment, string expected)
    {
        var format = Message(new() { Name = "count" },
            new() { Name = "samples", Kind = "Repeat", CountFrom = "count", MaxCount = 3, Bits = 3 },
            Padding(alignment), new() { Name = "tail", Bits = 16 });
        var codec = new MessageCodec(new FormatSchema([format]).Expand(format).Format);
        var values = new Dictionary<string, string>
        {
            ["count"] = "3", ["samples[0]"] = "1", ["samples[1]"] = "2", ["samples[2]"] = "3", ["tail"] = "4660"
        };

        byte[] data = codec.Encode(values);
        Assert.Equal(expected, Convert.ToHexString(data));
        Assert.Equal(values, codec.Read(new MemoryStream(data), datagram: true).Values);
    }

    [Fact]
    public void Padding_IsCountedByTheSizeFieldAndMustBeZero()
    {
        var format = Message(new() { Name = "size", Role = "Size", SizeUnit = 2 },
            new() { Name = "length" },
            new() { Name = "data", Kind = "Hex", LengthFrom = "length", MinBytes = 1, MaxBytes = 3 },
            Padding(4));
        var codec = new MessageCodec(ProtocolDocument.Resolve([format]).Single());
        byte[] bytes = codec.Encode(new() { ["data"] = "AB" });
        Assert.Equal("0201AB00", Convert.ToHexString(bytes));
        Assert.Equal("2", codec.Read(new MemoryStream(bytes)).Values["size"]);
        bytes[^1] = 1;
        Assert.Throws<InvalidDataException>(() => codec.Read(new MemoryStream(bytes)));
        Assert.Throws<InvalidDataException>(() => codec.Encode(new() { ["data"] = "" }));
        Assert.Throws<InvalidDataException>(() => codec.Read(new MemoryStream([0, 0, 0, 0])));
    }

    [Fact]
    public void TerminatedText_UsesUtf8BytesAndDoesNotConsumeNextFrame()
    {
        var codec = new MessageCodec(Message(Terminated("00", min: 3, max: 3, kind: "Text"),
            new() { Name = "tag" }));
        byte[] bytes = codec.Encode(new() { ["data"] = "あ", ["tag"] = "127" });
        Assert.Equal("E38182007F", Convert.ToHexString(bytes));
        using var stream = new MemoryStream([..bytes, ..bytes]);
        Assert.Equal("あ", codec.Read(stream).Values["data"]);
        Assert.Equal(bytes.Length, stream.Position);
        Assert.Equal("127", codec.Read(stream).Values["tag"]);
        Assert.Null(codec.Read(stream));
        Assert.Throws<InvalidDataException>(() => codec.Encode(new() { ["data"] = "abcx", ["tag"] = "1" }));
        Assert.Throws<InvalidDataException>(() => codec.Read(new MemoryStream([0, 1])));
    }

    [Fact]
    public void TerminatedHex_RejectsEmbeddedAndEarlierOverlappingTerminator()
    {
        var codec = new MessageCodec(Message(Terminated("ABAB")));
        Assert.Throws<InvalidDataException>(() => codec.Encode(new() { ["data"] = "00ABAB01" }));
        Assert.Throws<InvalidDataException>(() => codec.Encode(new() { ["data"] = "00AB" }));
        Assert.Equal("ABAB", Convert.ToHexString(codec.Encode(new() { ["data"] = "" })));
        Assert.Equal("00AA", codec.Read(new MemoryStream([0, 0xAA, 0xAB, 0xAB]), datagram: true).Values["data"]);
        Assert.Throws<EndOfStreamException>(() => codec.Read(new MemoryStream([0, 0xAB])));
    }

    [Fact]
    public void TerminatedData_CanBeginMidByteAndPreviewIncludesDelimiterAndPadding()
    {
        var format = Message(new() { Name = "kind", Bits = 3 }, Terminated("00"), Padding(2),
            new() { Name = "tag" });
        var sample = FormatSample.Build(format, ["5", "FF", null, "127"]);
        Assert.Equal("BFE000007F", Convert.ToHexString(sample.Bytes));
        Assert.Equal([3, 16, 13, 8], sample.Fields.Select(field => field.Width));
        Assert.True(sample.Fields[2].Automatic);
    }

    [Fact]
    public void ProtocolJson8_RoundTripsBoundsPaddingAndTerminator()
    {
        var definitions = new[] { Message(new() { Name = "length" },
            new() { Name = "hex", Kind = "Hex", LengthFrom = "length", MinBytes = 1, MaxBytes = 255 },
            Terminated("ffff", max: 0), Padding(4)) };
        string json = ProtocolDocument.Write(definitions);
        Assert.Contains("\"version\": 8", json);
        Assert.Contains("\"alignmentBytes\": 4", json);
        Assert.Contains("\"terminatorHex\": \"FFFF\"", json);
        var reloaded = ProtocolDocument.Parse(Encoding.UTF8.GetBytes(json));
        Assert.Equal(json, ProtocolDocument.Write(reloaded));
        Assert.Throws<InvalidDataException>(() => ProtocolDocument.Parse(Encoding.UTF8.GetBytes(
            json.Replace("\"version\": 8", "\"version\": 7"))));
        Assert.Throws<InvalidDataException>(() => ProtocolDocument.Parse(Encoding.UTF8.GetBytes(
            System.Text.RegularExpressions.Regex.Replace(json, """,\s*"minBytes": 1""", ""))));
    }
}
