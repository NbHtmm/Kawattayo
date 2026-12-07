using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficLab;

// CommonHeader は開発中の版が書いた項目。読み込みでは無視し、保存では書かない（先頭に置く共通型は各メッセージの項目として持つ）。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record MessageLibraryFile(string Format, int Version, JsonElement? Definition, CaptureMessageRule[] Rules,
    MessageGroup[] Groups = null, string CommonHeader = null, string[] Order = null);

/// <summary>メッセージ定義の画面の一覧で使う分類。Items は一覧に並べる順の定義名。</summary>
public sealed record MessageGroup(string Name, string[] Items);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, MaxDepth = 24,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(MessageLibraryFile))]
internal sealed partial class MessageLibraryJson : JsonSerializerContext;

/// <summary>同じ名前で異なる内容の定義。取り込むときに利用者が上書きするか選ぶ。</summary>
public sealed record MessageLibraryConflict(string Name, MessageFormat Existing, MessageFormat Incoming);

/// <summary>
/// メッセージ定義の画面で登録した、共有のメッセージ形式と通信マップの識別条件。
/// 通信模擬のノードや通信マップは、ここに登録された形式を名前で参照する。
/// </summary>
public sealed class MessageLibrary
{
    public const string FileName = "messages.tllibrary.json";
    internal const string FileFormat = "trafficlab-message-library";
    internal const int CurrentVersion = 2, MaxGroups = 64, MaxDefinitions = 128, MaxRules = 128, MaxBytes = 2 * 1024 * 1024;
    private static readonly MessageLibraryJson Context = new(new JsonSerializerOptions {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, MaxDepth = 24,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
    });

    public IReadOnlyList<MessageFormat> Definitions { get; }
    public IReadOnlyList<CaptureMessageRule> Rules { get; }
    /// <summary>一覧の分類。どの分類にも入っていない定義は「未分類」として扱う。</summary>
    public IReadOnlyList<MessageGroup> Groups { get; }

    public MessageLibrary(IEnumerable<MessageFormat> definitions, IEnumerable<CaptureMessageRule> rules,
        IEnumerable<MessageGroup> groups = null)
    {
        Definitions = (definitions ?? []).ToArray();
        Rules = (rules ?? []).ToArray();
        Groups = (groups ?? []).ToArray();
    }

    public static MessageLibrary Empty { get; } = new([], []);

    public static string PathIn(string directory) => Path.Combine(directory, FileName);

    public MessageFormat Find(string name) => Definitions.FirstOrDefault(item => item.Name == name);

