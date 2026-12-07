using System.Net;

namespace ShareFileWatch;

/// @brief 記録を一度索引化し、現在位置まで、または選択範囲全体の接続を描画モデルへ渡す。
internal sealed class MapReplayTopology
{
    private const int PacketKeyCacheLimit = 4096;
    private const int ParticipantLimit = 160;
    internal IReadOnlyList<MapNode> Participants { get; }
    /// @brief 記録全体の通信線が結ぶ箱の組。表示する線の上限とは関係なく、箱の配置を決めるために使う。
    internal IEnumerable<MapLink> Links => _first.Select(flow =>
        new MapLink(flow.Edge.LeftNode, flow.Edge.LeftPin, flow.Edge.RightNode, flow.Edge.RightPin));
    private readonly record struct PacketKey(string Protocol, IPEndPoint Source, IPEndPoint Destination,
        MapReplayOwner? SourceOwner, MapReplayOwner? DestinationOwner, string? Machine);

    private sealed record Endpoint(MapNode Node, MapPin Pin);
    private sealed record Flow(int FirstIndex, MapEdge Edge, Endpoint Left, Endpoint Right, List<int> Positions);
    private sealed record Shape(int Count, Flow? Replacement, MapNode[] Nodes, MapEdge[] Edges, bool Overview);
    private readonly record struct Packet(Flow Flow, MapDataDirection Direction);

    private readonly Packet?[] _packets;
    private readonly Flow[] _first;
    private readonly Dictionary<string, Flow> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _ownedNeighbors = new(StringComparer.Ordinal);
    private Shape? _shape;
    // 記録の中でプロセスと照合できたアドレス（採取した PC や装置のアドレス）。外部の判定に使う。
    private readonly HashSet<IPAddress> _ownedAddresses = [];

