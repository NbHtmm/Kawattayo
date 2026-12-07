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

/// @brief 送受信の観測。受信側で同じ流れをまとめたときは、最後の時刻・合計バイト数・件数を持つ。
internal sealed record MapTraffic(DateTimeOffset Time, int Pid, string Protocol, IPEndPoint Source, IPEndPoint Destination, bool Send, uint Bytes)
{
    internal int Count { get; init; } = 1;
}

internal sealed record MapPin(string Key, IPEndPoint Endpoint, string Protocol, string Status);
internal sealed record MapNode(string Key, string Name, MapProcess? Process, MapPin[] Pins)
{
    internal string? MissingPath { get; init; }
    internal bool Historical { get; init; }
    internal string? Machine { get; init; }
    internal string? MachineLabel { get; init; }
    internal IPAddress? ReplayAddress { get; init; }
    /// @brief 再生で、記録した PC の外（別ホスト）と判断した端点。ライブの remote: の箱と同じ見た目にする。
    internal bool ReplayExternal { get; init; }
}
internal enum MapServer { Unknown, Left, Right }
[Flags]
internal enum MapDataDirection { None = 0, ToRight = 1, ToLeft = 2 }
internal sealed record MapEdge(string Key, string LeftNode, string LeftPin, string RightNode, string RightPin,
    MapServer Server, string Protocol = "TCP", MapDataDirection Data = MapDataDirection.None)
{
    internal bool IsIdle { get; init; }
    internal bool IsHistorical { get; init; }
}
internal sealed record MapGraph(MapNode[] Nodes, MapEdge[] Edges, int Omitted);

/// @brief 実測したソケットだけを図に投影し、未確認の相手やUDPの通信線は作らない。
internal static class CommunicationMap
{
    internal static string PinKey(string protocol, IPEndPoint endpoint) => protocol + " " + endpoint;

