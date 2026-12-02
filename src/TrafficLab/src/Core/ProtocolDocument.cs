using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace TrafficLab;

// The portable document contains definitions only, not node settings or sequence rules.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class ProtocolDocument
{
    internal const int CurrentVersion = 3, MaxFileBytes = 512 * 1024;
    private static readonly ProtocolDocumentJsonContext Context = new(new JsonSerializerOptions {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, MaxDepth = 20,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    });

    [JsonRequired] public string Format { get; set; } = "trafficlab-protocol";
    [JsonRequired] public int Version { get; set; } = CurrentVersion;
    [JsonRequired] public List<ProtocolType> Messages { get; set; }
    public List<ProtocolType> Types { get; set; }

    internal static List<MessageFormat> Load(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length > MaxFileBytes) throw new InvalidDataException("定義ファイルは最大 512 KB です。");
        byte[] bytes = new byte[checked((int)input.Length)];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("定義ファイルが読込中に変更されました。");
        return Parse(bytes);
    }

    internal static List<MessageFormat> Parse(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > MaxFileBytes) throw new InvalidDataException("定義ファイルは最大 512 KB です。");
        if (bytes.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) bytes = bytes[3..];
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 20 });
        RejectDuplicateKeys(json.RootElement, "$");
        var document = json.RootElement.Deserialize(Context.ProtocolDocument)
            ?? throw new InvalidDataException("定義ファイルが空です。");
        if (document.Format != "trafficlab-protocol" || document.Version is not (1 or 2 or CurrentVersion))
            throw new InvalidDataException("定義ファイルの識別子、またはバージョンが未対応です。");
        if (document.Messages is not { Count: >= 1 } || document.Messages.Count + (document.Types?.Count ?? 0) > 24)
            throw new InvalidDataException("メッセージが1件以上必要です。共通型との合計は最大24件です。");
        var definitions = (document.Types ?? []).Select(t => ReadType(t, true))
            .Concat(document.Messages.Select(t => ReadType(t, false))).ToList();
        if (document.Version == 1 && HasNames(definitions))
            throw new InvalidDataException("和名・英名・コード名・説明付きの定義は version: 2 を指定してください。");
        if (document.Version < 3 && HasHeaders(definitions))
            throw new InvalidDataException("ヘッダ付きの定義は version: 3 を指定してください。");
        Resolve(definitions);
        return definitions;
    }

    internal static string Write(IReadOnlyList<MessageFormat> definitions)
    {
        Resolve(definitions);
        ProtocolType ConvertType(MessageFormat format) => new() {
            Name = format.Name, Names = format.Names, Fields = format.Fields.Select(f => new ProtocolField {
                Name = f.Name, Names = f.Names, Kind = f.Kind.ToLowerInvariant(), Bits = f.Kind == "UInt" ? f.Bits : null,
                ByteOrder = f.Kind == "UInt" && f.LittleEndian ? "little" : null,
                Bytes = f.Bytes > 0 ? f.Bytes : null,
                IsHeader = f.IsHeader,
                LengthFrom = string.IsNullOrEmpty(f.LengthFrom) ? null : f.LengthFrom,
                Type = f.Kind == "Struct" ? f.Structure : null,
                When = string.IsNullOrEmpty(f.WhenField) ? null : new ProtocolCondition { Field = f.WhenField, EqualsValue = f.WhenEquals }
            }).ToList()
        };
        var document = new ProtocolDocument {
            Version = ExportVersion(definitions),
            Types = definitions.Any(f => f.IsStructure) ? definitions.Where(f => f.IsStructure).Select(ConvertType).ToList() : null,
            Messages = definitions.Where(f => !f.IsStructure).Select(ConvertType).ToList()
        };
        string json = JsonSerializer.Serialize(document, Context.ProtocolDocument) + "\n";
        if (TrafficLab.Format.Utf8.GetByteCount(json) > MaxFileBytes)
            throw new InvalidDataException("定義ファイルは最大 512 KB です。");
        return json;
    }

    internal static MessageFormat[] Resolve(IReadOnlyList<MessageFormat> definitions)
    {
        if (definitions.Count is < 1 or > 24)
            throw new InvalidDataException("メッセージと共通型の合計は 1～24 件です。");
        var schema = new FormatSchema(definitions);
        var messages = new List<MessageFormat>();
        foreach (var item in definitions)
        {
            var expanded = schema.Expand(item).Format;
            if (item.IsStructure) continue;
            _ = new MessageCodec(expanded);
            messages.Add(expanded);
        }
        if (messages.Count == 0) throw new InvalidDataException("メッセージ形式が1件以上必要です。");
        return messages.ToArray();
    }

    private static int ExportVersion(IReadOnlyList<MessageFormat> items)
    {
        if (HasHeaders(items)) return CurrentVersion;
        return HasNames(items) ? 2 : 1;
    }

    private static bool HasHeaders(IReadOnlyList<MessageFormat> items) =>
        items.Any(item => item.Fields.Any(field => field.IsHeader));

    private static bool HasNames(IReadOnlyList<MessageFormat> items) =>
        items.Any(item => item.Names != null || item.Fields.Any(field => field.Names != null));

    private static MessageFormat ReadType(ProtocolType type, bool isStructure)
    {
        if (type?.Fields is not { Count: >= 1 and <= 48 })
            throw new InvalidDataException("各定義のフィールドは 1～48 件必要です。");
        var result = new MessageFormat { Name = type.Name, Names = type.Names, IsStructure = isStructure };
        foreach (var field in type.Fields)
        {
            bool invalid = field?.Kind switch {
                "uint" => field.Bits == null || field.ByteOrder is not (null or "big" or "little") ||
                    field.Bytes != null || field.LengthFrom != null || field.Type != null,
                "hex" or "text" => field.Bits != null || field.ByteOrder != null || field.Type != null ||
                    (field.Bytes.HasValue == (field.LengthFrom != null)) ||
                    (field.LengthFrom != null && string.IsNullOrWhiteSpace(field.LengthFrom)),
                "struct" => field.Bits != null || field.ByteOrder != null || field.Bytes != null ||
                    field.LengthFrom != null || string.IsNullOrEmpty(field.Type),
                _ => true
            };
            if (invalid || (field.When != null && (string.IsNullOrWhiteSpace(field.When.Field) ||
                string.IsNullOrWhiteSpace(field.When.EqualsValue))))
                throw new InvalidDataException($"「{type.Name}.{field?.Name}」の型、長さ、または条件を確認してください。");
            result.Fields.Add(new MessageField {
                Name = field.Name, Names = field.Names, IsHeader = field.IsHeader,
                Kind = field.Kind switch { "uint" => "UInt", "hex" => "Hex", "text" => "Text", _ => "Struct" },
                Bits = field.Bits ?? 8, Bytes = field.Bytes ?? 0, LittleEndian = field.ByteOrder == "little",
                LengthFrom = field.LengthFrom, Structure = field.Type,
                WhenField = field.When?.Field, WhenEquals = field.When?.EqualsValue
            });
        }
        return result;
    }

    private static void RejectDuplicateKeys(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                string child = path + "." + property.Name;
                if (!seen.Add(property.Name)) throw new InvalidDataException($"JSON キーが重複しています: {child}");
                RejectDuplicateKeys(property.Value, child);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (var value in element.EnumerateArray())
                RejectDuplicateKeys(value, path + "[" + i++ + "]");
        }
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class ProtocolType
{
    [JsonRequired] public string Name { get; set; }
    public ProtocolNames Names { get; set; }
    [JsonRequired] public List<ProtocolField> Fields { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class ProtocolField
{
    [JsonRequired] public string Name { get; set; }
    public ProtocolNames Names { get; set; }
    [JsonRequired] public string Kind { get; set; }
    public int? Bits { get; set; }
    public string ByteOrder { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool IsHeader { get; set; }
    public int? Bytes { get; set; }
    public string LengthFrom { get; set; }
    public string Type { get; set; }
    public ProtocolCondition When { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class ProtocolCondition
{
    [JsonRequired] public string Field { get; set; }
    [JsonRequired, JsonPropertyName("equals")] public string EqualsValue { get; set; }
}

[JsonSerializable(typeof(ProtocolDocument))]
internal sealed partial class ProtocolDocumentJsonContext : JsonSerializerContext { }
