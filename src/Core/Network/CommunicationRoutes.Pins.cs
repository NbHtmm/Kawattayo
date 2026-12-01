namespace ShareFileWatch;

internal static partial class CommunicationRoutes
{
    /// @brief 直線モードの箱を動かさず、線が箱を貫く回数、交差と重なりの順に減らす。
    private static void ImproveStraightPins(MapGraph graph, Dictionary<string, MapBox> boxes)
    {
        if (graph.Edges.Length == 0) return;
        var edges = graph.Edges.OrderBy(edge => edge.Key, StringComparer.Ordinal).ToArray();
        var incident = edges.SelectMany((edge, i) => new[]
        {
            (End: (edge.LeftNode, edge.LeftPin), Index: i),
            (End: (edge.RightNode, edge.RightPin), Index: i)
        }).ToLookup(item => item.End, item => item.Index);
        var pinsByNode = boxes.ToDictionary(pair => pair.Key,
            pair => new Dictionary<string, MapPinPlacement>(pair.Value.Pins, StringComparer.Ordinal), StringComparer.Ordinal);
        var obstacles = boxes.Values.ToArray();
        var wires = edges.Select(ReadWire).ToArray();
        int[] hits = wires.Select(BoxHits).ToArray();

        // 毎回同じ順に、最大3周だけ評価し、監視更新時の負荷とピンのちらつきを抑える。
        var nodes = pinsByNode.Keys.Order(StringComparer.Ordinal).ToArray();
        for (int pass = 0; pass < 3; pass++)
        {
            bool changed = false;
            foreach (string node in pass % 2 == 0 ? nodes : nodes.Reverse())
            {
                var pins = pinsByNode[node];
                foreach (var side in Enum.GetValues<MapPinSide>())
                {
                    var ordered = pins.Where(p => p.Value.Side == side && incident[(node, p.Key)].Any())
                        .OrderBy(p => Axis(p.Value)).Select(p => p.Key).ToArray();
                    if (pass % 2 != 0) Array.Reverse(ordered);
                    for (int i = 1; i < ordered.Length; i++)
                    {
                        var a = ordered[i - 1];
                        var b = ordered[i];
                        if (!TryPlace(node, a, pins[b], b)) continue;
                        (ordered[i - 1], ordered[i]) = (b, a);
                        changed = true;
                    }
                }
                // 1対1のピンは余裕のある別の面へも移せる。分岐を持つピンや待受ピンは分離しない。
                foreach (string pin in pins.Keys.ToArray())
                {
                    var links = incident[(node, pin)].ToArray();
                    if (links.Length != 1) continue;
                    var edge = edges[links[0]];
                    string peerNode = edge.LeftNode == node ? edge.RightNode : edge.LeftNode;
                    if (peerNode == node) continue;
                    string peerPin = edge.LeftNode == node ? edge.RightPin : edge.LeftPin;
                    var peer = pinsByNode[peerNode][peerPin].Point;
                    foreach (var side in Enum.GetValues<MapPinSide>())
                    {
                        if (side == pins[pin].Side) continue;
                        if (FreePin(boxes[node], pins.Values, side, peer) is not { } next ||
                            !next.Faces(peer) || !TryPlace(node, pin, next)) continue;
                        changed = true;
                    }
                }
            }
            if (!changed) break;
        }
        foreach (var (node, pins) in pinsByNode)
            boxes[node] = boxes[node] with { Pins = pins };

        Segment? ReadWire(MapEdge edge)
        {
            var a = pinsByNode[edge.LeftNode][edge.LeftPin].Point;
            var b = pinsByNode[edge.RightNode][edge.RightPin].Point;
            if (a == b) return null;
            return a.X < b.X || a.X == b.X && a.Y < b.Y ? new(a, b, true, true) : new(b, a, true, true);
        }

        int BoxHits(Segment? wire) => wire is { } segment ? obstacles.Count(segment.Hits) : 0;

        bool TryPlace(string node, string a, MapPinPlacement target, string? b = null)
        {
            var pins = pinsByNode[node];
            var original = pins[a];
            var affected = b is null ? incident[(node, a)].Distinct().ToArray() :
                incident[(node, a)].Union(incident[(node, b)]).ToArray();

            // 変更しない線同士は比較不要。対象の線同士は一度だけ数える。
            (int Boxes, int Conflict) Measure(Segment?[] candidates, int count)
            {
                int conflict = 0;
                for (int i = 0; i < affected.Length; i++)
                {
                    if (candidates[i] is not { } candidate) continue;
                    for (int j = 0; j < wires.Length; j++)
                        if (!affected.Contains(j) && wires[j] is { } wire) conflict += candidate.Conflict(wire);
                    for (int j = 0; j < i; j++)
                        if (candidates[j] is { } wire) conflict += candidate.Conflict(wire);
                }
                return (count, conflict);
            }

            pins[a] = target;
            if (b is not null) pins[b] = original;
            var next = affected.Select(i => ReadWire(edges[i])).ToArray();
            var nextHits = next.Select(BoxHits).ToArray();
            if (Measure(next, nextHits.Sum()).CompareTo(Measure(affected.Select(i => wires[i]).ToArray(),
                    affected.Sum(i => hits[i]))) < 0)
            {
                for (int i = 0; i < affected.Length; i++)
                {
                    wires[affected[i]] = next[i];
                    hits[affected[i]] = nextHits[i];
                }
                return true;
            }
            pins[a] = original;
            if (b is not null) pins[b] = target;
            return false;
        }
    }

    private static int Axis(MapPinPlacement pin) => pin.Horizontal ? pin.Point.Y : pin.Point.X;

    /// @brief 端からの余白とピン間隔を守りつつ、相手に最も近い空き位置を探す。
    private static MapPinPlacement? FreePin(MapBox box, IEnumerable<MapPinPlacement> pins, MapPinSide side, MapPoint peer)
    {
        bool horizontal = side is MapPinSide.Left or MapPinSide.Right;
        int start = (horizontal ? box.Y : box.X) + PinInset;
        int end = (horizontal ? box.Y + box.Height : box.X + box.Width) - PinInset;
        int desired = horizontal ? peer.Y : peer.X;
        int? best = null;
        foreach (int used in pins.Where(pin => pin.Side == side).Select(Axis).Order().Append(end + PinPitch))
        {
            int last = Math.Min(end, used - PinPitch);
            if (last >= start)
            {
                int at = Math.Clamp(desired, start, last);
                if (best is null || Math.Abs(at - desired) < Math.Abs(best.Value - desired)) best = at;
            }
            start = Math.Max(start, used + PinPitch);
        }
        if (best is not int along) return null;
        return new(horizontal ? new(box.X + (side == MapPinSide.Right ? box.Width : 0), along)
            : new(along, box.Y + (side == MapPinSide.Bottom ? box.Height : 0)), side);
    }
}
