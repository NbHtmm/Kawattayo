using System.Net;

namespace ShareFileWatch;

/// @brief 配線の端点だけを図へ渡し、残りのポートは詳細ペインと件数表示に残す。
internal sealed class MapPortPresentation(MapGraph diagram, ILookup<string, MapPin> inactive)
{
    internal MapGraph Diagram { get; } = diagram;
    internal IEnumerable<MapPin> Inactive(string nodeKey) => inactive[nodeKey];

    internal static MapPortPresentation Create(MapGraph graph, MapLinkBundles bundles)
    {
        var visible = Endpoints(graph.Edges.SelectMany(edge =>
            edge.LeftNode == edge.RightNode ? bundles.Members(edge) : [edge])).ToHashSet();
        var linked = Endpoints(graph.Edges.SelectMany(bundles.Members)).ToLookup(end => end.Node, end => end.Pin);
        var unused = new List<(string Node, MapPin Pin)>();
        var nodes = graph.Nodes.Select(node =>
        {
            var known = linked[node.Key].ToHashSet(StringComparer.Ordinal);
            var usedBindKeys = node.Pins.Where(pin => known.Contains(pin.Key))
                .Select(pin => (pin.Protocol, pin.Endpoint.Port, pin.Endpoint.AddressFamily)).ToHashSet();
            var shown = new List<MapPin>();
            foreach (var pin in node.Pins)
            {
                if (visible.Contains((node.Key, pin.Key))) shown.Add(pin);
                if (known.Contains(pin.Key)) continue;
                // 全インターフェース待受は、同じプロセス/方式/ポートの具体アドレスで通信していれば数えない。
                bool wildcard = pin.Endpoint.Address.Equals(IPAddress.Any) || pin.Endpoint.Address.Equals(IPAddress.IPv6Any);
                if (!wildcard || !usedBindKeys.Contains((pin.Protocol, pin.Endpoint.Port, pin.Endpoint.AddressFamily)))
                    unused.Add((node.Key, pin));
            }
            return node with { Pins = shown.ToArray() };
        }).ToArray();
        return new(graph with { Nodes = nodes }, unused.ToLookup(item => item.Node, item => item.Pin));
    }

    private static IEnumerable<(string Node, string Pin)> Endpoints(IEnumerable<MapEdge> edges)
    {
        foreach (var edge in edges)
        {
            yield return (edge.LeftNode, edge.LeftPin);
            yield return (edge.RightNode, edge.RightPin);
        }
    }
}
