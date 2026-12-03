using System.Net;

namespace ShareFileWatch;

/// @brief 配線の端点だけを図へ渡し、残りのポートは詳細ペインと件数表示に残す。
internal sealed class MapPortPresentation(MapGraph diagram, ILookup<string, MapPin> inactive,
    ILookup<string, MapPin> selfOnly)
{
    internal MapGraph Diagram { get; } = diagram;
    internal IEnumerable<MapPin> Inactive(string nodeKey) => inactive[nodeKey];

    internal IEnumerable<MapPin> SelfOnly(string nodeKey) => selfOnly[nodeKey];

    /// @brief 同一プロセス内だけで通信する端点を、他プロセスと通信する端点から分ける。
    internal static MapPortPresentation Create(MapGraph graph, MapLinkBundles bundles, bool keepSelfPins = false)
    {
        var normal = graph.Edges.Where(edge => edge.LeftNode != edge.RightNode).ToArray();
        var visible = Endpoints(normal).ToHashSet();
        var connectedToOthers = Endpoints(normal.SelectMany(bundles.Members)).ToHashSet();
        var self = Endpoints(graph.Edges.Where(edge => edge.LeftNode == edge.RightNode)
            .SelectMany(bundles.Members)).ToHashSet();
        // 再生時はパケット単位で自己通信を強調するため、従来どおり端点を残す。
        if (keepSelfPins)
        {
            visible.UnionWith(self);
        }
        var linked = Endpoints(graph.Edges.SelectMany(bundles.Members)).ToLookup(end => end.Node, end => end.Pin);
        var unused = new List<(string Node, MapPin Pin)>();
        var aggregated = new List<(string Node, MapPin Pin)>();
        var nodes = graph.Nodes.Select(node =>
        {
            var known = linked[node.Key].ToHashSet(StringComparer.Ordinal);
            var usedBindKeys = node.Pins.Where(pin => known.Contains(pin.Key))
                .Select(pin => (pin.Protocol, pin.Endpoint.Port, pin.Endpoint.AddressFamily)).ToHashSet();
            var shown = new List<MapPin>();
            foreach (var pin in node.Pins)
            {
                var endpoint = (node.Key, pin.Key);
                // 集約で隠れる別プロセス向けポートも、自己通信専用とは扱わない。
                if (visible.Contains(endpoint))
                {
                    shown.Add(pin);
                }
                if (!keepSelfPins && self.Contains(endpoint) && !connectedToOthers.Contains(endpoint))
                {
                    aggregated.Add((node.Key, pin));
                }
                if (known.Contains(pin.Key))
                {
                    continue;
                }
                // 全インターフェース待受は、同じプロセス/方式/ポートの具体アドレスで通信していれば数えない。
                bool wildcard = pin.Endpoint.Address.Equals(IPAddress.Any) || pin.Endpoint.Address.Equals(IPAddress.IPv6Any);
                if (!wildcard || !usedBindKeys.Contains((pin.Protocol, pin.Endpoint.Port, pin.Endpoint.AddressFamily)))
                    unused.Add((node.Key, pin));
            }
            return node with { Pins = shown.ToArray() };
        }).ToArray();
        return new(graph with { Nodes = nodes }, unused.ToLookup(item => item.Node, item => item.Pin),
            aggregated.ToLookup(item => item.Node, item => item.Pin));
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
