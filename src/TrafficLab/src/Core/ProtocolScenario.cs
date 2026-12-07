using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficLab;

public sealed class MessageField
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ProtocolNames Names { get; set; }
    public string Name { get; set; }
    // UInt = unsigned bits, Hex = byte array, Text = strict UTF-8.
    public string Kind { get; set; } = "UInt";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string EnumType { get; set; }
    [JsonIgnore] internal IReadOnlyDictionary<string, System.Numerics.BigInteger> EnumValues { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool IsHeader { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Identify { get; set; }
    public int Bits { get; set; } = 8;
    public int Bytes { get; set; }
    public string LengthFrom { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? MinBytes { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string MinValue { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string MaxValue { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string TerminatorHex { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? AlignmentBytes { get; set; }
    // バイト列・文字列の長さを先行項目で決めるときの、1項目あたりの上限。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? MaxBytes { get; set; }
    public bool LittleEndian { get; set; }
    public string Structure { get; set; }
    public string WhenField { get; set; }
    public string WhenEquals { get; set; }
    // Repeat = 繰り返し。Structure があれば共通型を、なければ Bits 幅の数値を、Count 回
    // （または先行する数値項目 CountFrom の値の回数。最大 MaxCount 回）並べる。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Count { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string CountFrom { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int MaxCount { get; set; }
    // 送信値を指定しないときの初期値。数値・バイト列・文字列だけが持つ。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string Default { get; set; }
    // 数値の役割。ProtocolId・MessageId はメッセージごとに決める固定の値、Size は送信時に自動で入れるメッセージの大きさ。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string Role { get; set; }
    // Size の数え方。SizeBody ならヘッダ（この項目を含む最上位の項目）より後ろだけを数える。SizeUnit は 1・2・4 バイト単位（0 は 1）。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool SizeBody { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int SizeUnit { get; set; }
    // 共通型を埋め込む項目だけが持つ、このメッセージでの値。キーは共通型の中の項目名（入れ子は「.」区切り）。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, string> Values { get; set; }
    // キーは共通型内の経路。繰り返しの索引は [] で表し、全要素に同じ値域を適用する。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, NumericRange> Ranges { get; set; }
    // 展開後の Size の項目だけが持つ。この番号以降の項目の大きさを数える。Size でなければ -1。
    [JsonIgnore] internal int SizeStart { get; set; } = -1;
    [JsonIgnore] internal (string Field, string EqualsValue)[] Conditions { get; set; } = [];
    // 展開後の葉だけが持つ。Field の値が Index より大きいときだけ、この葉を送受信する。
    [JsonIgnore] internal (string Field, int Index)[] Repeats { get; set; } = [];
    // 展開後の回数項目だけが持つ。値の上限（繰り返しの最大回数）。
    [JsonIgnore] internal int RepeatLimit { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NumericRange(string MinValue, string MaxValue);

public sealed class MessageFormat
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ProtocolNames Names { get; set; }
    public string Name { get; set; }
    public List<MessageField> Fields { get; set; } = new();
    public bool IsStructure { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool IsEnum { get; set; }
    // ワイヤ上の1メッセージの上限。未指定はアプリの既定値で、通信データにこの値を書き込むわけではない。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? MaxWireBytes { get; set; }
}

public sealed class ScenarioRule
{
    public string Name { get; set; }
    public Dictionary<string, string> Match { get; set; } = new();
    public string ReplyFormat { get; set; }
    public Dictionary<string, string> Reply { get; set; } = new();
    public string Next { get; set; }
    // Relay only. Drop explicitly models a timeout. An unmatched frame never forwards.
    public bool Drop { get; set; }
    public Dictionary<string, string> Rewrite { get; set; } = new();
    public Dictionary<string, string> RewriteReply { get; set; } = new();
}

public sealed class ScenarioState
{
    public string Name { get; set; }
    public string RequestFormat { get; set; }
    public List<ScenarioRule> Rules { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true, MaxDepth = 16)]
[JsonSerializable(typeof(ProtocolScenario))]
[JsonSerializable(typeof(MessageFormat))]
internal sealed partial class ScenarioJsonContext : JsonSerializerContext { }

public sealed class ProtocolScenario
{
    public List<MessageFormat> Formats { get; set; } = new();
    public List<ScenarioState> States { get; set; } = new();

    public string ToJson() => JsonSerializer.Serialize(this, ScenarioJsonContext.Default.ProtocolScenario);
    public static ProtocolScenario FromJson(string json)
    {
        if (json == null || Format.Utf8.GetByteCount(json) > 64 * 1024)
            throw new InvalidDataException("シナリオは UTF-8 で 64 KB 以下にしてください。");
        return JsonSerializer.Deserialize(json, ScenarioJsonContext.Default.ProtocolScenario)
            ?? throw new InvalidDataException("シナリオが空です。");
    }

    public static ProtocolScenario Example(bool relay)
    {
        MessageFormat Frame(string name) => new() { Name = name, Fields = new() {
            new() { Name = "type", Bits = 3 }, new() { Name = "flags", Bits = 5 },
            new() { Name = "size" }, new() { Name = "body", Kind = "Text", LengthFrom = "size" }
        }};
        return new() {
            Formats = new() { Frame("request"), Frame("response") },
            States = new() {
                new() { Name = "開始", RequestFormat = "request", Rules = new() {
                    new() { Name = "開始要求", Match = new() { ["type"] = "1" }, ReplyFormat = "response",
                        Reply = relay ? new() : new() { ["type"] = "2", ["flags"] = "0", ["body"] = "READY" },
                        Rewrite = relay ? new() { ["flags"] = "1" } : new(),
                        RewriteReply = relay ? new() { ["body"] = "READY" } : new(), Next = "実行中" }
                }},
                new() { Name = "実行中", RequestFormat = "request", Rules = new() {
                    new() { Name = "処理要求", Match = new() { ["type"] = "3" }, ReplyFormat = "response",
                        Reply = relay ? new() : new() { ["type"] = "4", ["flags"] = "0", ["body"] = "OK" },
                        RewriteReply = relay ? new() { ["body"] = "NG" } : new(), Next = "開始" }
                }}
            }
        };
    }

    internal ScenarioPlan Compile(bool relay) => new(this, relay);
}

internal sealed class ScenarioPlan
{
    private readonly Dictionary<string, MessageCodec> formats;
    private readonly Dictionary<string, ScenarioState> states;
    public ScenarioState Initial { get; }
    public ScenarioState State(string name) => states[name];
    public MessageCodec Codec(string name) => formats[name];

    public ScenarioPlan(ProtocolScenario scenario, bool relay)
    {
        static bool Name(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 40 && !value.Any(char.IsControl);
        if (scenario.Formats is not { Count: >= 1 and <= 24 } || scenario.States is not { Count: >= 1 and <= 24 })
            throw new InvalidDataException("形式と状態はそれぞれ 1～24 件です。");
        var schema = new FormatSchema(scenario.Formats);
        formats = new(StringComparer.Ordinal);
        foreach (var format in scenario.Formats)
        {
            var expanded = schema.Expand(format);
            if (!format.IsStructure) formats.Add(format.Name, new MessageCodec(expanded.Format));
        }
        states = new(StringComparer.Ordinal);
        foreach (var state in scenario.States)
        {
            if (state == null || !Name(state.Name) || !states.TryAdd(state.Name, state))
                throw new InvalidDataException("状態名が空、長すぎる、または重複しています。");
        }
        Initial = scenario.States[0];
        foreach (var state in scenario.States)
        {
            if (!formats.TryGetValue(state.RequestFormat ?? "", out var request) || state.Rules is not { Count: >= 1 and <= 24 })
                throw new InvalidDataException($"状態「{state.Name}」に受信形式と 1～24 件のルールを設定してください。");
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < state.Rules.Count; i++)
            {
                var rule = state.Rules[i];
                if (rule == null || !Name(rule.Name) || !names.Add(rule.Name) || rule.Match == null ||
                    rule.Reply == null || rule.Rewrite == null || rule.RewriteReply == null ||
                    (rule.Next is { Length: > 0 } && !states.ContainsKey(rule.Next)))
                    throw new InvalidDataException($"状態「{state.Name}」に不正なルールまたは遷移先があります。");
                if (rule.Match.Count == 0 && i != state.Rules.Count - 1)
                    throw new InvalidDataException($"条件なしのルール「{rule.Name}」は状態の末尾に置いてください。");
                request.Normalize(rule.Match, allowLength: true);
                if ((!relay && (rule.Rewrite.Count != 0 || rule.RewriteReply.Count != 0)) ||
                    (relay && rule.Reply.Count != 0) ||
                    (rule.Drop && (!string.IsNullOrEmpty(rule.ReplyFormat) || rule.Rewrite.Count != 0 || rule.Reply.Count != 0)))
                    throw new InvalidDataException($"ルール「{rule.Name}」の操作がノードの種類または無応答と矛盾しています。");
                if (relay) request.Normalize(rule.Rewrite);
                if (string.IsNullOrEmpty(rule.ReplyFormat))
                {
                    if (rule.Reply.Count != 0 || rule.RewriteReply.Count != 0)
                        throw new InvalidDataException($"ルール「{rule.Name}」に応答形式を指定してください。");
                }
                else
                {
                    if (!formats.TryGetValue(rule.ReplyFormat, out var reply))
                        throw new InvalidDataException($"ルール「{rule.Name}」の応答形式が見つかりません。");
                    if (relay) reply.Normalize(rule.RewriteReply);
                    else reply.Encode(rule.Reply);
                }
            }
        }
    }

    public static ScenarioRule Match(ScenarioState state, Dictionary<string, string> values) =>
        state.Rules.FirstOrDefault(r => r.Match.All(kv => values.TryGetValue(kv.Key, out var actual) && actual == kv.Value));

    public static void Patch(Dictionary<string, string> values, Dictionary<string, string> patch)
    {
        foreach (var (key, value) in patch) values[key] = value;
    }
}
