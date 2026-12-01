namespace ShareFileWatch;

/// @brief 表示用に同一プロセス対・IP対・プロトコルの通信を束ねる。元の通信口は残す。
internal sealed class MapLinkBundles
{
    private readonly Dictionary<string, MapEdge[]> _members = new(StringComparer.Ordinal);
    internal IReadOnlyList<MapEdge> Members(MapEdge edge) =>
        _members.TryGetValue(edge.Key, out var members) ? members : [edge];

    internal MapGraph Apply(MapGraph graph)
    {
        var pins = graph.Nodes.SelectMany(n => n.Pins.Select(p => (n.Key, Pin: p)))
            .ToDictionary(x => (x.Key, x.Pin.Key), x => x.Pin.Endpoint.Address.ToString());
        string Address(string node, string pin) => pins[(node, pin)];
        var groups = graph.Edges.GroupBy(e =>
        {
            string a = Address(e.LeftNode, e.LeftPin), b = Address(e.RightNode, e.RightPin);
            return Compare(e.LeftNode, a, e.RightNode, b) <= 0
                ? (e.Protocol, e.LeftNode, a, e.RightNode, b) : (e.Protocol, e.RightNode, b, e.LeftNode, a);
        });
        var result = new List<MapEdge>();
        _members.Clear();
        foreach (var group in groups)
        {
            var edges = group.OrderBy(e => e.Key, StringComparer.Ordinal).ToArray();
            var first = edges[0];
            if (edges.Length == 1)
            {
                result.Add(first);
                continue;
            }
            // 外部ホストを常に右にする既存モデルを保ちつつ、各通信の方向を代表線に揃える。
            string leftIp = Address(first.LeftNode, first.LeftPin);
            var oriented = edges.Select(e => e.LeftNode == first.LeftNode && Address(e.LeftNode, e.LeftPin) == leftIp
                ? e : Reverse(e)).ToArray();
            string key = "bundle:" + string.Join("|", [group.Key.Item1, group.Key.Item2, group.Key.Item3, group.Key.Item4, group.Key.Item5]);
            var server = oriented.All(e => e.Server == first.Server) ? first.Server : MapServer.Unknown;
            result.Add(first with { Key = key, Server = server,
                Data = oriented.Aggregate(MapDataDirection.None, (value, e) => value | e.Data),
                IsIdle = oriented.All(e => e.IsIdle), IsHistorical = oriented.All(e => e.IsHistorical) });
            _members.Add(key, oriented);
        }
        return graph with { Edges = result.ToArray() };
    }

    internal void Clear() => _members.Clear();

    private static int Compare(string a, string ipA, string b, string ipB) =>
        a == b ? string.CompareOrdinal(ipA, ipB) : string.CompareOrdinal(a, b);

    private static MapEdge Reverse(MapEdge e) => e with
    {
        LeftNode = e.RightNode, RightNode = e.LeftNode, LeftPin = e.RightPin, RightPin = e.LeftPin,
        Data = (e.Data.HasFlag(MapDataDirection.ToLeft) ? MapDataDirection.ToRight : MapDataDirection.None) |
            (e.Data.HasFlag(MapDataDirection.ToRight) ? MapDataDirection.ToLeft : MapDataDirection.None),
        Server = e.Server == MapServer.Left ? MapServer.Right : e.Server == MapServer.Right ? MapServer.Left : MapServer.Unknown
    };
}