    /// <summary>ファイルがなければ空の定義を返す。壊れたファイルは黙って空にせず、例外で知らせる。</summary>
    public static MessageLibrary Load(string directory)
    {
        if (string.IsNullOrEmpty(directory)) return Empty;
        string path = PathIn(directory);
        if (!File.Exists(path)) return Empty;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("リンクされたメッセージ定義は読み込みません。");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > MaxBytes) throw new InvalidDataException("メッセージ定義のファイルが大きすぎます。");
        var data = new byte[checked((int)stream.Length)];
        stream.ReadExactly(data);
        return Parse(data);
    }

    internal static MessageLibrary Parse(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) data = data[3..];
        var file = JsonSerializer.Deserialize(data, Context.MessageLibraryFile)
            ?? throw new InvalidDataException("メッセージ定義のファイルが空です。");
        if (file.Format != FileFormat || file.Version is < 1 or > CurrentVersion)
            throw new InvalidDataException("メッセージ定義のファイル形式またはバージョンが未対応です。");
        // 定義が1件もない状態も保存できる。その場合は definition を省略する。
        var definitions = file.Definition is { ValueKind: JsonValueKind.Object } definition
            ? ProtocolDocument.Parse(Format.Utf8.GetBytes(definition.GetRawText()), MaxDefinitions, MaxBytes)
            : [];
        // 保存形式では共通型とメッセージを分けて書くため、一覧の並びは Order で戻す。Order にない定義は後ろに残す。
        if (file.Order is { Length: > 0 } order)
        {
            var position = order.Select((name, index) => (name, index)).GroupBy(item => item.name ?? "", StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().index, StringComparer.Ordinal);
            definitions = definitions.OrderBy(item => position.GetValueOrDefault(item.Name, int.MaxValue)).ToList();
        }
        var library = new MessageLibrary(definitions, file.Rules ?? [], file.Groups);
        library.Validate();
        return library;
    }

    /// <summary>形式と識別条件を検証する。通信マップで使う識別条件は、同じ規則で照合できることまで確かめる。</summary>
    public void Validate() => Validate((item, reason) => throw new InvalidDataException(
        item is null ? reason : $"定義「{item.Name}」：{reason}"));

    /// <summary>エディター向けに、検証を止めず原因の定義と理由を返す。ファイル全体の問題には定義を付けない。</summary>
    internal void Validate(Action<MessageFormat, string> report)
    {
        if (Definitions.Count > MaxDefinitions)
        {
            report(null, $"メッセージと共通型は合計 {MaxDefinitions} 件までです。");
            return;
        }
        if (Rules.Count > MaxRules) report(null, $"識別条件は {MaxRules} 件までです。");
        var byName = new Dictionary<string, MessageFormat>(StringComparer.Ordinal);
        var duplicate = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Definitions)
        {
            if (!FormatSchema.IsName(item?.Name))
                report(item, "定義名が空、長すぎる、または不正です。");
            else if (!byName.TryAdd(item.Name, item))
            {
                string reason = $"名前「{item.Name}」が重複しています。";
                if (duplicate.Add(item.Name)) report(byName[item.Name], reason);
                report(item, reason);
            }
        }
        try { ValidateGroups(byName.Keys.ToHashSet(StringComparer.Ordinal)); }
        catch (InvalidDataException error) { report(null, error.Message); }
        if (Definitions.Count > 0 && !Definitions.Any(item => item is { IsStructure: false }) &&
            !Definitions.All(item => item is { IsEnum: true }))
            report(null, "メッセージ形式が1件以上必要です。列挙型だけの定義は保存できます。");

        var schema = new FormatSchema(byName.Values);
        var messages = new Dictionary<string, MessageFormat>(StringComparer.Ordinal);
        var ruleTargets = Rules.Take(MaxRules).Select(rule => rule?.Message).ToHashSet(StringComparer.Ordinal);
        int retainedLeaves = 0;
        foreach (var item in byName.Values)
        {
            if (duplicate.Contains(item.Name)) continue;
            try
            {
                var expanded = ProtocolDocument.ResolveDefinition(schema, item, out _);
                if (!item.IsStructure && (ruleTargets.Contains(item.Name) || expanded.Fields.Any(field => field.Identify)))
                {
                    if (expanded.Fields.Count > FormatSchema.MaxRetainedLeaves - retainedLeaves)
                        throw new InvalidDataException($"照合対象の展開後の項目は合計 {FormatSchema.MaxRetainedLeaves} 件までです。");
                    messages.Add(item.Name, expanded);
                    retainedLeaves += expanded.Fields.Count;
                }
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or FormatException or OverflowException)
            {
                report(item, error.Message);
            }
        }
        foreach (var rule in CaptureMessageCatalog.IdentificationRules(messages, Rules.Take(MaxRules)))
        {
            byName.TryGetValue(rule?.Message ?? "", out var item);
            // 定義自体に問題があるときは、同じメッセージに二重のエラーを出さない。
            if (item is { IsStructure: false } && !messages.ContainsKey(item.Name)) continue;
            try { _ = CaptureMessageCatalog.CompileRules(Definitions, messages, [rule], allowFields: true); }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or FormatException or OverflowException)
            {
                string target = item is null && rule?.Message is { Length: > 0 } name ? $"「{name}」の" : "";
                report(item, $"{target}識別条件：{error.Message}");
            }
        }
    }

    /// <summary>分類名が重複せず、各定義が高々1つの分類にだけ入っていることを確かめる。</summary>
    private void ValidateGroups(HashSet<string> definitions)
    {
        if (Groups.Count > MaxGroups) throw new InvalidDataException($"分類は {MaxGroups} 件までです。");
        var groups = new HashSet<string>(StringComparer.Ordinal);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in Groups)
        {
            if (group?.Name is not { Length: > 0 and <= 40 } name || name != name.Trim() || name.Any(char.IsControl) || !groups.Add(name))
                throw new InvalidDataException("分類名が空、長すぎる、または重複しています。");
            foreach (string item in group.Items ?? [])
            {
                if (!definitions.Contains(item ?? "") || !placed.Add(item))
                    throw new InvalidDataException($"分類「{name}」に、登録されていないか他の分類と重複する定義「{item}」があります。");
            }
        }
    }

    public byte[] Serialize()
    {
        Validate();
        JsonElement? definition = null;
        if (Definitions.Count != 0)
        {
            using var document = JsonDocument.Parse(ProtocolDocument.Write(Definitions, MaxDefinitions, MaxBytes));
            definition = document.RootElement.Clone();
        }
        // 分類も独自の並びも使わない定義は、以前の版でも読めるよう version 1 で書く。
        // 共通型・メッセージの順に並んでいれば、読み込んだときと同じ並びになるため Order を書かない。
        string[] names = Definitions.Select(item => item.Name).ToArray();
        bool natural = names.SequenceEqual(Definitions.OrderBy(item => item.IsEnum ? 0 : item.IsStructure ? 1 : 2).Select(item => item.Name));
        bool extended = Groups.Count != 0 || !natural;
        var file = new MessageLibraryFile(FileFormat, extended ? CurrentVersion : 1, definition, Rules.ToArray(),
            Groups.Count == 0 ? null : Groups.ToArray(), null, natural ? null : names);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(file, Context.MessageLibraryFile);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("メッセージ定義のファイルが大きすぎます。");
        return bytes;
    }

    /// <summary>一時ファイルに書いてから置き換え、書き込み途中の定義を他の画面に読ませない。</summary>
    public void Save(string directory)
    {
        byte[] bytes = Serialize();
        Directory.CreateDirectory(directory);
        string path = PathIn(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            // 置き換えに失敗した一時ファイルは残さない。
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    /// <summary>シナリオが受信・応答で使う形式名と、そこから参照する共通型の名前。</summary>
    public static IReadOnlyList<string> ReferencedNames(ProtocolScenario scenario)
    {
        var names = new List<string>();
        foreach (var state in scenario?.States ?? [])
        {
            if (!string.IsNullOrEmpty(state?.RequestFormat)) names.Add(state.RequestFormat);
            foreach (var rule in state?.Rules ?? [])
            {
                if (!string.IsNullOrEmpty(rule?.ReplyFormat)) names.Add(rule.ReplyFormat);
            }
        }
        return names.Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// シナリオが参照する形式を共有の定義から集め直す。共有の定義にない名前は、シナリオが持っていた写しを使う
    /// （本体なしで配布した TrafficNode や、移行前の構成を壊さないため）。missing には、どちらにもない名前を返す。
    /// </summary>
    public ProtocolScenario Refresh(ProtocolScenario scenario, out string[] missing)
    {
        var local = (scenario?.Formats ?? []).Where(item => item?.Name is not null)
            .GroupBy(item => item.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var result = new List<MessageFormat>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lost = new List<string>();
        var queue = new Queue<string>(ReferencedNames(scenario));
        while (queue.Count > 0)
        {
            string name = queue.Dequeue();
            if (!seen.Add(name)) continue;
            var format = Find(name) ?? local.GetValueOrDefault(name);
            // どちらにもない形式は、検証で利用者に知らせるために名前だけ残す。
            if (format is null)
            {
                lost.Add(name);
                continue;
            }
            result.Add(Copy(format));
            foreach (var field in format.Fields)
            {
                if (!string.IsNullOrEmpty(field.Structure)) queue.Enqueue(field.Structure);
                if (!string.IsNullOrEmpty(field.EnumType)) queue.Enqueue(field.EnumType);
            }
        }
        missing = lost.ToArray();
        // 共通型は参照元より前に置き、保存形式の並びをそろえる。
        result = result.OrderBy(item => item.IsEnum ? 0 : item.IsStructure ? 1 : 2).ToList();
        return new ProtocolScenario { Formats = result, States = scenario?.States ?? [] };
    }

    /// <summary>
    /// 構成の対向模擬・中継ノードが持つ形式の写しを、共有の定義で最新にする。共有の定義を1件も参照しないノード
    /// （移行していないノード）はそのまま使う。どちらにもない形式名を参照するノードがあれば例外で知らせる。
    /// </summary>
    /// <returns>形式を更新したノードの数。</returns>
    public int RefreshNodes(IEnumerable<Node> nodes)
    {
        int changed = 0;
        foreach (var node in nodes ?? [])
        {
            // 形式を持たない種類のノードや、共有の定義を使っていないノードは変えない。
            if (node?.Scenario is null || node.Kind is not ("Scenario" or "Relay") ||
                !ReferencedNames(node.Scenario).Any(name => Find(name) is not null))
            {
                continue;
            }
            var refreshed = Refresh(node.Scenario, out var missing);
            if (missing.Length > 0)
            {
                throw new InvalidDataException(
                    $"ノード「{node.Name}」が参照するメッセージ形式「{string.Join("」「", missing)}」が、共有のメッセージ定義にもノードにもありません。");
            }
            // 内容が同じなら写しを置き換えず、保存の差分を作らない。
            if (refreshed.Formats.Count == node.Scenario.Formats.Count &&
                refreshed.Formats.Zip(node.Scenario.Formats).All(pair => SameDefinition(pair.First, pair.Second)))
            {
                continue;
            }
            node.Scenario = refreshed;
            changed++;
        }
        return changed;
    }

    /// <summary>
    /// 既存の構成が持つ形式を共有の定義へ移す。同じ内容は1件にまとめ、名前が同じで内容が違うものは conflicts で返す。
    /// conflicts の上書きは呼び出し側が replace で指定する。
    /// </summary>
    public MessageLibrary Import(IEnumerable<MessageFormat> incoming, out MessageLibraryConflict[] conflicts,
        IReadOnlySet<string> replace = null)
    {
        var merged = Definitions.Select(Copy).ToList();
        var found = new List<MessageLibraryConflict>();
        foreach (var format in incoming ?? [])
        {
            if (format?.Name is null) continue;
            int index = merged.FindIndex(item => item.Name == format.Name);
            // 共有の定義にない形式は、そのまま追加する。
            if (index < 0)
            {
                merged.Add(Copy(format));
                continue;
            }
            if (SameDefinition(merged[index], format)) continue;
            // 利用者が上書きを選んだ形式だけ置き換え、それ以外は共有の定義を優先する。
            if (replace?.Contains(format.Name) == true)
            {
                merged[index] = Copy(format);
            }
            else if (found.All(item => item.Name != format.Name))
            {
                found.Add(new(format.Name, merged[index], format));
            }
        }
        conflicts = found.ToArray();
        return new MessageLibrary(merged, Rules, Groups);
    }

    /// <summary>
    /// 取り込み元のファイルを読む。共有のメッセージ定義（*.tllibrary.json）、通信マップの登録ファイル（*.tlcapture.json）、
    /// 通信模擬の定義（*.tlproto など）に対応する。
    /// </summary>
    public static MessageLibrary ReadFile(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("リンクされたファイルは読み込みません。");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > MaxBytes) throw new InvalidDataException("ファイルが大きすぎます。");
        var data = new byte[checked((int)stream.Length)];
        stream.ReadExactly(data);
        string name = Path.GetFileName(path);
        // 共有のメッセージ定義は、そのまま読み込む。
        if (name.EndsWith(".tllibrary.json", StringComparison.OrdinalIgnoreCase))
        {
            return Parse(data);
        }
        // 通信マップの登録ファイルは、定義と識別条件を一緒に移す。
        if (name.EndsWith(".tlcapture.json", StringComparison.OrdinalIgnoreCase))
        {
            var (definitions, rules) = CaptureMessageCatalog.ReadRegistration(data);
            var library = new MessageLibrary(definitions, rules);
            library.Validate();
            return library;
        }
        return new MessageLibrary(ProtocolDocument.Parse(data), []);
    }

    /// <summary>保存したときの JSON が同じなら、同じ定義とみなす。</summary>
    public static bool SameDefinition(MessageFormat left, MessageFormat right) =>
        JsonSerializer.Serialize(left, ScenarioJsonContext.Default.MessageFormat) ==
        JsonSerializer.Serialize(right, ScenarioJsonContext.Default.MessageFormat);

    public static MessageFormat Copy(MessageFormat format) =>
        JsonSerializer.Deserialize(JsonSerializer.Serialize(format, ScenarioJsonContext.Default.MessageFormat),
            ScenarioJsonContext.Default.MessageFormat);
}
