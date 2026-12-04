using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficLab;

internal sealed class NodeDestination
{
    public string Protocol { get; set; }
    public string Address { get; set; } = "127.0.0.1";
    public int Port { get; set; }
    public bool Raw { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ManualOnly { get; set; }
    public string Community { get; set; }
}

/// @brief このファイルだけで起動に必要な設定とメッセージ定義・シーケンスを完結させる。
internal sealed class NodeConfiguration
{
    internal const string FileName = "node.json";

    internal static string InDirectory(string directory) => Path.Combine(Path.GetFullPath(directory), FileName);

    public int Version { get; set; }
    public string Name { get; set; }
    public string Kind { get; set; }
    public string ListenAddress { get; set; } = "127.0.0.1";
    public int ListenPort { get; set; }
    public int? TcpListenPort { get; set; }
    public int? UdpListenPort { get; set; }
    public bool RawTcp { get; set; }
    public int IntervalMs { get; set; } = 1000;
    public string Data { get; set; }
    public bool ReplyOnReceive { get; set; }
    public string Community { get; set; }
    public int TimeOffsetSeconds { get; set; }
    public List<SnmpOidEntry> SnmpOids { get; set; }
    public ProtocolScenario Scenario { get; set; }
    public List<NodeDestination> Destinations { get; set; } = new();

    internal static NodeConfiguration FromNode(Node node, bool rawTcp) => new()
    {
        Version = 1, Name = node.Name, Kind = node.Kind, ListenPort = node.Port, RawTcp = rawTcp,
        IntervalMs = node.Interval, Data = node.Kind is "Traffic" or "SNMP" ? node.Data : null,
        ReplyOnReceive = node.ReplyOnReceive, Community = node.Kind == "SNMP" ? node.Community : null,
        TimeOffsetSeconds = node.TimeOffset, SnmpOids = node.SnmpOids, Scenario = node.Scenario
    };

    internal static bool UsesRawTcp(Topology topology, Node node) =>
        Format.Scripted(node.Kind) || (node.Kind == "Traffic" && node.ReplyOnReceive) || topology.Links.Any(link =>
            link.To == node.Id && ((link.Protocol == "TCP" && topology.Nodes.Any(n => n.Id == link.From && n.Kind == "External"))
                || (node.Kind == "Traffic" && topology.Nodes.Any(n => n.Id == link.From && n.Kind == "Relay"))));

    internal static NodeDestination ToDestination(string protocol, Node dest, int port, bool raw) => new()
    {
        Protocol = protocol, Port = port, Raw = raw,
        Community = protocol == "SNMP" ? dest.Community : null
    };

    internal static NodeConfiguration Export(Topology topology, Node node, Func<Node, string, int> getPort)
    {
        topology.Validate();
        var config = FromNode(node, UsesRawTcp(topology, node));
        foreach (var link in topology.Links.Where(link => link.From == node.Id))
        {
            var dest = topology.Nodes.Single(n => n.Id == link.To);
            var port = getPort(dest, link.Protocol);
            if (port == 0)
                throw new InvalidDataException($"「{dest.Name}」のポートが未定です。固定ポートを設定するか、全ノード起動後に書き出してください。");
            config.Destinations.Add(ToDestination(link.Protocol, dest, port, dest.Kind == "External" || UsesRawTcp(topology, dest)));
        }
        config.Validate();
        return config;
    }

    internal static IPAddress Address(string value)
    {
        // 既定はループバック。別PCの試験には、ワイルドカードではなく対象のIPv4を明示する。
        if (!IPAddress.TryParse(value, out var address) || address.AddressFamily != AddressFamily.InterNetwork ||
            address.ToString() != value || address.GetAddressBytes()[0] is 0 or >= 224)
            throw new InvalidDataException("待ち受けと接続先には、明示的なユニキャスト IPv4 アドレスを指定してください。");
        return address;
    }

    internal int PortFor(string protocol) => (protocol == "TCP" ? TcpListenPort : UdpListenPort) ?? ListenPort;