    internal static MapGraph Build(MapSnapshot snapshot, IReadOnlySet<int> focus, int maxFlows = 120, IReadOnlyList<MapTraffic>? traffic = null, IReadOnlySet<string>? externalMembers = null)
    {
        var established = snapshot.Sockets.Where(s => s.Protocol == "TCP" && s.State == 5 && s.Remote is not null).Distinct().ToArray();
        var pairs = established.ToLookup(s => (s.Local, s.Remote));
        var listeners = snapshot.Sockets.Where(s => s.Protocol == "TCP" && s.State == 2).ToLookup(s => s.Pid);
        var nodes = new Dictionary<string, MapNode>(StringComparer.Ordinal);
        var pins = new Dictionary<string, Dictionary<string, MapPin>>(StringComparer.Ordinal);
        var edges = new Dictionary<string, MapEdge>(StringComparer.Ordinal);
        var related = focus.ToHashSet();
        int omitted = 0;
        foreach (var source in established.Where(s => focus.Contains(s.Pid) || MatchesExternal(snapshot, s.Remote!.Address, externalMembers))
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
            related.Add(source.Pid);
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
        AddTraffic(snapshot, focus, externalMembers, traffic ?? [], established, maxFlows, nodes, pins, edges, related, ref omitted);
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

    private static void AddTraffic(MapSnapshot snapshot, IReadOnlySet<int> focus, IReadOnlySet<string>? externalMembers,
        IReadOnlyList<MapTraffic> traffic,
        MapSocket[] established, int maxFlows, Dictionary<string, MapNode> nodes,
        Dictionary<string, Dictionary<string, MapPin>> pins, Dictionary<string, MapEdge> edges, HashSet<int> related, ref int omitted)
    {
        var known = edges.Values.ToLookup(e => (e.Protocol, e.LeftPin, e.RightPin));
        var tcpPeers = established.ToLookup(s => (s.Local, s.Remote));
        var udpPeers = snapshot.Sockets.Where(s => s.Protocol == "UDP").ToLookup(s => s.Local.Port);
        foreach (var group in traffic.Where(m => (focus.Contains(m.Pid) ||
                         MatchesExternal(snapshot, (m.Send ? m.Destination : m.Source).Address, externalMembers)) &&
                     snapshot.Processes.TryGetValue(m.Pid, out var p) &&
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
            related.Add(m.Pid);
            if (peer is int other)
            {
                related.Add(other);
            }
        }
    }

    private static bool MatchesExternal(MapSnapshot snapshot, IPAddress address, IReadOnlySet<string>? members) =>
        members is { Count: > 0 } && !IsSameHost(snapshot, address) && members.Contains("remote:" + address);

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
    private MapLayoutPlan? _plan;
    private int _externalLanes = 1;

    /// @brief 配線へ渡す列と行の数。計画がなければ、この PC の 2 列と外部の 1 列。
    internal MapGridShape Shape => _plan is { } plan
        ? new(Math.Max(1, plan.Lanes), Math.Max(1, plan.Lanes), plan.Slots) : new(2 + _externalLanes, 2);

    /// @brief つながり全体から決めた配置を使う。null で、出現順に空きへ置く従来の配置へ戻す。
    internal void UsePlan(MapLayoutPlan? plan)
    {
        _plan = plan;
        _placed.Clear();
    }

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
        // 計画があれば、箱が現れた順に関係なく計画の場所へ置く。
        if (_plan is { } plan)
        {
            return PlacePlanned(graph, plan);
        }
        bool freshLayout = _placed.Count == 0;
        int arrangedRows = 0;
        // 最初の配置と整列では、外部と通信する箱とその相手を、つながりごとにまとめて先に置く。以後の更新では置いた箱を動かさない。
        if (freshLayout && graph.Nodes.Length > 0)
        {
            var arranged = MapClusterLayout.Plan(graph.Nodes,
                graph.Edges.Select(e => new MapLink(e.LeftNode, e.LeftPin, e.RightNode, e.RightPin)), zoned: true);
            _externalLanes = Math.Max(1, arranged.Lanes - 2);
            arrangedRows = arranged.Slots;
            foreach (var (key, place) in arranged.Places)
            {
                _placed[key] = place;
            }
        }
        var occupied = _placed.Values.ToHashSet();
        var neighbors = graph.Edges.Where(e => e.LeftNode != e.RightNode)
            .SelectMany(e => new[] { (Node: e.LeftNode, Peer: e.RightNode), (Node: e.RightNode, Peer: e.LeftNode) })
            .ToLookup(e => e.Node, e => e.Peer, StringComparer.Ordinal);
        int localCount = graph.Nodes.Count(n => !IsRemote(n));
        // 外部の相手に合わせて縦に並べた箱があれば、その行数まではこの PC の箱も近くへ置けるようにする。
        int localRows = Math.Max(Math.Max(1, (localCount + 1) / 2), arrangedRows);
        var ordered = graph.Nodes.Select(n => (Node: n, Remote: IsRemote(n),
                Peers: neighbors[n.Key].Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()))
            .OrderBy(n => n.Remote)
            .ThenByDescending(n => n.Peers.Length)
            .ThenByDescending(n => neighbors[n.Node.Key].Count())
            .ThenBy(n => n.Node.Key, StringComparer.Ordinal).ToArray();
        // つながる相手の多い箱から置く。外部の列は固定し、既存の箱は自動更新では動かさない。
        foreach (var (node, remote, peers) in ordered)
        {
            if (_placed.ContainsKey(node.Key))
            {
                continue;
            }

            var nearby = peers.Where(_placed.ContainsKey).Select(k => _placed[k]).ToArray();
            int centerRow = (localRows - 1) / 2;
            int preferredLane = remote ? 2 : peers.Length > 1 ? 1 : 0;
            var position = Enumerable.Range(0, graph.Nodes.Length + 1)
                .SelectMany(i => remote ? Enumerable.Range(2, _externalLanes).Select(lane => (Lane: lane, Slot: i))
                    : new[] { (Lane: 0, Slot: i), (Lane: 1, Slot: i) })
                .Where(p => !occupied.Contains(p))
                // 行数を抑えた候補の中で、接続先までの横・縦の距離を短くする。
                // 同じ相手への複数ポートはまとめて扱い、特定の相手だけに引っ張られないようにする。
                .OrderBy(p => remote ? 0 : Math.Max(0, p.Slot - localRows + 1))
                .ThenBy(p => nearby.Length > 0
                    ? nearby.Sum(peer => Math.Abs(p.Lane - peer.Lane) * 2 + Math.Abs(p.Slot - peer.Slot))
                    : Math.Abs(p.Slot - (peers.Length > 0 && !remote ? centerRow : 0)))
                .ThenBy(p => p.Lane != preferredLane)
                .ThenBy(p => p.Slot).First();
            occupied.Add(position);
            _placed.Add(node.Key, position);
        }
        if (freshLayout)
        {
            var hub = ordered.FirstOrDefault(n => !n.Remote && n.Peers.Length > 1).Node?.Key;
            ReduceCrossings(graph, ordered.Select(n => n.Node.Key).Where(k => k != hub).ToArray());
        }
        return _placed;
    }

    /// @brief 計画にある箱は計画の場所へ、計画にない箱（上限を超えた端点など）は計画の下の空きへ置く。
    private IReadOnlyDictionary<string, (int Lane, int Slot)> PlacePlanned(MapGraph graph, MapLayoutPlan plan)
    {
        var occupied = _placed.Values.ToHashSet();
        int lanes = Math.Max(1, plan.Lanes);
        int next = 0;
        foreach (var node in graph.Nodes)
        {
            // 置いた箱は動かさない。
            if (_placed.ContainsKey(node.Key))
            {
                continue;
            }
            // 計画の場所が空いていれば、そこへ置く。
            if (plan.Places.TryGetValue(node.Key, out var planned) && occupied.Add(planned))
            {
                _placed.Add(node.Key, planned);
                continue;
            }
            // 計画にない箱、または計画の場所が使われていた箱は、計画より下の行の空きを左から探す。
            (int Lane, int Slot) free;
            do
            {
                free = (next % lanes, plan.Slots + next / lanes);
                next++;
            }
            while (!occupied.Add(free));
            _placed.Add(node.Key, free);
        }
        return _placed;
    }

    /// @brief 枠間を結ぶ線で候補を評価する。実際の配線は配置確定後にピンと障害物を考慮して描く。
    private void ReduceCrossings(MapGraph graph, string[] movable)
    {
        var pairs = graph.Edges.Where(e => e.LeftNode != e.RightNode)
            .Select(e => string.CompareOrdinal(e.LeftNode, e.RightNode) < 0
                ? (A: e.LeftNode, B: e.RightNode) : (A: e.RightNode, B: e.LeftNode))
            .Distinct().ToArray();
        if (pairs.Length < 2)
        {
            return;
        }

        var segments = new ((int Lane, int Slot) A, (int Lane, int Slot) B)[pairs.Length];
        var best = Measure();
        // 全組合せの探索はしない。上限内で配置を入れ替え、交差数→距離の順で改善した結果だけ採用する。
        int remaining = 400;
        for (int sweep = 0; sweep < 3 && remaining > 0; sweep++)
        {
            bool improved = false;
            for (int i = 0; i < movable.Length && remaining > 0; i++)
            {
                for (int j = i + 1; j < movable.Length && remaining > 0; j++)
                {
                    string a = movable[i], b = movable[j];
                    var p = _placed[a];
                    var q = _placed[b];
                    // この PC の箱と外部の箱は、区画をまたいで入れ替えない。
                    if ((p.Lane >= 2) != (q.Lane >= 2))
                    {
                        continue;
                    }
                    remaining--;
                    (_placed[a], _placed[b]) = (q, p);
                    var candidate = Measure();
                    if (candidate.CompareTo(best) < 0)
                    {
                        best = candidate;
                        improved = true;
                    }
                    else
                    {
                        (_placed[a], _placed[b]) = (p, q);
                    }
                }
            }
            if (!improved)
            {
                break;
            }
        }

        (int Crossings, int Length) Measure()
        {
            int length = 0, crossings = 0;
            for (int i = 0; i < pairs.Length; i++)
            {
                var a = _placed[pairs[i].A];
                var b = _placed[pairs[i].B];
                segments[i] = (a, b);
                length += Math.Abs(a.Lane - b.Lane) * 2 + Math.Abs(a.Slot - b.Slot);
                for (int j = 0; j < i; j++)
                {
                    var (c, d) = segments[j];
                    // 同じ箱での合流は交差に数えない。枝の重なりは後段の配線で扱う。
                    if (Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0)
                    {
                        crossings++;
                    }
                }
            }
            return (crossings, length);
        }
    }

    private static int Side((int Lane, int Slot) a, (int Lane, int Slot) b, (int Lane, int Slot) p) =>
        Math.Sign((b.Lane - a.Lane) * (p.Slot - a.Slot) - (b.Slot - a.Slot) * (p.Lane - a.Lane));

    private static bool IsRemote(MapNode node) => node.Key.StartsWith("remote:", StringComparison.Ordinal);
}
