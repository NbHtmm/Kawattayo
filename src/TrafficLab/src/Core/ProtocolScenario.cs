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
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool IsHeader { get; set; }
    public int Bits { get; set; } = 8;
    public int Bytes { get; set; }
    public string LengthFrom { get; set; }
    public bool LittleEndian { get; set; }
    public string Structure { get; set; }
    public string WhenField { get; set; }
    public string WhenEquals { get; set; }
    [JsonIgnore] internal (string Field, string EqualsValue)[] Conditions { get; set; } = [];
}

public sealed class MessageFormat
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ProtocolNames Names { get; set; }
    public string Name { get; set; }
    public List<MessageField> Fields { get; set; } = new();
    public bool IsStructure { get; set; }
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
