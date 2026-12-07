using System.Text;
using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageIdentificationTests
{
    [Fact]
    public void FieldMarks_RoundTripAndKeepLegacyTransportFilterWithoutAnUnrestrictedFallback()
    {
        var definition = new MessageFormat { Name = "message",
            Fields = [new() { Name = "id", Identify = true, Default = "0x12" }, new() { Name = "sequence" }] };
        var json = ProtocolDocument.Write([definition]);
        Assert.Contains("\"version\": 11", json);
        var restored = ProtocolDocument.Parse(Encoding.UTF8.GetBytes(json));
        var expanded = ProtocolDocument.Resolve(restored).ToDictionary(item => item.Name, StringComparer.Ordinal);
        var legacy = new CaptureMessageRule("message", "UDP", 7000, null, [new CaptureFieldMatch("id", "0x99")]);
        var effective = CaptureMessageCatalog.IdentificationRules(expanded, [legacy]).Single();
        Assert.Equal(7000, effective.Port);
        Assert.Equal("UDP", effective.Protocol);
        var condition = Assert.Single(effective.Fields);
        Assert.Equal(new CaptureFieldMatch("id", "0x12"), condition);
        Assert.False(restored.Single().Fields[1].Identify);
    }

    [Fact]
    public void DynamicLengthCannotBeUsedAsAFixedIdentifier()
    {
        var definition = new MessageFormat
        {
            Name = "message",
            Fields = [new() { Name = "length", Identify = true, Default = "1" },
                new() { Name = "data", Kind = "Hex", LengthFrom = "length" }]
        };
        Assert.Contains("可変長", Assert.Throws<InvalidDataException>(() => ProtocolDocument.Write([definition])).Message);
    }
}