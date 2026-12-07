using System.Globalization;
using System.Net;
using System.Text.Json.Serialization;

namespace ShareFileWatch;

internal sealed record MapMockPort(string Protocol, string Address, int Port, int FrameSize);
internal sealed record MapMockRule(int? ReceivePort, string? PeerAddress, int? PeerPort,
    string State, string Pattern, string Reply, string Next);
internal sealed record MapMockPlan(string Name, MapMockPort[] Ports, MapMockRule[] Rules);

[JsonSerializable(typeof(MapMockPlan))]
internal sealed partial class MapMockJson : JsonSerializerContext;

/// @brief ループバック用受信口と応答規則を検証し、受信口・相手・状態で照合する。
internal sealed class MapMockRules
{
    internal const int MaxFrame = TrafficLab.Format.MaxData;
    internal const int MaxPorts = 16;
    internal const int MaxRules = 64;
    internal const string Initial = "初期";
    internal sealed record Rule(MapMockRule Spec, IPAddress? Peer, byte?[] Pattern, byte[] Reply, int Priority);
    private readonly Rule[] _rules;
    internal IPEndPoint[] Endpoints { get; }

    internal MapMockRules(MapMockPlan plan)
    {
        if (string.IsNullOrWhiteSpace(plan.Name) || plan.Name.Length > 100 ||
            plan.Ports is not { Length: >= 1 and <= MaxPorts } || plan.Rules is not { Length: >= 1 and <= MaxRules })
        {
            throw new InvalidDataException("名前、受信口（1～16）、応答ルール（1～64）を設定してください。");
        }
        Endpoints = plan.Ports.Select(ParseEndpoint).ToArray();
        if (plan.Ports.Select((port, index) => (port.Protocol, Endpoints[index])).Distinct().Count() != Endpoints.Length)
        {
            throw new InvalidDataException("同じ方式・IP・ポートの受信口が重複しています。");
        }
        _rules = plan.Rules.Select(rule => CompileRule(rule, plan.Ports)).OrderByDescending(rule => rule.Priority).ToArray();
        ValidateOverlap(_rules);
    }

    private static IPEndPoint ParseEndpoint(MapMockPort port)
    {
        // 観測元のアドレスをそのままバインドせず、明示された試験用ループバックだけを許可する。
        if (port is null || !IPAddress.TryParse(port.Address, out var address) || !IPAddress.IsLoopback(address) ||
            port.Port is < 1 or > 65535 || port.Protocol is not ("TCP" or "UDP") ||
            port.Protocol == "TCP" && port.FrameSize is < 1 or > MaxFrame)
        {
            throw new InvalidDataException($"受信口にはループバック IP と有効なポートを指定してください。TCP は固定フレーム長（1～{MaxFrame}）も必要です。");
        }
        return new IPEndPoint(address, port.Port);
    }

    private static Rule CompileRule(MapMockRule rule, MapMockPort[] ports)
    {
        IPAddress? peer = null;
        if (rule is null || rule.ReceivePort is < 0 || rule.ReceivePort >= ports.Length ||
            rule.PeerPort is < 1 or > 65535 ||
            rule.PeerAddress is not null && (!IPAddress.TryParse(rule.PeerAddress, out peer) || !IPAddress.IsLoopback(peer)) ||
            string.IsNullOrWhiteSpace(rule.State) || rule.State.Length > 40 ||
            string.IsNullOrWhiteSpace(rule.Next) || rule.Next.Length > 40)
        {
            throw new InvalidDataException("ルールの受信口・相手・状態を確認してください。");
        }
        byte?[] pattern = ParseHex(rule.Pattern, true);
        byte[] reply = ParseHex(rule.Reply, false).Select(value => value!.Value).ToArray();
        if (pattern.All(value => value is null))
        {
            throw new InvalidDataException("要求パターンには固定バイトを1つ以上含めてください。");
        }
        if (!ports.Where((_, index) => rule.ReceivePort is null || rule.ReceivePort == index)
            .Any(port => port.Protocol == "UDP" || port.FrameSize == pattern.Length))
        {
            throw new InvalidDataException("要求パターンが受信口の TCP フレーム長と一致しません。");
        }
        int priority = (rule.ReceivePort.HasValue ? 1 : 0) + (peer is null ? 0 : 2) + (rule.PeerPort.HasValue ? 4 : 0);
        return new(rule, peer, pattern, reply, priority);
    }

    private static byte?[] ParseHex(string hex, bool allowWildcard)
    {
        string compact = string.Concat((hex ?? "").Where(c => !char.IsWhiteSpace(c)));
        if (compact.Length is < 2 or > MaxFrame * 2 || compact.Length % 2 != 0)
        {
            throw new InvalidDataException($"メッセージは1～{MaxFrame}バイトの16進表記で指定してください。");
        }
        var result = new byte?[compact.Length / 2];
        for (int i = 0; i < result.Length; i++)
        {
            var part = compact.AsSpan(i * 2, 2);
            if (allowWildcard && part.SequenceEqual("??"))
            {
                continue;
            }
            if (!byte.TryParse(part, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value))
            {
                throw new InvalidDataException("16進表記を確認してください（?? は要求パターンだけで使用できます）。");
            }
            result[i] = value;
        }
        return result;
    }

    private static void ValidateOverlap(Rule[] rules)
    {
        for (int i = 0; i < rules.Length; i++)
        {
            var a = rules[i];
            foreach (var b in rules.Take(i))
            {
                if (a.Priority == b.Priority && a.Spec.State == b.Spec.State &&
                    a.Spec.ReceivePort == b.Spec.ReceivePort && a.Spec.PeerPort == b.Spec.PeerPort &&
                    Equals(a.Peer, b.Peer) && a.Pattern.Length == b.Pattern.Length &&
                    a.Pattern.Zip(b.Pattern).All(pair => pair.First is null || pair.Second is null || pair.First == pair.Second))
                {
                    throw new InvalidDataException("同じ優先度のルールが同じ要求に一致します。条件を分けてください。");
                }
            }
        }
    }

    internal Rule? Match(int index, IPEndPoint peer, string state, byte[] request)
    {
        foreach (var rule in _rules)
        {
            if (rule.Spec.State == state && rule.Pattern.Length == request.Length &&
                (rule.Spec.ReceivePort is null || rule.Spec.ReceivePort == index) &&
                (rule.Peer is null || rule.Peer.Equals(peer.Address)) &&
                (rule.Spec.PeerPort is null || rule.Spec.PeerPort == peer.Port) &&
                MatchesBytes(rule.Pattern, request))
            {
                return rule;
            }
        }
        return null;
    }

    private static bool MatchesBytes(byte?[] pattern, byte[] request)
    {
        for (int i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] is byte expected && expected != request[i])
            {
                return false;
            }
        }
        return true;
    }
}
