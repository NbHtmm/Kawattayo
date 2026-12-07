using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficLab;

public sealed record CaptureMessageRule(string Message, string Protocol, int? Port, string Prefix,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CaptureFieldMatch[] Fields = null);
public sealed record CaptureFieldMatch(string Field, string Value);
public sealed record CaptureMessageValue(string Field, string Value)
{
    public string JapaneseName { get; init; }
}
public sealed record CaptureMessageMatch(string Name, CaptureMessageValue[] Values)
{
    public string DefinitionKey { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CaptureRegistration(string Format, int Version, JsonElement Definition, CaptureMessageRule[] Rules);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, MaxDepth = 24)]
[JsonSerializable(typeof(CaptureRegistration))]
internal sealed partial class CaptureRegistrationJson : JsonSerializerContext;

/// <summary>登録済みの通信条件と定義を使い、曖昧な候補は確定しない。</summary>
public sealed class CaptureMessageCatalog
{
    public const string Pattern = "*.tlcapture.json";
    public const int MaxPayloadBytes = Format.MaxMessageBytes;
    private const int MaxRules = 24;
    private const int MaxFiles = 16;
    private const int MaxBytes = 768 * 1024;
    private const string FileFormat = "trafficlab-capture-registration";

    internal sealed record Entry(string Name, string Key, string Protocol, int? Port, byte[] Prefix, CaptureFieldMatch[] Fields,
        MessageCodec Codec, IReadOnlyDictionary<string, string> FieldNames);
    private readonly List<Entry> entries;
    public IReadOnlyList<string> Warnings { get; }

    private CaptureMessageCatalog(List<Entry> entries, IReadOnlyList<string> warnings)
    {
        this.entries = entries;
        Warnings = warnings;
    }

    internal static byte[] Write(IReadOnlyList<MessageFormat> definitions, CaptureMessageRule[] rules)
    {
        var json = ProtocolDocument.Write(definitions);
        using var document = JsonDocument.Parse(json);
        int version = rules.Any(rule => rule?.Fields is { Length: > 0 }) ? 2 : 1;
        var registration = new CaptureRegistration(FileFormat, version, document.RootElement, rules);
        _ = Compile(registration);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(registration, CaptureRegistrationJson.Default.CaptureRegistration);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("通信マップ登録ファイルが大きすぎます。");
        return bytes;
    }

