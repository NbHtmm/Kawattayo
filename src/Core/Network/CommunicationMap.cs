using System.Net;

namespace ShareFileWatch;

/// @brief OSが報告した通信口。待ち受けと成立済みの通信を混同しない。
internal sealed record MapSocket(int Pid, string Protocol, IPEndPoint Local, IPEndPoint? Remote, int State);

/// @brief ローカルのプロセス箱を識別する。PID単独では再利用を区別できない。
internal sealed record MapProcess(int Pid, string Name, string? Path, long Started)
{
    internal string Key => $"process:{Pid}:{Started}";
}

internal sealed record MapSnapshot(DateTimeOffset Observed, MapSocket[] Sockets,
    IReadOnlyDictionary<int, MapProcess> Processes, string[] Gateways, bool Incomplete)
{
    internal IReadOnlySet<IPAddress> LocalAddresses { get; init; } = new HashSet<IPAddress>();
}

internal sealed record MapTraffic(DateTimeOffset Time, int Pid, string Protocol, IPEndPoint Source, IPEndPoint Destination, bool Send, uint Bytes);

internal sealed record MapPin(string Key, IPEndPoint Endpoint, string Protocol, string Status);
internal sealed record MapNode(string Key, string Name, MapProcess? Process, MapPin[] Pins);
internal enum MapServer { Unknown, Left, Right }
[Flags]
internal enum MapDataDirection { None = 0, ToRight = 1, ToLeft = 2 }
internal sealed record MapEdge(string Key, string LeftNode, string LeftPin, string RightNode, string RightPin,
    MapServer Server, string Protocol = "TCP", MapDataDirection Data = MapDataDirection.None);
internal sealed record MapGraph(MapNode[] Nodes, MapEdge[] Edges, int Omitted);

/// @brief 実測したソケットだけを図に投影し、未確認の相手やUDPの通信線は作らない。
internal static class CommunicationMap
{
    internal static string PinKey(string protocol, IPEndPoint endpoint) => protocol + " " + endpoint;

    internal static MapGraph Build(MapSnapshot snapshot, IReadOnlySet<int> focus, int maxFlows = 120, IReadOnlyList<MapTraffic>? traffic = null)
    {
        var established = snapshot.Sockets.Where(s => s.Protocol == "TCP" && s.State == 5 && s.Remote is not null).Distinct().ToArray();
        var pairs = established.ToLookup(s => (s.Local, s.Remote));
        var listeners = snapshot.Sockets.Where(s => s.Protocol == "TCP" && s.State == 2).ToLookup(s => s.Pid);
        var nodes = new Dictionary<string, MapNode>(StringComparer.Ordinal);
        var pins = new Dictionary<string, Dictionary<string, MapPin>>(StringComparer.Ordinal);
        var edges = new Dictionary<string, MapEdge>(StringComparer.Ordinal);
        var related = focus.ToHashSet();
        int omitted = 0;
        foreach (var source in established.Where(s => focus.Contains(s.Pid))
                     .OrderBy(s => s.Pid).ThenBy(s => s.Local.ToString(), StringComparer.Ordinal)
                     .ThenBy(s => s.Remote!.ToString(), StringComparer.Ordinal))
        {
            var remote = source.Remote!;
            bool sameHost = IsSameHost(snapshot, remote.Address);
            var matches = pairs[(remote, source.Local)].Take(2).ToArray();
            int? peer = matches.Length == 1 && snapshot.Processes.ContainsKey(matches[0].Pid) ? matches[0].Pid : null;
            var left = ProcessNode(snapshot, source.Pid);
            var right = peer is int peerPid ? ProcessNode(snapshot, peerPid) :
                new MapNode((sameHost ? "unknown:" : "remote:") + remote.Address,
                    sameHost ? "PC内・相手不明" : remote.Address.ToString(), null, []);
            var a = PinKey("TCP", source.Local);
            var b = PinKey("TCP", remote);
            string keyA = left.Key + "/" + a;
            string keyB = right.Key + "/" + b;
            bool reverse = string.CompareOrdinal(keyA, keyB) > 0;
            string key = reverse ? keyB + "|" + keyA : keyA + "|" + keyB;
            if (edges.ContainsKey(key))
            {
                continue;
            }
            if (edges.Count >= maxFlows)
            {
                omitted++;
                continue;
            }
            if (peer is int pid)
            {
                related.Add(pid);
            }
            AddPin(nodes, pins, left, new(a, source.Local, "TCP", "接続中"));
            AddPin(nodes, pins, right, new(b, remote, "TCP", "接続中"));
            bool leftListens = Listens(listeners[source.Pid], source.Local);
            bool rightListens = peer is int other && Listens(listeners[other], remote);
            // 待ち受けから推定できるのは役割であり、データが流れた向きではない。
            var server = leftListens == rightListens ? MapServer.Unknown : leftListens ? MapServer.Left : MapServer.Right;
            edges[key] = new(key, left.Key, a, right.Key, b, server);
        }
        AddTraffic(snapshot, focus, traffic ?? [], established, maxFlows, nodes, pins, edges, related, ref omitted);
        // 選んだプロセスは、成立した接続がなくても箱を表示する。
        foreach (int pid in related.Order())
        {
            var node = ProcessNode(snapshot, pid);
            nodes.TryAdd(node.Key, node);
            foreach (var s in snapshot.Sockets.Where(s => s.Pid == pid && (s.State == 2 || s.Protocol == "UDP")))
            {
                AddPin(nodes, pins, node, new(PinKey(s.Protocol, s.Local), s.Local, s.Protocol,
                    s.Protocol == "UDP" ? "バインド済み・通信未観測" : "待ち受け"));
            }
        }
        return new(nodes.Values.Select(n => n with
        {
            Pins = pins.TryGetValue(n.Key, out var p) ? p.Values.ToArray() : []
        }).ToArray(), edges.Values.ToArray(), omitted);
    }

