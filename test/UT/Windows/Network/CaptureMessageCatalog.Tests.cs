using TrafficLab;
using Xunit;

namespace ShareFileWatch;

public sealed class CaptureMessageCatalogTests
{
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
