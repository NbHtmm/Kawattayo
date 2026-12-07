using System;
using System.Collections.Generic;
using System.Globalization;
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
    internal const int CurrentVersion = 12, MaxFileBytes = 512 * 1024, MaxDefinitions = 24;
    private static readonly ProtocolDocumentJsonContext Context = new(new JsonSerializerOptions {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, MaxDepth = 20,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    });

    [JsonRequired] public string Format { get; set; } = "trafficlab-protocol";
    [JsonRequired] public int Version { get; set; } = CurrentVersion;
    [JsonRequired] public List<ProtocolType> Messages { get; set; }
    public List<ProtocolType> Types { get; set; }
    public List<ProtocolEnum> Enums { get; set; }

    internal static List<MessageFormat> Load(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length > MaxFileBytes) throw new InvalidDataException("定義ファイルは最大 512 KB です。");
        byte[] bytes = new byte[checked((int)input.Length)];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("定義ファイルが読込中に変更されました。");
        return Parse(bytes);
    }

    /// <summary>maxDefinitions と maxBytes は、共有のメッセージ定義だけが既定より大きな値を使う。</summary>
    internal static List<MessageFormat> Parse(ReadOnlyMemory<byte> bytes, int maxDefinitions = MaxDefinitions, int maxBytes = MaxFileBytes)
    {
        if (bytes.Length > maxBytes) throw new InvalidDataException($"定義ファイルは最大 {maxBytes / 1024} KB です。");
        if (bytes.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) bytes = bytes[3..];
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 20 });
        RejectDuplicateKeys(json.RootElement, "$");
        var document = json.RootElement.Deserialize(Context.ProtocolDocument)
            ?? throw new InvalidDataException("定義ファイルが空です。");
        if (document.Format != "trafficlab-protocol" || document.Version is < 1 or > CurrentVersion)
            throw new InvalidDataException("定義ファイルの識別子、またはバージョンが未対応です。");
        int typeCount = document.Types?.Count ?? 0, enumCount = document.Enums?.Count ?? 0;
        if (document.Version < 10 && document.Enums is not null ||
            document.Messages is null || document.Messages.Count + typeCount + enumCount > maxDefinitions ||
            document.Messages.Count == 0 && (enumCount == 0 || typeCount != 0))
            throw new InvalidDataException($"メッセージまたは列挙型が必要です。定義の合計は最大{maxDefinitions}件です。");
        var definitions = (document.Enums ?? []).Select(ReadEnum)
            .Concat((document.Types ?? []).Select(t => ReadType(t, true, document.Version)))
            .Concat(document.Messages.Select(t => ReadType(t, false, document.Version))).ToList();
        if (document.Version == 1 && HasNames(definitions))
            throw new InvalidDataException("和名・英名・コード名・説明付きの定義は version: 2 を指定してください。");
        if (document.Version < 3 && HasHeaders(definitions))
            throw new InvalidDataException("ヘッダ付きの定義は version: 3 を指定してください。");
        if (document.Version < 4 && HasRepeatsOrDefaults(definitions))
            throw new InvalidDataException("繰り返し・初期値付きの定義は version: 4 を指定してください。");
        if (document.Version < 5 && HasRolesOrValues(definitions))
            throw new InvalidDataException("役割・メッセージごとの値付きの定義は version: 5 を指定してください。");
        if (document.Version < 7 && definitions.Any(item => item.MaxWireBytes.HasValue))
            throw new InvalidDataException("最大メッセージサイズを指定する定義は version: 7 を指定してください。");
        Resolve(definitions, out bool unaligned, maxDefinitions);
        if (document.Version < 6 && unaligned)
            throw new InvalidDataException("バイト境界の途中から始まるバイト列・文字列を含む定義は version: 6 を指定してください。");
        return definitions;
    }

    internal static string Write(IReadOnlyList<MessageFormat> definitions, int maxDefinitions = MaxDefinitions, int maxBytes = MaxFileBytes)
    {
        Resolve(definitions, out bool unaligned, maxDefinitions);
        int exportVersion = Math.Max(unaligned ? 6 : 1, ExportVersion(definitions));
        ProtocolType ConvertType(MessageFormat format)
        {
            // v9 では旧定義に混在する長さ参照も、参照先の数値項目にまとめて書く。
            var lengthUsers = format.Fields.Where(field => !string.IsNullOrEmpty(field.LengthFrom))
                .ToDictionary(field => field.LengthFrom, StringComparer.Ordinal);
            bool writeDefaultLengthBounds = exportVersion >= 9 && (!format.IsStructure || exportVersion < 12);
            return new ProtocolType { Name = format.Name, Names = format.Names, MaxWireBytes = format.MaxWireBytes,
                Fields = format.Fields.Select(f => new ProtocolField {
                Name = f.Name, Names = f.Names, Kind = f.Kind.ToLowerInvariant(), Bits = NumberElement(f) ? f.Bits : null,
                EnumType = f.EnumType,
                ByteOrder = NumberElement(f) && f.LittleEndian ? "little" : null,
                Bytes = f.Bytes > 0 ? f.Bytes : null,
                IsHeader = f.IsHeader, Identify = f.Identify,
                LengthFrom = string.IsNullOrEmpty(f.LengthFrom) ? null : f.LengthFrom,
                AlignmentBytes = f.AlignmentBytes,
                TerminatorHex = f.TerminatorHex is null ? null : Convert.ToHexString(FormatSchema.Terminator(f)),
                MinValue = f.MinValue ?? (exportVersion >= 9 && lengthUsers.TryGetValue(f.Name, out var lower) &&
                    (writeDefaultLengthBounds || lower.MinBytes.HasValue || lower.MaxBytes.HasValue)
                    ? (lower.MinBytes ?? 0).ToString(CultureInfo.InvariantCulture) : null),
                MaxValue = f.MaxValue ?? (exportVersion >= 9 && lengthUsers.TryGetValue(f.Name, out var upper) &&
                    (writeDefaultLengthBounds || upper.MinBytes.HasValue || upper.MaxBytes.HasValue)
                    ? (upper.MaxBytes ?? FormatSchema.LegacyMaxBytes(f)).ToString(CultureInfo.InvariantCulture) : null),
                MinBytes = (f.TerminatorHex is not null || exportVersion == 8 && !string.IsNullOrEmpty(f.LengthFrom)) ? f.MinBytes ?? 0 : null,
                MaxBytes = f.TerminatorHex is not null ? f.MaxBytes : exportVersion >= 9 || string.IsNullOrEmpty(f.LengthFrom) ? null :
                    f.MaxBytes ?? FormatSchema.LegacyMaxBytes(format.Fields.First(length => length.Name == f.LengthFrom)),
                Type = f.Kind is "Struct" or "Repeat" && !string.IsNullOrEmpty(f.Structure) ? f.Structure : null,
                Count = f.Kind == "Repeat" && f.Count > 0 ? f.Count : null,
                CountFrom = f.Kind == "Repeat" && !string.IsNullOrEmpty(f.CountFrom) ? f.CountFrom : null,
                MaxCount = f.Kind == "Repeat" && f.MaxCount > 0 ? f.MaxCount : null,
                Default = string.IsNullOrEmpty(f.Default) ? null : f.Default,
                Role = f.Role switch { "ProtocolId" => "protocolId", "MessageId" => "messageId", "Size" => "size", _ => null },
                SizeScope = f.Role == "Size" && f.SizeBody ? "body" : null,
                SizeUnit = f.Role == "Size" && f.SizeUnit > 1 ? f.SizeUnit : null,
                Ranges = f.Ranges is { Count: > 0 } ? new(f.Ranges, StringComparer.Ordinal) : null,
                Values = f.Kind == "Struct" && f.Values is { Count: > 0 } ? new(f.Values, StringComparer.Ordinal) : null,
                When = string.IsNullOrEmpty(f.WhenField) ? null : new ProtocolCondition { Field = f.WhenField, EqualsValue = f.WhenEquals }
                }).ToList()
            };
        }
        var document = new ProtocolDocument {
            Version = exportVersion,
            Types = definitions.Any(f => f.IsStructure && !f.IsEnum)
                ? definitions.Where(f => f.IsStructure && !f.IsEnum).Select(ConvertType).ToList() : null,
            Enums = definitions.Any(f => f.IsEnum) ? definitions.Where(f => f.IsEnum).Select(f => new ProtocolEnum {
                Name = f.Name, Names = f.Names,
                Members = f.Fields.Select(member => new ProtocolEnumMember { Name = member.Name, Names = member.Names,
                    Value = member.Default }).ToList()
            }).ToList() : null,
            Messages = definitions.Where(f => !f.IsStructure).Select(ConvertType).ToList()
        };
        string json = JsonSerializer.Serialize(document, Context.ProtocolDocument) + "\n";
        if (TrafficLab.Format.Utf8.GetByteCount(json) > maxBytes)
            throw new InvalidDataException($"定義ファイルは最大 {maxBytes / 1024} KB です。");
        return json;
    }

    internal static MessageFormat[] Resolve(IReadOnlyList<MessageFormat> definitions, int maxDefinitions = MaxDefinitions) =>
        Resolve(definitions, out _, maxDefinitions);

    /// <summary>unaligned は、バイト境界の途中から始まるバイト列・文字列を含むとき true（version 6 以降の並び）。</summary>
    internal static MessageFormat[] Resolve(IReadOnlyList<MessageFormat> definitions, out bool unaligned, int maxDefinitions = MaxDefinitions)
    {
        unaligned = false;
        if (definitions.Count < 1 || definitions.Count > maxDefinitions)
            throw new InvalidDataException($"メッセージと共通型の合計は 1～{maxDefinitions} 件です。");
        var schema = new FormatSchema(definitions);
        var messages = new List<MessageFormat>();
        int retainedLeaves = 0;
        foreach (var item in definitions)
        {
            var expanded = ResolveDefinition(schema, item, out bool usesUnalignedBytes);
            unaligned |= usesUnalignedBytes;
            if (!item.IsStructure)
            {
                retainedLeaves += expanded.Fields.Count;
                if (retainedLeaves > FormatSchema.MaxRetainedLeaves)
                    throw new InvalidDataException($"一括処理するメッセージの展開後の項目は合計 {FormatSchema.MaxRetainedLeaves} 件までです。");
                messages.Add(expanded);
            }
        }
        if (messages.Count == 0 && !definitions.All(item => item.IsEnum))
            throw new InvalidDataException("メッセージ形式が1件以上必要です。列挙型だけの定義は保存できます。");
        return messages.ToArray();
    }

    // 共通型の展開は確認するが、単独では送らないのでフレームの境界は検証しない。
    internal static MessageFormat ResolveDefinition(FormatSchema schema, MessageFormat item, out bool unaligned)
    {
        var expanded = schema.Expand(item).Format;
        unaligned = !item.IsStructure && new MessageCodec(expanded).UnalignedBytes;
        return expanded;
    }

    private static int ExportVersion(IReadOnlyList<MessageFormat> items)
    {
        if (items.Any(item => item.Fields.Any(field => field.Ranges is { Count: > 0 } ||
            item.IsStructure && field.LengthFrom is { } source &&
            item.Fields.Any(candidate => candidate.Name == source && !MessageCodec.HasNumericRange(candidate))))) return 12;
        if (items.Any(item => item.Fields.Any(field => field.Identify))) return 11;
        if (items.Any(item => item.IsEnum || item.Fields.Any(field => field.EnumType is not null))) return 10;
        if (items.Any(item => item.Fields.Any(MessageCodec.HasNumericRange))) return 9;
        if (items.Any(item => item.Fields.Any(field =>
            field.MinBytes.HasValue || field.MaxBytes == 0 || field.TerminatorHex is not null || field.Kind == "Padding"))) return 8;
        if (items.Any(item => item.MaxWireBytes.HasValue ||
            item.Fields.Any(field => field.Kind == "Repeat" && field.Count > FormatSchema.MaxRepeat))) return 7;
        if (items.Any(item => item.Fields.Any(field => !string.IsNullOrEmpty(field.LengthFrom)))) return 7;
        if (HasRolesOrValues(items)) return 5;
        if (HasRepeatsOrDefaults(items)) return 4;
        if (HasHeaders(items)) return 3;
        return HasNames(items) ? 2 : 1;
    }

    private static bool HasRolesOrValues(IReadOnlyList<MessageFormat> items) =>
        items.Any(item => item.Fields.Any(field => !string.IsNullOrEmpty(field.Role) || field.Values is { Count: > 0 }));

    private static bool HasRepeatsOrDefaults(IReadOnlyList<MessageFormat> items) =>
        items.Any(item => item.Fields.Any(field => field.Kind == "Repeat" || !string.IsNullOrEmpty(field.Default)));

    /// <summary>数値そのもの、または数値を並べる繰り返しなら true。ビット幅と並び順を持つ。</summary>
    private static bool NumberElement(MessageField field) =>
        field.Kind == "UInt" || (field.Kind == "Repeat" && string.IsNullOrEmpty(field.Structure));

    private static bool HasHeaders(IReadOnlyList<MessageFormat> items) =>
        items.Any(item => item.Fields.Any(field => field.IsHeader));

    private static bool HasNames(IReadOnlyList<MessageFormat> items) =>
        items.Any(item => item.Names != null || item.Fields.Any(field => field.Names != null));

    private static MessageFormat ReadEnum(ProtocolEnum type)
    {
        if (type?.Members is not { Count: >= 1 and <= 48 } || type.Members.Any(member => member is null))
            throw new InvalidDataException("列挙型のメンバーは1～48件必要です。");
        return new MessageFormat { Name = type.Name, Names = type.Names, IsStructure = true, IsEnum = true,
            Fields = type.Members.Select(member => new MessageField { Name = member.Name, Names = member.Names,
                Bits = MessageCodec.MaxIntegerBits, Default = member.Value }).ToList() };
    }

    private static MessageFormat ReadType(ProtocolType type, bool isStructure, int version)
    {
        if (type?.Fields is not { Count: >= 1 and <= 48 })
            throw new InvalidDataException("各定義のフィールドは 1～48 件必要です。");
        var result = new MessageFormat { Name = type.Name, Names = type.Names,
            IsStructure = isStructure, MaxWireBytes = type.MaxWireBytes };
        foreach (var field in type.Fields)
        {
            bool repeatParts = field != null && (field.Count != null || field.CountFrom != null || field.MaxCount != null);
            bool invalid = field?.Kind switch {
                "uint" => repeatParts || field.Bits == null || field.ByteOrder is not (null or "big" or "little") ||
                    field.Bytes != null || field.LengthFrom != null || field.Type != null,
                "hex" or "text" => repeatParts || field.Bits != null || field.ByteOrder != null || field.Type != null ||
                    (field.Bytes.HasValue ? 1 : 0) + (field.LengthFrom != null ? 1 : 0) + (field.TerminatorHex != null ? 1 : 0) != 1 ||
                    (field.LengthFrom != null && string.IsNullOrWhiteSpace(field.LengthFrom)),
                "padding" => repeatParts || field.Default != null || field.Bits != null || field.ByteOrder != null ||
                    field.Bytes != null || field.LengthFrom != null || field.Type != null || field.AlignmentBytes is null,
                "struct" => repeatParts || field.Default != null || field.Bits != null || field.ByteOrder != null || field.Bytes != null ||
                    field.LengthFrom != null || string.IsNullOrEmpty(field.Type),
                // 繰り返しは、要素（共通型か数値のどちらか一方）と回数（固定か、数値項目と最大回数）を持つ。
                "repeat" => field.Default != null || field.Bytes != null || field.LengthFrom != null ||
                    (field.Type == null) == (field.Bits == null) || (field.Type != null && field.ByteOrder != null) ||
                    field.ByteOrder is not (null or "big" or "little") ||
                    (field.Count != null) == (field.CountFrom != null) || (field.CountFrom != null) != (field.MaxCount != null),

                _ => true
            };
            // 役割は数値だけ、数え方はメッセージサイズだけ、メッセージごとの値は共通型の埋め込みだけが持つ。
            invalid |= field != null && (field.Role is not (null or "protocolId" or "messageId" or "size") || (field.Role != null && field.Kind != "uint") ||
                (field.Role != "size" && (field.SizeScope != null || field.SizeUnit != null)) ||
                field.SizeScope is not (null or "message" or "body") || field.SizeUnit is not (null or 1 or 2 or 4) ||
                (field.Values != null && field.Kind != "struct"));
            if (invalid || (field.When != null && (string.IsNullOrWhiteSpace(field.When.Field) ||
                string.IsNullOrWhiteSpace(field.When.EqualsValue))))
                throw new InvalidDataException($"「{type.Name}.{field?.Name}」の型、長さ、または条件を確認してください。");
            if (field.Ranges is not null && (version < 12 || field.Kind is not ("struct" or "repeat") || field.Type is null))
                throw new InvalidDataException($"「{type.Name}.{field.Name}」の参照先の値域（ranges）は v12 以降の共通型参照だけに指定できます。");
            if (field.Identify && (version < 11 || field.Kind != "uint"))
                throw new InvalidDataException("識別に使う項目は v11 以降の数値項目に指定してください。");
            bool variable = field.Kind is "hex" or "text" && (field.LengthFrom is not null || field.TerminatorHex is not null);
            if (field.EnumType is not null && (version < 10 || field.Kind != "uint" || string.IsNullOrWhiteSpace(field.EnumType)))
                throw new InvalidDataException($"「{type.Name}.{field.Name}」の列挙型参照（enumType）を確認してください。");
            if ((field.MinValue is not null || field.MaxValue is not null) && (version < 9 || field.Kind != "uint"))
                throw new InvalidDataException($"「{type.Name}.{field.Name}」の minValue・maxValue は v9 以降の数値項目だけに指定できます。");
            if (version >= 9 && field.LengthFrom is not null)
            {
                if (field.MinBytes.HasValue || field.MaxBytes.HasValue)
                    throw new InvalidDataException($"「{type.Name}.{field.Name}」の値域は参照先の数値項目に指定してください。");
                var parent = result.Fields.FirstOrDefault(item => item.Name == field.LengthFrom);
                if (!(version >= 12 && isStructure && parent is not null && !MessageCodec.HasNumericRange(parent)) &&
                    (string.IsNullOrWhiteSpace(parent?.MinValue) || string.IsNullOrWhiteSpace(parent.MaxValue)))
                    throw new InvalidDataException($"長さ項目「{field.LengthFrom}」の最小値と最大値は必須です。");
            }
            bool legacyOrTerminated = version < 9 || field.TerminatorHex is not null;
            if ((field.MinBytes.HasValue || field.MaxBytes.HasValue) && !variable ||
                field.MaxBytes.HasValue && version < 7 || field.MinBytes.HasValue && version < 8 ||
                field.TerminatorHex is not null && (version < 8 || !variable) ||
                field.AlignmentBytes.HasValue && (version < 8 || field.Kind != "padding"))
                throw new InvalidDataException($"「{type.Name}.{field.Name}」のアラインメント・終端・最小/最大バイト数の指定を確認してください。");
            if (version >= 8 && variable && legacyOrTerminated && !field.MinBytes.HasValue)
                throw new InvalidDataException($"可変長項目「{type.Name}.{field.Name}」には最小バイト数（minBytes）が必要です。");
            if (version >= 7 && variable && legacyOrTerminated && field.MaxBytes is null)
                throw new InvalidDataException($"可変長項目「{type.Name}.{field.Name}」には最大バイト数（maxBytes）が必要です。");
            long? maxBytes = field.MaxBytes;
            // 旧定義は長さ欄が持てる範囲と以前のアプリ上限の小さい方を引き継ぐ。
            if (field.LengthFrom is { } lengthName && version < 7 &&
                result.Fields.FirstOrDefault(previous => previous.Name == lengthName) is { } length)
                maxBytes = FormatSchema.LegacyMaxBytes(length);
            result.Fields.Add(new MessageField {
                Name = field.Name, Names = field.Names, IsHeader = field.IsHeader, Identify = field.Identify,
                Kind = field.Kind switch { "uint" => "UInt", "hex" => "Hex", "text" => "Text", "repeat" => "Repeat", "padding" => "Padding", _ => "Struct" },
                Bits = field.Bits ?? 8, Bytes = field.Bytes ?? 0, LittleEndian = field.ByteOrder == "little",
                LengthFrom = field.LengthFrom, MinBytes = field.MinBytes, MaxBytes = maxBytes, Structure = field.Type,
                MinValue = field.MinValue, MaxValue = field.MaxValue, EnumType = field.EnumType,
                TerminatorHex = field.TerminatorHex, AlignmentBytes = field.AlignmentBytes,
                WhenField = field.When?.Field, WhenEquals = field.When?.EqualsValue,
                Count = field.Count ?? 0, CountFrom = field.CountFrom, MaxCount = field.MaxCount ?? 0, Default = field.Default,
                Role = field.Role switch { "protocolId" => "ProtocolId", "messageId" => "MessageId", "size" => "Size", _ => null },
                SizeBody = field.SizeScope == "body", SizeUnit = field.SizeUnit is > 1 ? field.SizeUnit.Value : 0,
                Ranges = field.Ranges is { Count: > 0 } ? new(field.Ranges, StringComparer.Ordinal) : null,
                Values = field.Values is { Count: > 0 } ? new(field.Values, StringComparer.Ordinal) : null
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
    public long? MaxWireBytes { get; set; }
    [JsonRequired] public List<ProtocolField> Fields { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class ProtocolEnum
{
    [JsonRequired] public string Name { get; set; }
    public ProtocolNames Names { get; set; }
    [JsonRequired] public List<ProtocolEnumMember> Members { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class ProtocolEnumMember
{
    [JsonRequired] public string Name { get; set; }
    public ProtocolNames Names { get; set; }
    [JsonRequired] public string Value { get; set; }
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
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Identify { get; set; }
    public int? Bytes { get; set; }
    public string LengthFrom { get; set; }
    public long? MaxBytes { get; set; }
    public long? MinBytes { get; set; }
    public string MinValue { get; set; }
    public string MaxValue { get; set; }
    public string TerminatorHex { get; set; }
    public int? AlignmentBytes { get; set; }
    public string Type { get; set; }
    public string EnumType { get; set; }
    public ProtocolCondition When { get; set; }
    public int? Count { get; set; }
    public string CountFrom { get; set; }
    public int? MaxCount { get; set; }
    public string Default { get; set; }
    public string Role { get; set; }
    public string SizeScope { get; set; }
    public int? SizeUnit { get; set; }
    public Dictionary<string, string> Values { get; set; }
    public Dictionary<string, NumericRange> Ranges { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class ProtocolCondition
{
    [JsonRequired] public string Field { get; set; }
    [JsonRequired, JsonPropertyName("equals")] public string EqualsValue { get; set; }
}

[JsonSerializable(typeof(ProtocolDocument))]
internal sealed partial class ProtocolDocumentJsonContext : JsonSerializerContext { }