    private static void AddTraffic(MapSnapshot snapshot, IReadOnlySet<int> focus, IReadOnlyList<MapTraffic> traffic,
        MapSocket[] established, int maxFlows, Dictionary<string, MapNode> nodes,
        Dictionary<string, Dictionary<string, MapPin>> pins, Dictionary<string, MapEdge> edges, HashSet<int> related, ref int omitted)
    {
        var known = edges.Values.ToLookup(e => (e.Protocol, e.LeftPin, e.RightPin));
        var tcpPeers = established.ToLookup(s => (s.Local, s.Remote));
        var udpPeers = snapshot.Sockets.Where(s => s.Protocol == "UDP").ToLookup(s => s.Local.Port);
        foreach (var group in traffic.Where(m => focus.Contains(m.Pid) && snapshot.Processes.TryGetValue(m.Pid, out var p) &&
                     p.Started != 0 && m.Time.UtcTicks >= p.Started)
                     .GroupBy(m => (m.Pid, m.Protocol, m.Source, m.Destination, m.Send)))
        {
            var m = group.Key;
            var local = m.Send ? m.Source : m.Destination;
            var remote = m.Send ? m.Destination : m.Source;
            var left = ProcessNode(snapshot, m.Pid);
            var a = PinKey(m.Protocol, local);
            var b = PinKey(m.Protocol, remote);
            var forward = known[(m.Protocol, a, b)].FirstOrDefault(e => e.LeftNode == left.Key);
            var backward = known[(m.Protocol, b, a)].FirstOrDefault(e => e.RightNode == left.Key);
            if ((forward ?? backward) is { } knownEdge)
            {
                var direction = (m.Send == (forward is not null)) ? MapDataDirection.ToRight : MapDataDirection.ToLeft;
                var current = edges[knownEdge.Key];
                edges[current.Key] = current with { Data = current.Data | direction };
                continue;
            }

            // ソケットが一意でないとき、別のプロセスを相手と断定しない。
            bool sameHost = IsSameHost(snapshot, remote.Address);
            var peerCandidates = m.Protocol == "TCP" ? tcpPeers[(remote, local)] :
                udpPeers[remote.Port].Where(s => MatchesBind(s.Local, remote));
            int[] owners = sameHost ? peerCandidates.Select(s => s.Pid).Distinct().Take(2).ToArray() : [];
            int? peer = owners.Length == 1 && snapshot.Processes.TryGetValue(owners[0], out var process) &&
                process.Started != 0 && group.All(x => x.Time.UtcTicks >= process.Started) ? owners[0] : null;
            var right = peer is int pid ? ProcessNode(snapshot, pid) :
                new MapNode((sameHost ? "unknown:" : "remote:") + remote.Address,
                    sameHost ? "PC内・相手不明" : remote.Address.ToString(), null, []);
            string keyA = left.Key + "/" + a;
            string keyB = right.Key + "/" + b;
            string key = string.CompareOrdinal(keyA, keyB) > 0 ? keyB + "|" + keyA : keyA + "|" + keyB;
            if (!edges.TryGetValue(key, out var edge))
            {
                if (edges.Count >= maxFlows)
                {
                    omitted++;
                    continue;
                }
                edge = new(key, left.Key, a, right.Key, b, MapServer.Unknown, m.Protocol);
            }
            bool localIsLeft = edge.LeftNode == left.Key && edge.LeftPin == a;
            edges[key] = edge with { Data = edge.Data | (m.Send == localIsLeft ? MapDataDirection.ToRight : MapDataDirection.ToLeft) };
            AddPin(nodes, pins, left, new(a, local, m.Protocol, "通信を観測"));
            AddPin(nodes, pins, right, new(b, remote, m.Protocol, peer is null && sameHost ? "相手のEXEは未特定" : "通信を観測"));
            if (peer is int other)
            {
                related.Add(other);
            }
        }
    }

