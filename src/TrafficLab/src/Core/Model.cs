using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficLab
{
    internal static class Format
    {
        public const int MaxNodes = 24, MaxLinks = 48, MaxData = 16 * 1024;
        // 構造化メッセージの上限。生データ送信や既存の簡易フレームは MaxData のままにする。
        public const int MaxMessageBytes = 1024 * 1024; // 既定値・一括変換の上限
        public const long MaxConfiguredMessageBytes = 16L * 1024 * 1024 * 1024;
        public static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        public static string Encode(string value) { return Convert.ToBase64String(Utf8.GetBytes(value)); }
        public static string Decode(string value) { return Utf8.GetString(Convert.FromBase64String(value)); }
        public static string Num(int value) { return value.ToString(CultureInfo.InvariantCulture); }
        public static int Int(string value) { return Int32.Parse(value, CultureInfo.InvariantCulture); }
        public static bool Protocol(string value) { return value == "TCP" || value == "UDP" || value == "SNMP" || value == "NTP"; }
        public static bool Service(string kind) { return kind == "SNMP" || kind == "NTP"; }
        public static bool Scripted(string kind) => kind is "Scenario" or "Relay";
        public static bool ValidKind(string kind) { return kind == "Traffic" || kind == "External" || Service(kind) || Scripted(kind); }
        public static void CheckNode(Node node)
        {
            if (node.Kind == "SNMP")
            {
                if (String.IsNullOrWhiteSpace(node.Community) || node.Community.Length > 32 ||
                    node.Community.Any(c => c < 33 || c > 126) || String.IsNullOrWhiteSpace(node.Data) ||
                    node.Data.Length > 64 || node.Data.Any(c => c < 32 || c > 126))
                    throw new ArgumentException("SNMPのコミュニティと sysName には短い半角英数字・記号を指定してください。");
                SnmpOidTable.Validate(node.SnmpOids);
            }
            else if (node.Kind == "NTP")
            {
                if (node.TimeOffset < -86400 || node.TimeOffset > 86400)
                    throw new ArgumentException("時刻の差は ±86400 秒以内にしてください。");
            }
            else if (Scripted(node.Kind))
            {
                if (node.Scenario == null || Utf8.GetByteCount(node.Scenario.ToJson()) > 65536)
                    throw new InvalidDataException("シナリオは UTF-8 で 64 KB 以下にしてください。");
                node.Scenario.Compile(node.Kind == "Relay");
            }
            else if (node.Kind == "Traffic") CheckTransmission(node.Interval, node.Data);
            else if ((node.Executable ?? "").Length > 1024 || (node.Arguments ?? "").Length > 2048 ||
                (node.Executable ?? "").Any(Char.IsControl) || (node.Arguments ?? "").Any(Char.IsControl))
                throw new ArgumentException("実アプリのパス・引数を確認してください。");
        }
        public static void CheckTransmission(int interval, string data)
        {
            if (interval < 100 || interval > 60000 || data == null || Utf8.GetByteCount(data) < 1 || Utf8.GetByteCount(data) > MaxData)
                throw new ArgumentException($"送信周期は100～60000 ms、データはUTF-8で1～{MaxData}バイトにしてください。");
        }
    }

    public sealed class Node
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public int Port { get; set; }
        public int Interval { get; set; }
        public string Data { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public string Kind { get; set; }
        public string Community { get; set; }
        public int TimeOffset { get; set; }
        public List<SnmpOidEntry> SnmpOids { get; set; }
        public ProtocolScenario Scenario { get; set; }
        public bool ReplyOnReceive { get; set; }
        public string Executable { get; set; }
        public string Arguments { get; set; }
        public Node() { Kind = "Traffic"; Community = "public"; }
    }

    public sealed class Link
    {
        public int From { get; set; }
        public int To { get; set; }
        public string Protocol { get; set; }
    }

    [JsonSourceGenerationOptions(MaxDepth = 16)]
    [JsonSerializable(typeof(Topology))]
    internal sealed partial class TopologyJsonContext : JsonSerializerContext { }

    public sealed class Topology
    {
        public int Version { get; set; }
        public List<Node> Nodes { get; set; }
        public List<Link> Links { get; set; }
        public Topology() { Version = 1; Nodes = new List<Node>(); Links = new List<Link>(); }

        public Node NewNode(string kind = "Traffic")
        {
            if (Nodes.Count >= Format.MaxNodes) throw new InvalidOperationException("ノードは最大24個です。");
            int id = Enumerable.Range(1, Format.MaxNodes).First(i => Nodes.All(n => n.Id != i));
            var n0 = new Node { Id = id, Name = "Node " + Format.Num(id), Interval = 1000,
                Data = "sample-" + Format.Num(id), X = 32 + ((id - 1) % 4) * 184, Y = 42 + ((id - 1) / 4) * 104 };
            n0.Kind = kind;
            if (Format.Scripted(kind))
            {
                n0.Name = (kind == "Relay" ? "中継 " : "対向模擬 ") + id;
                n0.Scenario = ProtocolScenario.Example(kind == "Relay");
            }
            if (kind == "External") n0.Name = "実アプリ " + id;
            if (kind == "SNMP") { n0.Name = "SNMP agent " + id; n0.Port = 10161; n0.Data = "test-device-" + id; }
            if (kind == "NTP") { n0.Name = "NTP server " + id; n0.Port = 10123; }
            if (n0.Port != 0 && Nodes.Any(n => n.Kind != "External" && n.Port == n0.Port)) n0.Port = 0;
            Nodes.Add(n0);
            return n0;
        }

        public Link AddLink(int from, int to, string protocol)
        {
            var origin = Nodes.Find(n => n.Id == from);
            var destination = Nodes.Find(n => n.Id == to);
            if (destination != null && Format.Service(destination.Kind)) protocol = destination.Kind;
            if (!ValidLink(origin, destination, protocol))
                throw new InvalidOperationException("実アプリと模擬ノードを接続してください。SNMP・NTPは問い合わせ先です。");
            var known = Links.FirstOrDefault(l => l.From == from && l.To == to && l.Protocol == protocol);
            if (known != null) return known;
            if (origin.Kind == "Relay" && Links.Any(l => l.From == from && l.Protocol == protocol))
                throw new InvalidOperationException("中継先は TCP・UDP ごとに 1 か所までです。");
            if (Links.Count >= Format.MaxLinks) throw new InvalidOperationException("通信線は最大48本です。");
            var link = new Link { From = from, To = to, Protocol = protocol };
            Links.Add(link);
            return link;
        }

        private static bool ValidLink(Node a, Node b, string protocol)
        {
            if (a == null || b == null || a.Id == b.Id || Format.Service(a.Kind) ||
                (a.Kind == "External" && b.Kind == "External") || a.Kind == "Scenario" ||
                (a.Kind == "Relay" && (b.Kind == "Relay" || Format.Service(b.Kind)))) return false;
            return Format.Service(b.Kind) ? protocol == b.Kind : protocol == "TCP" || protocol == "UDP";
        }

        public void Validate(bool forStart = false)
        {
            if (Version != 1 || Nodes == null || Links == null || Nodes.Count > Format.MaxNodes || Links.Count > Format.MaxLinks)
                throw new InvalidDataException("構成ファイルの形式、または件数が正しくありません。");
            var ids = new HashSet<int>();
            var ports = new HashSet<int>();
            foreach (var n in Nodes)
            {
                if (n == null || n.Id < 1 || n.Id > Format.MaxNodes || !ids.Add(n.Id) ||
                    String.IsNullOrWhiteSpace(n.Name) || n.Name.Length > 32 ||
                    n.Name.Any(Char.IsControl) || n.Port < 0 || n.Port > 65535 ||
                    !Format.ValidKind(n.Kind) || (n.Kind != "External" && n.Port != 0 && !ports.Add(n.Port)) || n.X < 0 || n.X > 822 || n.Y < 0 || n.Y > 572)
                    throw new InvalidDataException("ノードの名前・配置・ポートを確認してください。固定ポートは重複できません。");
                Format.CheckNode(n);
            }
            var links = new HashSet<string>();
            foreach (var l in Links)
                if (l == null || l.From == l.To || !ids.Contains(l.From) || !ids.Contains(l.To) ||
                    !ValidLink(Nodes.Find(n => n.Id == l.From), Nodes.Find(n => n.Id == l.To), l.Protocol) || !links.Add(l.From + "/" + l.To + "/" + l.Protocol))
                    throw new InvalidDataException("通信線の接続元、接続先、またはプロトコルが不正です。");
            foreach (var relay in Nodes.Where(n => n.Kind == "Relay"))
            {
                var routes = Links.Where(l => l.From == relay.Id).ToArray();
                if (routes.GroupBy(l => l.Protocol).Any(g => g.Count() > 1))
                    throw new InvalidDataException("中継先は TCP・UDP ごとに 1 か所までです。");
                if (forStart && (routes.Length == 0 || Links.Any(l => l.To == relay.Id && routes.All(r => r.Protocol != l.Protocol))))
                    throw new InvalidDataException($"{relay.Name} の TCP / UDP 中継先を線で指定してください。");
            }
            if (forStart && Links.Any(l => Nodes.Any(n => n.Id == l.To && n.Kind == "External" &&
                (n.Port == 0 || Nodes.Any(m => m.Kind != "External" && m.Port == n.Port)))))
                throw new InvalidDataException("実アプリが受信側の線では、模擬ノードと重ならない固定ポートを指定してください。");
        }

        public static Topology Sample()
        {
            var t = new Topology();
            var a = t.NewNode(); a.Name = "送信側 A"; a.X = 94; a.Y = 218; a.Data = "test-from-A";
            var b = t.NewNode(); b.Name = "処理側 B"; b.X = 405; b.Y = 94; b.Data = "test-from-B"; b.Interval = 1500;
            var c = t.NewNode(); c.Name = "受信側 C"; c.X = 716; c.Y = 218;
            t.AddLink(a.Id, b.Id, "TCP"); t.AddLink(b.Id, a.Id, "UDP");
            t.AddLink(a.Id, c.Id, "UDP"); t.AddLink(b.Id, c.Id, "TCP");
            return t;
        }

        public static Topology MixedSample()
        {
            var t = new Topology();
            var app = t.NewNode("External"); app.X = 92; app.Y = 188;
            var traffic = t.NewNode(); traffic.Name = "TCP / UDP 対向"; traffic.X = 375; traffic.Y = 53; traffic.ReplyOnReceive = true;
            var snmp = t.NewNode("SNMP"); snmp.X = 375; snmp.Y = 188;
            var time = t.NewNode("NTP"); time.X = 375; time.Y = 323;
            t.AddLink(app.Id, traffic.Id, "TCP"); t.AddLink(app.Id, traffic.Id, "UDP");
            t.AddLink(app.Id, snmp.Id, "UDP"); t.AddLink(app.Id, time.Id, "UDP");
            return t;
        }

        public static Topology ScenarioSample()
        {
            var model = new Topology();
            var app = model.NewNode("External"); app.X = 70; app.Y = 155;
            var proxy = model.NewNode("Relay"); proxy.X = 335; proxy.Y = 155;
            var endpoint = model.NewNode("Scenario"); endpoint.X = 600; endpoint.Y = 155;
            foreach (var protocol in new[] { "TCP", "UDP" })
            {
                model.AddLink(app.Id, proxy.Id, protocol);
                model.AddLink(proxy.Id, endpoint.Id, protocol);
            }
            return model;
        }

        internal Topology Snapshot()
        {
            Validate();
            return JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(this, TopologyJsonContext.Default.Topology),
                TopologyJsonContext.Default.Topology) ?? throw new InvalidDataException("構成のコピーに失敗しました。");
        }

        public static Topology Load(string path)
        {
            if (new FileInfo(path).Length > 524288) throw new InvalidDataException("構成ファイルが大きすぎます。");
            var t = JsonSerializer.Deserialize(File.ReadAllText(path, Format.Utf8), TopologyJsonContext.Default.Topology);
            if (t == null) throw new InvalidDataException("構成を読み込めません。");
            t.Validate();
            return t;
        }

        public void Save(string path)
        {
            Validate();
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(this, TopologyJsonContext.Default.Topology);
                if (bytes.Length > 524288) throw new InvalidDataException("構成ファイルが大きすぎます。");
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
