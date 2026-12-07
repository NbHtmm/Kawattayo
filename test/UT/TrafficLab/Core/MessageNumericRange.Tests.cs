using System.Text;
using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageNumericRangeTests
{
    private static MessageFormat Format(params MessageField[] fields) => new() { Name = "test", Fields = [.. fields] };

    private static MessageCodec Codec(MessageFormat format) =>
        new(new FormatSchema([format]).Expand(format).Format);

    [Fact]
    public void UIntRange_ValidatesBothDirectionsAndWideHex()
    {
        const string min = "0x8000000000000000000000000";
        const string max = "0x8000000000000000000000001";
        var format = Format(new() { Name = "id", Bits = 100, MinValue = min, MaxValue = max },
            new() { Name = "reserved", Bits = 4 });
        var codec = Codec(format);
        byte[] data = codec.Encode(new() { ["id"] = max, ["reserved"] = "0" });
        Assert.Equal(13, data.Length);
        Assert.Equal(MessageCodec.Integer(format.Fields[0], max).ToString(),
            codec.Read(new MemoryStream(data), datagram: true).Values["id"]);
        Assert.Throws<InvalidDataException>(() => codec.Encode(new() { ["id"] = "0", ["reserved"] = "0" }));
        data[0] = 0;
        Assert.Throws<InvalidDataException>(() => codec.Read(new MemoryStream(data), datagram: true));
    }

    [Fact]
    public void ReferencedLength_OwnsBoundsInV9AndGovernsWireSize()
    {
        var format = Format(new() { Name = "length", MinValue = "2", MaxValue = "0x03" },
            new() { Name = "payload", Kind = "Hex", LengthFrom = "length" });
        string json = ProtocolDocument.Write([format]);
        Assert.Contains("\"version\": 9", json);
        Assert.DoesNotContain("maxBytes", json);
        Assert.DoesNotContain("minBytes", json);
        var loaded = ProtocolDocument.Parse(Encoding.UTF8.GetBytes(json)).Single();
        var codec = Codec(loaded);
        Assert.Equal(new byte[] { 2, 0xAA, 0xBB }, codec.Encode(new() { ["payload"] = "AABB" }));
        Assert.Equal("AABBCC", codec.Read(new MemoryStream([3, 0xAA, 0xBB, 0xCC])).Values["payload"]);
        Assert.Throws<InvalidDataException>(() => codec.Encode(new() { ["payload"] = "AA" }));
        Assert.Throws<InvalidDataException>(() => codec.Encode(new() { ["payload"] = "AABBCCDD" }));
        Assert.Throws<InvalidDataException>(() => codec.Read(new MemoryStream([1, 0xAA])));
        format.Fields[0].MinValue = null;
        Assert.Contains("必須", Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([format])).Message);
    }

    [Fact]
    public void V9Export_PreservesLegacyBoundsInMixedLibrary()
    {
        var prior = Format(new() { Name = "length" },
            new() { Name = "payload", Kind = "Hex", LengthFrom = "length", MinBytes = 1, MaxBytes = 7 });
        var next = Format(new MessageField { Name = "kind", MinValue = "1", MaxValue = "2" });
        next.Name = "next";
        var loaded = ProtocolDocument.Parse(Encoding.UTF8.GetBytes(ProtocolDocument.Write([prior, next])));
        Assert.Equal("1", loaded[0].Fields[0].MinValue);
        Assert.Equal("7", loaded[0].Fields[0].MaxValue);
        Assert.Null(loaded[0].Fields[1].MaxBytes);
    }

    [Fact]
    public void Layout_OnlyReachableSelectorAndCountCanAffectAlignment()
    {
        var format = Format(new() { Name = "selector", MinValue = "1", MaxValue = "1" },
            new() { Name = "a", Bits = 3, WhenField = "selector", WhenEquals = "1" },
            new() { Name = "count", Bits = 2, MinValue = "1", MaxValue = "1" },
            new() { Name = "items", Kind = "Repeat", CountFrom = "count", MaxCount = 3, Bits = 3 });
        var codec = Codec(format);
        Assert.Equal(new byte[] { 1, 0b10101011 }, codec.Encode(new()
            { ["selector"] = "1", ["a"] = "5", ["count"] = "1", ["items[0]"] = "3" }));
    }
}