    public static CaptureMessageCatalog Load(string directory)
    {
        List<Entry> compiled = [];
        List<string> warnings = [];
        if (!Directory.Exists(directory)) return new(compiled, warnings);
        LoadLibrary(directory, compiled, warnings);
        var paths = Directory.EnumerateFiles(directory, Pattern).Take(MaxFiles + 1).ToArray();
        if (paths.Length > MaxFiles)
            throw new InvalidDataException($"通信定義は1フォルダ {MaxFiles} ファイルまでです。");
        foreach (string path in paths.Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("リンクされた登録ファイルは読み込みません。");
                using var stream = File.OpenRead(path);
                if (stream.Length > MaxBytes) throw new InvalidDataException("通信定義が大きすぎます。");
                var data = new byte[checked((int)stream.Length)];
                stream.ReadExactly(data);
                if (stream.ReadByte() != -1) throw new InvalidDataException("読み込み中に通信定義が更新されました。");
                var registration = JsonSerializer.Deserialize(data, CaptureRegistrationJson.Default.CaptureRegistration);
                compiled.AddRange(Compile(registration).Select(entry => entry with { Key = Path.GetFileName(path) + ":" + entry.Key }));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                warnings.Add(Path.GetFileName(path) + ": " + e.Message);
            }
        }
        return new(compiled, warnings);
    }

    /// <summary>メッセージ定義の画面で登録した識別条件を、登録ファイルと同じように照合へ加える。</summary>
    private static void LoadLibrary(string directory, List<Entry> compiled, List<string> warnings)
    {
        try
        {
            var library = MessageLibrary.Load(directory);
            if (library.Rules.Count == 0 && !library.Definitions.Any(item => item.Fields.Any(field => field.Identify))) return;
            var formats = ProtocolDocument.Resolve(library.Definitions, MessageLibrary.MaxDefinitions).ToDictionary(m => m.Name, StringComparer.Ordinal);
            compiled.AddRange(CompileRules(library.Definitions, formats, IdentificationRules(formats, library.Rules), allowFields: true)
                .Select(entry => entry with { Key = MessageLibrary.FileName + ":" + entry.Key }));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            warnings.Add(MessageLibrary.FileName + ": " + e.Message);
        }
    }

    /// @brief 項目表の固定値を識別条件にする。旧登録のポート・先頭データ・追加条件は失わない。
    internal static IEnumerable<CaptureMessageRule> IdentificationRules(
        IReadOnlyDictionary<string, MessageFormat> formats, IEnumerable<CaptureMessageRule> legacy)
    {
        var conditions = formats.Values.Select(format => (format.Name, Fields: format.Fields.Where(field => field.Identify)
                .Select(field => new CaptureFieldMatch(field.Name, field.Default)).ToArray()))
            .Where(item => item.Fields.Length > 0).ToDictionary(item => item.Name, item => item.Fields, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in legacy)
        {
            if (rule?.Message is { } message && conditions.TryGetValue(message, out var fields))
            {
                seen.Add(message);
                var names = fields.Select(field => field.Field).ToHashSet(StringComparer.Ordinal);
                yield return rule with { Fields = [.. (rule.Fields ?? []).Where(field => !names.Contains(field?.Field)), .. fields] };
            }
            else
            {
                yield return rule;
            }
        }
        foreach (var (message, fields) in conditions)
        {
            if (!seen.Contains(message))
                yield return new CaptureMessageRule(message, null, null, null, fields);
        }
    }

    /// <summary>登録ファイルの定義と識別条件を、照合と同じ検証を通してから返す。メッセージ定義への取り込みで使う。</summary>
    internal static (List<MessageFormat> Definitions, CaptureMessageRule[] Rules) ReadRegistration(byte[] data)
    {
        var registration = JsonSerializer.Deserialize(data, CaptureRegistrationJson.Default.CaptureRegistration);
        _ = Compile(registration);
        return (ProtocolDocument.Parse(Format.Utf8.GetBytes(registration.Definition.GetRawText())), registration.Rules);
    }

    private static List<Entry> Compile(CaptureRegistration registration)
    {
        if (registration?.Format != FileFormat || registration.Version is not (1 or 2) ||
            registration.Definition.ValueKind != JsonValueKind.Object ||
            registration.Rules is not { Length: >= 1 and <= MaxRules })
            throw new InvalidDataException("通信マップ登録ファイルの形式または件数が不正です。");

        var definitions = ProtocolDocument.Parse(Format.Utf8.GetBytes(registration.Definition.GetRawText()));
        var formats = ProtocolDocument.Resolve(definitions).ToDictionary(m => m.Name, StringComparer.Ordinal);
        return CompileRules(definitions, formats, registration.Rules, allowFields: registration.Version == 2);
    }

    /// <summary>識別条件を照合用に組み立てる。通信マップの登録ファイルと共有のメッセージ定義で同じ規則を使う。</summary>
    internal static List<Entry> CompileRules(IReadOnlyList<MessageFormat> definitions, IReadOnlyDictionary<string, MessageFormat> formats,
        IEnumerable<CaptureMessageRule> rules, bool allowFields)
    {
        var result = new List<Entry>();
        var seen = new HashSet<(string, string, int?, string, string)>();
        foreach (var rule in rules)
        {
            if (rule?.Message is not { Length: > 0 } || !formats.TryGetValue(rule.Message, out var format) ||
                rule.Protocol is not (null or "TCP" or "UDP") || rule.Port is < 1 or > 65535)
                throw new InvalidDataException("照合するメッセージ名・プロトコル・ポートを確認してください。");
            string prefix = (rule.Prefix ?? "").Replace(" ", "", StringComparison.Ordinal);
            if (prefix.Length > 64 || (prefix.Length & 1) != 0 || !prefix.All(Uri.IsHexDigit))
                throw new InvalidDataException("先頭の16進データは最大32バイトです。");
            var fields = CompileFields(format, rule.Fields);
            if (fields.Length > 0 && !allowFields)
                throw new InvalidDataException("ヘッダ照合には登録ファイル version: 2 を指定してください。");
            if (rule.Port is null && prefix.Length == 0 && fields.Length == 0)
                throw new InvalidDataException($"「{rule.Message}」には、ヘッダの識別条件・照合ポート・先頭の16進データのいずれかが必要です。");
            string fieldKey = string.Concat(fields.Select(field => $"{field.Field.Length}:{field.Field}{field.Value.Length}:{field.Value}"));
            if (!seen.Add((rule.Message, rule.Protocol, rule.Port, prefix.ToUpperInvariant(), fieldKey))) continue;
            // 展開時に表示名を保持しない形式にも、元定義の和名・英名を使う。
            var names = definitions.First(d => d.Name == rule.Message).Names;
            var fieldNames = format.Fields.Where(field => !string.IsNullOrWhiteSpace(field.Names?.Japanese))
                .ToDictionary(field => field.Name, field => field.Names.Japanese, StringComparer.Ordinal);
            string title = FirstName(names, format.Name);
            result.Add(new(title, rule.Message, rule.Protocol, rule.Port,
                Convert.FromHexString(prefix), fields, new MessageCodec(format), fieldNames));
        }
        return result;
    }

    /// <summary>空欄の日本語名で一覧を空にせず、英名、定義キーの順に使う。</summary>
    private static string FirstName(ProtocolNames names, string key)
    {
        if (!string.IsNullOrWhiteSpace(names?.Japanese))
        {
            return names.Japanese;
        }
        if (!string.IsNullOrWhiteSpace(names?.English))
        {
            return names.English;
        }
        return key;
    }

    internal static CaptureFieldMatch[] CompileFields(MessageFormat format, CaptureFieldMatch[] specifications)
    {
        if (specifications is not { Length: > 0 }) return [];
        if (specifications.Length > FormatSchema.MaxLeaves)
            throw new InvalidDataException("識別条件の件数が多すぎます。");
        var header = format.Fields.Where(field => field.IsHeader && field.Kind == "UInt")
            .ToDictionary(field => field.Name, StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<CaptureFieldMatch>();
        foreach (var specification in specifications)
        {
            if (specification?.Field is not { Length: > 0 } name || !header.TryGetValue(name, out var field) || !used.Add(name))
                throw new InvalidDataException("識別条件には重複のないヘッダ内の UInt フィールドを指定してください。");
            string value = MessageCodec.Integer(field, specification.Value?.Trim()).ToString(CultureInfo.InvariantCulture);
            result.Add(new CaptureFieldMatch(name, value));
        }
        return result.OrderBy(item => item.Field, StringComparer.Ordinal).ToArray();
    }

    public CaptureMessageMatch Match(string protocol, int sourcePort, int destinationPort, byte[] payload, out bool ambiguous)
    {
        ambiguous = false;
        if (payload.Length is < 1 or > MaxPayloadBytes || protocol is not ("TCP" or "UDP")) return null;
        CaptureMessageMatch match = null;
        using var stream = new MemoryStream(payload, writable: false);
        foreach (var item in entries)
        {
            if ((item.Protocol is not null && item.Protocol != protocol) ||
                (item.Port is int p && p != sourcePort && p != destinationPort) ||
                !payload.AsSpan().StartsWith(item.Prefix))
                continue;
            try
            {
                stream.Position = 0;
                // パケットの一部でなく、ペイロード全体が1メッセージに合う場合だけ使う。
                var frame = item.Codec.Read(stream, datagram: true);
                if (frame is null || !item.Fields.All(field =>
                    frame.Values.TryGetValue(field.Field, out var actual) && actual == field.Value))
                    continue;
                if (match is not null)
                {
                    ambiguous = true;
                    return null;
                }
                match = new(item.Name, frame.Values.Select(field => new CaptureMessageValue(field.Key, field.Value)
                {
                    JapaneseName = item.FieldNames.TryGetValue(field.Key, out string japanese) ? japanese : null
                }).ToArray()) { DefinitionKey = item.Key };
            }
            catch (Exception e) when (e is IOException or InvalidDataException) { /* この候補は一致しない。 */ }
        }
        return match;
    }
}