    /// @brief ループバックと自分のNICに割り当てられたアドレスをローカルとして扱う。
    private static bool IsSameHost(MapSnapshot snapshot, IPAddress address)
    {
        var normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return IPAddress.IsLoopback(normalized) || snapshot.LocalAddresses.Contains(normalized);
    }

    private static bool MatchesBind(IPEndPoint binding, IPEndPoint actual) =>
        binding.Port == actual.Port && (binding.Address.Equals(actual.Address) ||
        (binding.AddressFamily == actual.AddressFamily &&
            (binding.Address.Equals(IPAddress.Any) || binding.Address.Equals(IPAddress.IPv6Any))));

    private static bool Listens(IEnumerable<MapSocket> sockets, IPEndPoint endpoint) =>
        sockets.Any(s => MatchesBind(s.Local, endpoint));

    private static MapNode ProcessNode(MapSnapshot snapshot, int pid)
    {
        var process = snapshot.Processes.GetValueOrDefault(pid) ?? new(pid, $"PID {pid}", null, 0);
        return new(process.Key, process.Name, process, []);
    }

    private static void AddPin(Dictionary<string, MapNode> nodes, Dictionary<string, Dictionary<string, MapPin>> pins,
        MapNode node, MapPin pin)
    {
        nodes.TryAdd(node.Key, node);
        if (!pins.TryGetValue(node.Key, out var list))
        {
            pins[node.Key] = list = new(StringComparer.Ordinal);
        }
        list.TryAdd(pin.Key, pin);
    }
}

/// @brief 通信行の並びに依存せず、既存の箱の位置を残す。領域ごとに空いた位置を再利用する。
internal sealed class CommunicationMapLayout
{
    private readonly Dictionary<string, (int Lane, int Slot)> _placed = new(StringComparer.Ordinal);

    internal IReadOnlyDictionary<string, (int Lane, int Slot)> Place(MapGraph graph, bool reset = false)
    {
        if (reset)
        {
            _placed.Clear();
        }
        var keys = graph.Nodes.Select(n => n.Key).ToHashSet(StringComparer.Ordinal);
        foreach (string stale in _placed.Keys.Where(k => !keys.Contains(k)).ToArray())
        {
            _placed.Remove(stale);
        }
        var occupied = _placed.Values.ToHashSet();
        var degree = graph.Edges.SelectMany(e => new[] { e.LeftNode, e.RightNode }).ToLookup(k => k);
        foreach (var node in graph.Nodes.OrderByDescending(n => degree[n.Key].Count()).ThenBy(n => n.Key, StringComparer.Ordinal))
        {
            if (_placed.ContainsKey(node.Key))
            {
                continue;
            }
            bool remote = node.Key.StartsWith("remote:", StringComparison.Ordinal);
            bool listener = graph.Edges.Any(e => (e.RightNode == node.Key && e.Server == MapServer.Right) ||
                (e.LeftNode == node.Key && e.Server == MapServer.Left));
            int preferred = remote ? 2 : listener ? 1 : 0;
            var nearby = graph.Edges.Where(e => e.LeftNode == node.Key || e.RightNode == node.Key)
                .Select(e => e.LeftNode == node.Key ? e.RightNode : e.LeftNode)
                .Where(_placed.ContainsKey).Select(k => _placed[k].Slot).Order().ToArray();
            int row = nearby.Length == 0 ? 0 : nearby[nearby.Length / 2];
            var position = Enumerable.Range(0, graph.Nodes.Length + 1)
                .SelectMany(i => remote ? new[] { (Lane: 2, Slot: i) } :
                    new[] { (Lane: preferred, Slot: i), (Lane: 1 - preferred, Slot: i) })
                .Where(p => !occupied.Contains(p))
                .OrderBy(p => Math.Abs(p.Slot - row) * 3 + (p.Lane == preferred ? 0 : 2))
                .ThenBy(p => p.Slot).First();
            var (lane, slot) = position;
            occupied.Add(position);
            _placed.Add(node.Key, (lane, slot));
        }
        return _placed;
    }
}