    internal MapReplayTopology(MapReplayRow[] rows)
    {
        foreach (var row in rows)
        {
            // プロセスと照合できた側のアドレスは、記録した PC のものとして扱う。
            if (row.SourceOwner is not null && row.Packet.Source is { } owned)
            {
                _ownedAddresses.Add(Normalize(owned.Address));
            }
            if (row.DestinationOwner is not null && row.Packet.Destination is { } target)
            {
                _ownedAddresses.Add(Normalize(target.Address));
            }
        }
        var first = new List<Flow>();
        var packetKeys = new Dictionary<PacketKey, Packet>();
        _packets = new Packet?[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.Packet.Source is not { } source || row.Packet.Destination is not { } destination) continue;
            var packetKey = new PacketKey(row.Packet.Protocol, source, destination, row.SourceOwner, row.DestinationOwner, row.Machine);
            if (!packetKeys.TryGetValue(packetKey, out var packet))
            {
                packet = IndexPacket(i, row, first);
                // 同じ通信が連続する記録では、文字列のフローIDを各パケットで再生成しない。
                if (packetKeys.Count < PacketKeyCacheLimit) packetKeys.Add(packetKey, packet);
            }
            packet.Flow.Positions.Add(i);
            _packets[i] = packet;
        }
        _first = first.ToArray();
        Participants = _first.SelectMany(flow => new[] { flow.Left, flow.Right })
            .DistinctBy(endpoint => endpoint.Node.Key, StringComparer.Ordinal)
            .Take(ParticipantLimit).Select(endpoint => endpoint.Node with { Pins = [endpoint.Pin] }).ToArray();
    }

    private Packet IndexPacket(int index, MapReplayRow row, List<Flow> first)
    {
        string key = row.FlowKey;
        if (!_byKey.TryGetValue(key, out var flow))
        {
            flow = CreateFlow(index, key, row);
            _byKey.Add(key, flow);
            first.Add(flow);
            RememberOwnedNeighbor(flow.Left.Node, flow.Right.Node);
            RememberOwnedNeighbor(flow.Right.Node, flow.Left.Node);
        }
        return new(flow, Direction(flow, row));
    }

    private void RememberOwnedNeighbor(MapNode node, MapNode other)
    {
        // 最初の相手を固定することで、別の通信を再生しても配置を動かさない。
        if (node.Machine is null && other.Machine is not null)
        {
            _ownedNeighbors.TryAdd(node.Key, other.Key);
        }
    }

    internal string? OwnedNeighbor(string nodeKey) => _ownedNeighbors.GetValueOrDefault(nodeKey);

    internal string? FlowAt(int index) =>
        index >= 0 && index < _packets.Length ? _packets[index]?.Flow.Edge.Key : null;

    internal int? FindNearest(string key, int index)
    {
        if (!_byKey.TryGetValue(key, out var flow)) return null;
        var positions = flow.Positions;
        int at = positions.BinarySearch(index);
        if (at >= 0) return positions[at];
        int next = ~at;
        if (next == 0) return positions[0];
        if (next == positions.Count) return positions[^1];
        return index - positions[next - 1] <= positions[next] - index ? positions[next - 1] : positions[next];
    }

    internal MapGraph ObserveThrough(int index, int limit = 42, bool overview = false)
    {
        if (index < 0 || index >= _packets.Length) return new([], [], 0);
        // 全体表示の接続一式は固定し、再生位置では現在の線だけを強調する。
        int observed = overview ? _first.Length : CountThrough(index);
        int visible = Math.Min(observed, Math.Max(1, limit));
        Packet? current = _packets[index];
        Flow? replacement = null;
        if (current is { } active && visible != 0 && active.Flow.FirstIndex > _first[visible - 1].FirstIndex)
            replacement = active.Flow;
        // 同じ接続を表示している間は、端点・ポートを作り直さない。矢印だけ差し替える。
        if (_shape is not { } shape || shape.Count != visible || shape.Overview != overview || !ReferenceEquals(shape.Replacement, replacement))
            _shape = shape = BuildShape(visible, replacement, overview);
        if (current is not { } selected) return new(shape.Nodes, shape.Edges, observed - visible);
        var edges = (MapEdge[])shape.Edges.Clone();
        int slot = Array.IndexOf(edges, selected.Flow.Edge);
        if (slot >= 0) edges[slot] = edges[slot] with { Data = selected.Direction };
        return new(shape.Nodes, edges, observed - visible);
    }

    private int CountThrough(int index)
    {
        int low = 0;
        int high = _first.Length;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            // 直前までに出現した線の範囲だけを選ぶ。
            if (_first[mid].FirstIndex <= index)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }
        return low;
    }

    private Shape BuildShape(int count, Flow? replacement, bool overview)
    {
        var nodes = new Dictionary<string, (MapNode, Dictionary<string, MapPin>)>(StringComparer.Ordinal);
        var edges = new MapEdge[count];
        for (int i = 0; i < count; i++)
        {
            // 上限外でも、現在のパケットの線だけは末尾と入れ替えて表示する。
            Flow flow = i == count - 1 && replacement is not null ? replacement : _first[i];
            edges[i] = flow.Edge;
            Add(flow.Left);
            Add(flow.Right);
        }
        // 混雑時の配線上限で線を省いても、箱は従来の上限まで配置に残す。
        if (overview)
        {
            foreach (var node in Participants)
            {
                nodes.TryAdd(node.Key, (node, new(StringComparer.Ordinal)));
            }
        }
        var result = nodes.Values.Select(node => node.Item1 with { Pins = node.Item2.Values.ToArray() }).ToArray();
        return new(count, replacement, result, edges, overview);

        void Add(Endpoint endpoint)
        {
            if (!nodes.TryGetValue(endpoint.Node.Key, out var value))
                nodes.Add(endpoint.Node.Key, value = (endpoint.Node, new(StringComparer.Ordinal)));
            value.Item2.TryAdd(endpoint.Pin.Key, endpoint.Pin);
        }
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// @brief 記録した PC の外（別ホスト）の端点か。プロセスの照合が一つもない記録では判断できないため false を返す。
    private bool IsExternal(MapReplayOwner? owner, IPAddress address) =>
        owner is null && _ownedAddresses.Count > 0 && !MapReplayRow.HostLocal(address) && !_ownedAddresses.Contains(Normalize(address));

    private Flow CreateFlow(int index, string key, MapReplayRow row)
    {
        var packet = row.Packet;
        var left = CreateEndpoint(row.SourceKey, row.SourceLabel, row.SourceOwner, packet.Source!, packet.Protocol);
        var right = CreateEndpoint(row.DestinationKey, row.DestinationLabel, row.DestinationOwner, packet.Destination!, packet.Protocol);
        // 逆方向のパケットを選んでも箱とピンの向きを固定する。
        if (string.CompareOrdinal(left.Node.Key + "/" + left.Pin.Key, right.Node.Key + "/" + right.Pin.Key) > 0)
            (left, right) = (right, left);
        return new(index, new(key, left.Node.Key, left.Pin.Key, right.Node.Key, right.Pin.Key, MapServer.Unknown, packet.Protocol),
            left, right, []);
    }

    private Endpoint CreateEndpoint(string endpointKey, string label, MapReplayOwner? owner, IPEndPoint endpoint, string protocol)
    {
        MapProcess? process = owner is null ? null : new(owner.Pid, owner.Name, owner.Path, owner.Started);
        string caption = owner?.Name ?? label;
        return new(new("replay:" + endpointKey, caption, process, [])
            { Machine = owner?.Machine, MachineLabel = owner?.MachineLabel, ReplayAddress = owner is null ? endpoint.Address : null,
              ReplayExternal = IsExternal(owner, endpoint.Address) },
            new(CommunicationMap.PinKey(protocol, endpoint), endpoint, protocol, "記録で観測"));
    }

    private static MapDataDirection Direction(Flow flow, MapReplayRow row)
    {
        bool left = flow.Left.Pin.Endpoint.Equals(row.Packet.Source);
        if (left && flow.Right.Pin.Endpoint.Equals(row.Packet.Source))
            left = flow.Left.Node.Key == "replay:" + row.SourceKey;
        return left ? MapDataDirection.ToRight : MapDataDirection.ToLeft;
    }
}
