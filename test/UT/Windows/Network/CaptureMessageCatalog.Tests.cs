using TrafficLab;
using Xunit;

namespace ShareFileWatch;

public sealed class CaptureMessageCatalogTests
{
    [Fact]
    public void Match_UsesMarkedHeaderFieldsAcrossChangingSequenceAndLittleEndianId()
    {
        var folder = Directory.CreateTempSubdirectory("kawattayo-traffic-header-");
        try
        {
            var header = new MessageFormat
            {
                Name = "common", IsStructure = true, Fields =
                [
                    new() { Name = "version", Bits = 3 },
                    new() { Name = "sequence", Bits = 5, Names = new("通番", "Sequence", "Sequence", null) },
                    new() { Name = "id", Bits = 16, LittleEndian = true }
                ]
            };
            var message = new MessageFormat
            {
                Name = "status", Fields =
                [
                    new() { Name = "header", Kind = "Struct", Structure = "common", IsHeader = true },
                    new() { Name = "body", Bits = 8 }
                ]
            };
            string definition = ProtocolDocument.Write([header, message]);
            using var document = System.Text.Json.JsonDocument.Parse(definition);
            Assert.Equal(3, document.RootElement.GetProperty("version").GetInt32());
            var parsed = ProtocolDocument.Parse(System.Text.Encoding.UTF8.GetBytes(definition));
            var expanded = Assert.Single(ProtocolDocument.Resolve(parsed));
            Assert.All(expanded.Fields.Take(3), field => Assert.True(field.IsHeader));
            Assert.False(expanded.Fields[3].IsHeader);
            Assert.Throws<InvalidDataException>(() => CaptureMessageCatalog.Write([header, message],
                [new("status", "UDP", null, null, [new("body", "1")])]));
            Assert.Throws<InvalidDataException>(() => CaptureMessageCatalog.Write([header, message],
                [new("status", "UDP", null, null, [new("header.version", "8")])]));

            File.WriteAllBytes(Path.Combine(folder.FullName, "header.tlcapture.json"),
                CaptureMessageCatalog.Write(parsed, [new("status", "UDP", null, null,
                    [new("header.version", "5"), new("header.id", "0x1234")])]));
            var catalog = CaptureMessageCatalog.Load(folder.FullName);
            Assert.Empty(catalog.Warnings);
            foreach (byte first in new byte[] { 0xA1, 0xBF })
            {
                var match = catalog.Match("UDP", 1000, 2000, [first, 0x34, 0x12, 0xF0], out bool ambiguous);
                Assert.False(ambiguous);
                Assert.NotNull(match);
                Assert.Equal("status", match.Name);
                Assert.Equal((first & 31).ToString(), match.Values[1].Value);
                Assert.Equal("header.sequence", match.Values[1].Field);
                Assert.Equal("通番", match.Values[1].JapaneseName);
                Assert.Null(match.Values[0].JapaneseName);
            }
            Assert.Null(catalog.Match("UDP", 1000, 2000, [0xA1, 0x35, 0x12, 0xF0], out _));
            Assert.Null(catalog.Match("UDP", 1000, 2000, [0xA1, 0x34, 0x12], out _));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void Match_UsesEnglishNameWhenJapaneseNameIsBlank()
    {
        var folder = Directory.CreateTempSubdirectory("kawattayo-traffic-name-");
        try
        {
            var message = new MessageFormat
            {
                Name = "ack",
                Names = new(" ", "Acknowledge", null, null),
                Fields = [new MessageField { Name = "code", Bits = 8 }]
            };
            File.WriteAllBytes(Path.Combine(folder.FullName, "ack.tlcapture.json"),
                CaptureMessageCatalog.Write([message], [new("ack", "UDP", 9100, "01")]));
            var catalog = CaptureMessageCatalog.Load(folder.FullName);
            Assert.Empty(catalog.Warnings);
            Assert.Equal("Acknowledge", catalog.Match("UDP", 9100, 9500, [1], out _)?.Name);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Match_RequiresEndpointAndCompleteFrame()
    {
        var folder = Directory.CreateTempSubdirectory("kawattayo-traffic-rules-");
        try
        {
            var message = new MessageFormat
            {
                Name = "event",
                Names = new("受信通知", "Receive Event", "ReceiveEvent", null),
                Fields = [new MessageField { Name = "kind", Bits = 8 },
                    new MessageField { Name = "value", Kind = "Hex", Bytes = 520 }]
            };
            byte[] data = new byte[521];
            data[0] = 0xA1;
            data[^1] = 0x2B;
            File.WriteAllBytes(Path.Combine(folder.FullName, "device.tlcapture.json"),
                CaptureMessageCatalog.Write([message], [new("event", "UDP", 9100, "A1")]));
            var catalog = CaptureMessageCatalog.Load(folder.FullName);
            Assert.Empty(catalog.Warnings);
            var match = catalog.Match("UDP", 50100, 9100, data, out bool ambiguous);
            Assert.False(ambiguous);
            Assert.NotNull(match);
            Assert.Equal("受信通知", match.Name);
            Assert.Equal(new CaptureMessageValue("kind", "161"), match.Values[0]);
            Assert.EndsWith("2B", match.Values[1].Value);
            Assert.Null(catalog.Match("TCP", 50100, 9100, data, out _));
            Assert.Null(catalog.Match("UDP", 50100, 9200, data, out _));
            Assert.Null(catalog.Match("UDP", 50100, 9100, data[..^1], out _));
            Assert.Null(catalog.Match("UDP", 50100, 9100, [.. data, 0x00], out _));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void Match_SkipsInvalidFilesAndReportsAmbiguousRules()
    {
        var folder = Directory.CreateTempSubdirectory("kawattayo-traffic-rules-");
        try
        {
            var a = new MessageFormat { Name = "first", Fields = [new MessageField { Name = "code", Bits = 8 }] };
            var b = new MessageFormat { Name = "second", Fields = [new MessageField { Name = "value", Bits = 8 }] };
            File.WriteAllText(Path.Combine(folder.FullName, "broken.tlcapture.json"), "{}");
            File.WriteAllBytes(Path.Combine(folder.FullName, "shared.tlcapture.json"),
                CaptureMessageCatalog.Write([a, b], [new("first", null, 9100, ""), new("second", "TCP", null, "A1")]));
            var catalog = CaptureMessageCatalog.Load(folder.FullName);
            Assert.Single(catalog.Warnings);
            Assert.Null(catalog.Match("TCP", 9100, 50100, [0xA1], out bool ambiguous));
            Assert.True(ambiguous);
            Assert.Equal("first", catalog.Match("UDP", 9100, 50100, [0xA1], out _)?.Name);
            Assert.Throws<InvalidDataException>(() => CaptureMessageCatalog.Write([a], [new("first", "TCP", null, "")]));
        }
        finally { folder.Delete(recursive: true); }
    }
}