    internal void Validate(bool preparing = false)
    {
        if (Version != 1 || !Format.ValidKind(Kind) || Kind == "External" || ListenPort is < 0 or > 65535 ||
            TcpListenPort is < 0 or > 65535 || UdpListenPort is < 0 or > 65535 ||
            string.IsNullOrWhiteSpace(Name) || Name.Length > 32 || Name.Any(char.IsControl) ||
            Destinations == null || Destinations.Count > Format.MaxLinks)
            throw new InvalidDataException("ノード設定の種類・名前・ポートまたはバージョンが正しくありません。");
        Address(ListenAddress);
        Format.CheckNode(ToNode());
        var automatic = Destinations.Where(d => d?.ManualOnly != true).ToArray();
        if (Kind == "Relay" && ((!preparing && automatic.Length == 0) || automatic.GroupBy(x => x?.Protocol).Any(g => g.Count() > 1)))
            throw new InvalidDataException("中継先を TCP・UDP ごとに 1 か所まで指定してください。");
        var distinct = new HashSet<(string, string, int)>();
        foreach (var dest in Destinations)
        {
            if (dest == null || !Format.Protocol(dest.Protocol) || dest.Port is < 1 or > 65535 ||
                (dest.ManualOnly && Format.Service(dest.Protocol)) ||
                (!dest.ManualOnly && Kind != "Traffic" && (Kind != "Relay" || Format.Service(dest.Protocol))) ||
                !distinct.Add((dest.Protocol, dest.Address, dest.Port)) ||
                (dest.Address == ListenAddress && dest.Port == PortFor(dest.Protocol)) ||
                (dest.Protocol == "SNMP" && (string.IsNullOrWhiteSpace(dest.Community) ||
                    dest.Community.Length > 32 || dest.Community.Any(c => c < 33 || c > 126))))
                throw new InvalidDataException("接続先のプロトコル・ポート・SNMPコミュニティを確認してください。");
            Address(dest.Address);
        }
    }

    internal Node ToNode() => new()
    {
        Kind = Kind, Name = Name, Port = ListenPort, Interval = IntervalMs, Data = Data,
        Community = Community, TimeOffset = TimeOffsetSeconds, SnmpOids = SnmpOids, Scenario = Scenario,
        ReplyOnReceive = ReplyOnReceive
    };

    internal IEnumerable<string> SetupCommands()
    {
        foreach (var destination in Destinations.Where(d => !d.ManualOnly))
            yield return RouteCommand(Kind, destination);
        if (Format.Service(Kind))
            yield return $"SERVICE {Format.Encode(Kind == "SNMP" ? Community : "public")} {Format.Num(TimeOffsetSeconds)}";
        if (Kind == "Traffic" && ReplyOnReceive)
            yield return "REPLY 1";
        if (Kind == "SNMP" && SnmpOids != null)
            yield return "OIDS " + SnmpOidTable.Encode(SnmpOids);
        if (Format.Scripted(Kind))
            yield return "SCENARIO " + Format.Encode(Scenario.ToJson());
    }

    internal static string RouteCommand(string kind, NodeDestination d) => kind == "Relay"
        ? $"ROUTE {d.Protocol} {Format.Num(d.Port)} {d.Address}"
        : $"LINK {d.Protocol} {Format.Num(d.Port)} {(d.Raw ? "raw" : "framed")} {(d.Community == null ? "-" : Format.Encode(d.Community))} {d.Address}";

    internal static string SetCommand(string kind, int interval, string data, bool paused, int id) =>
        $"SET {Format.Num(interval)} {(paused ? "1" : "0")} {Format.Encode(kind == "NTP" || Format.Scripted(kind) ? "-" : data)} {Format.Num(id)}";

    private static readonly NodeConfigurationJsonContext Json = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
        MaxDepth = 20,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    });

    internal string ToJson(bool preparing = false)
    {
        Validate(preparing);
        return JsonSerializer.Serialize(this, Json.NodeConfiguration);
    }

    internal void Save(string path, bool preparing = false)
    {
        string json = ToJson(preparing);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew))
            using (var writer = new StreamWriter(stream, Format.Utf8))
                writer.Write(json);
            File.Move(tmp, path, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    internal static NodeConfiguration Load(string path, bool preparing = false)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 524288) throw new InvalidDataException("ノード設定は 512 KB 以下にしてください。");
        using var reader = new StreamReader(file, Format.Utf8);
        var config = JsonSerializer.Deserialize(reader.ReadToEnd(), Json.NodeConfiguration)
            ?? throw new InvalidDataException("ノード設定が空です。");
        config.Validate(preparing);
        return config;
    }
}

[JsonSerializable(typeof(NodeConfiguration))]
internal sealed partial class NodeConfigurationJsonContext : JsonSerializerContext { }
