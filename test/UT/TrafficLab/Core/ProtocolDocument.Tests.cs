using System.Text;
using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class ProtocolDocumentTests
{
    private static List<MessageFormat> Definitions() =>
    [
        new()
        {
            Name = "header", IsStructure = true,
            Fields =
            [
                new() { Name = "protocol", Bits = 8, Role = "ProtocolId" }, new() { Name = "id", Bits = 16, Role = "MessageId" },
                new() { Name = "size", Bits = 16, Role = "Size", SizeBody = true, SizeUnit = 2 }, new() { Name = "pad", Bits = 8 }
            ]
        },
        new()
        {
            Name = "status",
            Fields =
            [
                new() { Name = "h", Kind = "Struct", Structure = "header", Values = new() { ["protocol"] = "1", ["id"] = "0x0102" } },
                new() { Name = "value", Bits = 16 }
            ]
        }
    ];

    [Fact]
    public void Write_KeepsRolesSizeSettingsAndPerMessageValuesAcrossARoundTrip()
    {
        string json = ProtocolDocument.Write(Definitions());

        Assert.Contains("\"version\": 5", json);
        Assert.Contains("\"role\": \"messageId\"", json);
        Assert.Contains("\"sizeScope\": \"body\"", json);
        Assert.Contains("\"sizeUnit\": 2", json);
        var loaded = ProtocolDocument.Parse(Encoding.UTF8.GetBytes(json));
        var header = loaded.Single(item => item.Name == "header");
        var status = loaded.Single(item => item.Name == "status");
        Assert.Equal(["ProtocolId", "MessageId", "Size", null], header.Fields.Select(field => field.Role));
        Assert.Equal((true, 2), (header.Fields[2].SizeBody, header.Fields[2].SizeUnit));
        Assert.Equal((false, 0), (header.Fields[1].SizeBody, header.Fields[1].SizeUnit));
        Assert.Equal(new Dictionary<string, string> { ["protocol"] = "1", ["id"] = "0x0102" }, status.Fields[0].Values);
        Assert.Null(status.Fields[1].Values);
        // 読み直した定義で、メッセージごとの値とサイズが効く。
        var leaves = ProtocolDocument.Resolve(loaded).Single().Fields;
        Assert.Equal("0x0102", leaves.Single(leaf => leaf.Name == "h.id").Default);
        Assert.Equal((4, 2), (leaves.Single(leaf => leaf.Name == "h.size").SizeStart, leaves.Single(leaf => leaf.Name == "h.size").SizeUnit));
    }

    [Fact]
    public void Write_KeepsTheOlderVersionWhenNoNewSettingIsUsed()
    {
        var definitions = new List<MessageFormat> { new() { Name = "plain", Fields = [new() { Name = "x", Bits = 8, Default = "1" }] } };

        Assert.Contains("\"version\": 4", ProtocolDocument.Write(definitions));
    }

    [Theory]
    [InlineData("\"version\": 4", "\"version\": 4")]
    [InlineData("\"role\": \"messageId\"", "\"role\": \"other\"")]
    [InlineData("\"sizeUnit\": 2", "\"sizeUnit\": 3")]
    [InlineData("\"sizeScope\": \"body\"", "\"sizeScope\": \"rest\"")]
    public void Parse_RejectsNewSettingsInOldVersionsAndUnknownValues(string from, string to)
    {
        string json = ProtocolDocument.Write(Definitions()).Replace("\"version\": 5", "\"version\": 4").Replace(from, to);
        // 版だけを確かめる行以外は、版を 5 に戻して値の誤りだけを確かめる。
        if (from != to)
        {
            json = json.Replace("\"version\": 4", "\"version\": 5");
        }

        Assert.Throws<InvalidDataException>(() => ProtocolDocument.Parse(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void Write_UsesVersion7ForVariableBoundsAndVersion6ForFixedUnalignedBytes()
    {
        List<MessageFormat> packed =
        [
            new()
            {
                Name = "note",
                Fields = [new() { Name = "len", Bits = 4 }, new() { Name = "text", Kind = "Text", LengthFrom = "len" }, new() { Name = "pad", Bits = 4 }]
            }
        ];

        string json = ProtocolDocument.Write(packed);

        Assert.Contains("\"version\": 7", json);
        Assert.Contains("\"maxBytes\": 15", json);
        Assert.Equal((long?)15, ProtocolDocument.Parse(Encoding.UTF8.GetBytes(json)).Single().Fields[1].MaxBytes);

        packed[0].Fields[1].LengthFrom = null;
        packed[0].Fields[1].Bytes = 1;
        string fixedJson = ProtocolDocument.Write(packed);
        Assert.Contains("\"version\": 6", fixedJson);
        // 古い版として書かれた同じ並びは、読み手によって解釈が変わらないように受け付けない。
        var error = Assert.Throws<InvalidDataException>(() =>
            ProtocolDocument.Parse(Encoding.UTF8.GetBytes(fixedJson.Replace("\"version\": 6", "\"version\": 4"))));
        Assert.Contains("version: 6", error.Message);
        packed[0].Fields[0].Bits = 8;
        packed[0].Fields[2].Bits = 8;
        Assert.DoesNotContain("\"version\": 6", ProtocolDocument.Write(packed));
    }

    [Fact]
    public void Parse_RequiresMaximumForNewVariableFieldsAndMigratesLegacyDocuments()
    {
        const string legacy = """
            {"format":"trafficlab-protocol","version":6,"messages":[{"name":"m","fields":[
              {"name":"n","kind":"uint","bits":8},{"name":"bytes","kind":"hex","lengthFrom":"n"}]}]}
            """;
        var parsed = ProtocolDocument.Parse(Encoding.UTF8.GetBytes(legacy));
        Assert.Equal((long?)255, parsed.Single().Fields[1].MaxBytes);
        string v7 = legacy.Replace("\"version\":6", "\"version\":7");
        Assert.Contains("maxBytes", Assert.Throws<InvalidDataException>(() =>
            ProtocolDocument.Parse(Encoding.UTF8.GetBytes(v7))).Message);

        string text = v7.Replace("\"lengthFrom\":\"n\"", "\"lengthFrom\":\"n\",\"maxBytes\":256");
        Assert.Contains("8 ビット", Assert.Throws<InvalidDataException>(() =>
            ProtocolDocument.Parse(Encoding.UTF8.GetBytes(text))).Message);
        text = text.Replace("\"maxBytes\":256", "\"maxBytes\":9");
        Assert.Equal((long?)9, ProtocolDocument.Parse(Encoding.UTF8.GetBytes(text)).Single().Fields[1].MaxBytes);
    }
}
