using System.Net;

namespace ShareFileWatch;

/// @brief 選択した時点までに記録された接続を、ライブ描画と共通のグラフに変換する。
internal sealed class MapReplayTopology
{
    private readonly MapReplayRow[] _rows;
    private readonly (int Index, MapReplayRow Row)[] _first;

    internal MapReplayTopology(MapReplayRow[] rows)
    {
        _rows = rows;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var first = new List<(int, MapReplayRow)>();
        for (int i = 0; i < rows.Length; i++)
        {
            string key = rows[i].FlowKey;
            if (key.Length != 0 && keys.Add(key)) first.Add((i, rows[i]));
        }
        _first = first.ToArray();
    }

    internal MapGraph ObserveThrough(int index, int limit = 42)
    {
        if (index < 0 || index >= _rows.Length) return new([], [], 0);
        int low = 0;
        int high = _first.Length;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (_first[mid].Index <= index) low = mid + 1;
            else high = mid;
        }
        int visible = Math.Min(low, Math.Max(1, limit));
        var samples = _first.Take(visible).Select(item => item.Row).ToList();
        var current = _rows[index];
        string currentKey = current.FlowKey;
        if (currentKey.Length != 0 && samples.All(row => row.FlowKey != currentKey))
        {
            // 上限外でも選択パケットの線を必ず表示する。
            if (samples.Count == visible && visible != 0) samples.RemoveAt(visible - 1);
            samples.Add(current);
        }
        var nodes = new Dictionary<string, MapNode>(StringComparer.Ordinal);
        var pins = new Dictionary<string, Dictionary<string, MapPin>>(StringComparer.Ordinal);
        var edges = new List<MapEdge>();
        foreach (var sample in samples)
        {
            string key = sample.FlowKey;
            bool selected = key == currentKey;
            var row = selected ? current : sample;
            var packet = row.Packet;
            string a = Add(row.SourceKey, row.SourceLabel, row.SourceOwner, packet.Source!, packet.Protocol);
            string b = Add(row.DestinationKey, row.DestinationLabel, row.DestinationOwner, packet.Destination!, packet.Protocol);
            string left = "replay:" + row.SourceKey;
            string right = "replay:" + row.DestinationKey;
            // 受信と送信の表示でピンの配置が反転しないよう、端点順を固定する。
            bool reverse = string.CompareOrdinal(left + "/" + a, right + "/" + b) > 0;
            var edge = reverse ? new MapEdge(key, right, b, left, a, MapServer.Unknown, packet.Protocol) :
                new MapEdge(key, left, a, right, b, MapServer.Unknown, packet.Protocol);
            if (selected) edge = edge with { Data = reverse ? MapDataDirection.ToLeft : MapDataDirection.ToRight };
            edges.Add(edge);
        }
        return new(nodes.Values.Select(node => node with { Pins = pins[node.Key].Values.ToArray() }).ToArray(),
            edges.ToArray(), low - edges.Count);

        string Add(string endpointKey, string label, MapReplayOwner? owner, IPEndPoint endpoint, string protocol)
        {
            string key = "replay:" + endpointKey;
            if (!pins.TryGetValue(key, out var byPin))
            {
                MapProcess? process = owner is null ? null : new(owner.Pid, owner.Name, owner.Path, owner.Started);
                string caption = owner?.Name ?? label;
                if (owner is { Machine: { } machine }) caption = $"PC {machine} / {caption}";
                nodes.Add(key, new(key, caption, process, []));
                pins.Add(key, byPin = new(StringComparer.Ordinal));
            }
            string id = CommunicationMap.PinKey(protocol, endpoint);
            byPin.TryAdd(id, new(id, endpoint, protocol, "記録で観測"));
            return id;
        }
    }
}
