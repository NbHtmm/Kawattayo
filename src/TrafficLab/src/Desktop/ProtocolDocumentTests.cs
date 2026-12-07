using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TrafficLab;

internal static class ProtocolDocumentTests
{
    internal static List<MessageFormat> Sample()
    {
        using var stream = typeof(ProtocolDocumentTests).Assembly.GetManifestResourceStream("TrafficLab.ProtocolExample.json")
            ?? throw new InvalidOperationException("Missing protocol sample.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return ProtocolDocument.Parse(copy.ToArray());
    }

    internal static void Run()
    {
        var sample = Sample();
        string json = ProtocolDocument.Write(sample);
        var restored = ProtocolDocument.Parse(Format.Utf8.GetBytes(json));
        Expect(json == ProtocolDocument.Write(restored), "stable import and export");
        var codec = new MessageCodec(ProtocolDocument.Resolve(restored).Single());
        var first = new Dictionary<string, string> {
            ["kind"] = "0x01", ["text.time.hour"] = "1", ["text.time.minute"] = "0",
            ["text.time.second"] = "0", ["text.time.reserved"] = "0", ["text.label"] = "あ"
        };
        var second = new Dictionary<string, string> {
            ["kind"] = "2", ["wide.identifier"] = "633825300114114700748351602689", ["wide.reserved"] = "0"
        };
        var a = codec.Encode(first);
        var b = codec.Encode(second);
        Expect(Convert.ToHexString(a) == "0108000003E38182", "nested variable branch");
        Expect(Convert.ToHexString(b) == "0280000000000000000000000010", "100-bit branch");
        using var stream = new MemoryStream([..a, ..b, 0xFF]);
        Expect(codec.Read(stream).Values["text.label"] == "あ", "first frame");
        var wide = codec.Read(stream).Values;
        Expect(!wide.ContainsKey("text.size") && wide["wide.identifier"] == second["wide.identifier"], "inactive fields omitted");
        Expect(codec.Read(stream).Values.Count == 1 && codec.Read(stream) == null, "unmatched selector and EOF");
        Reject(json.Replace("\"version\": 1", "\"version\": 999", StringComparison.Ordinal));
        Reject(json.Replace("\"version\": 1", "\"version\": 1, \"version\": 1", StringComparison.Ordinal));
        Reject(json.Replace("\"version\": 1", "\"version\": 1, \"unexpected\": true", StringComparison.Ordinal));
        Reject(json.Replace("\"bits\": 100", "\"bits\": 99", StringComparison.Ordinal));
        Reject(json.Replace("\"field\": \"kind\"", "\"field\": \"missing\"", StringComparison.Ordinal));
        Reject(json.Replace("\"type\": \"packedClock\"", "\"type\": \"textReport\"", StringComparison.Ordinal));
    }

    internal static void RunEditor()
    {
        using var editor = new FormatDesigner(false);
        var sample = Sample();
        sample.First(item => !item.IsStructure).Fields[0].IsHeader = true;
        editor.LoadFormats(sample);
        Expect(ProtocolDocument.Write(editor.Snapshot()) == ProtocolDocument.Write(sample), "editor round trip with header");

        var layoutOptions = new List<MessageFormat> { new() { Name = "layout", Fields = [
            new() { Name = "tag" },
            new() { Name = "align", Kind = "Padding", AlignmentBytes = 2 },
            new() { Name = "text", Kind = "Text", TerminatorHex = "00", MinBytes = 1, MaxBytes = 6 },
            new() { Name = "length" },
            new() { Name = "data", Kind = "Hex", LengthFrom = "length", MinBytes = 1, MaxBytes = 8 }
        ] } };
        editor.LoadFormats(layoutOptions);
        Expect(ProtocolDocument.Write(editor.Snapshot()) == ProtocolDocument.Write(layoutOptions),
            "editor round trip retains padding, terminator and byte constraints");

        var enumTable = new MessageFormat { Name = "mode", IsStructure = true, IsEnum = true,
            Fields = [new() { Name = "on", Default = "1" }] };
        var enumMessage = new MessageFormat { Name = "command", Fields = [
            new() { Name = "mode", EnumType = "mode", Default = "on" }
        ] };
        var enumDefinitions = new List<MessageFormat> { enumTable, enumMessage };
        editor.LoadFormats(enumDefinitions);
        Expect(ProtocolDocument.Write(editor.Snapshot()) == ProtocolDocument.Write(enumDefinitions),
            "editor round trip retains the enum table, its field reference and symbolic default");
    }

    private static void Reject(string json)
    {
        try { ProtocolDocument.Parse(Format.Utf8.GetBytes(json)); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException) { return; }
        throw new InvalidOperationException("Invalid protocol document was accepted.");
    }

    private static void Expect(bool success, string note)
    {
        if (!success) throw new InvalidOperationException("Protocol document: " + note);
    }
}
