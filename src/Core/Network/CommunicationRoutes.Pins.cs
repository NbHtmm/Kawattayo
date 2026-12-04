namespace ShareFileWatch;

internal static partial class CommunicationRoutes
{
    /// @brief 直線モードの箱を動かさず、線が箱を貫く回数、交差、重なり、長さの順に減らす。
    internal static void ImproveStraightPins(MapGraph graph, Dictionary<string, MapBox> boxes)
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
                    // 相手側の実際の端子座標の中央値で面全体の並びを提案する。
                    // 隣同士の交換だけでは途中で交差が増える並びも、一括なら改善できる。
                    var ranked = ordered.OrderBy(pin => PeerMedian(node, pin, side)).ToArray();
                    if (!ranked.SequenceEqual(ordered) &&
                        TryPlace(node, ranked.Select((pin, i) => (pin, pins[ordered[i]])).ToArray()))
                    {
                        ordered = ranked;
                        changed = true;
                    }
                    if (pass % 2 != 0) Array.Reverse(ordered);
                    for (int i = 1; i < ordered.Length; i++)
                    {
                        var a = ordered[i - 1];
                        var b = ordered[i];
                        if (!TryPlace(node, [(a, pins[b]), (b, pins[a])])) continue;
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
                        var others = pins.Where(pair => pair.Key != pin).Select(pair => pair.Value);
                        foreach (var next in FreePins(boxes[node], others, side, peer))
                            if (next != pins[pin] && next.Faces(peer) && TryPlace(node, [(pin, next)]))
                                changed = true;
                    }
                }
            }
            if (!changed) break;
        }
        foreach (var (node, pins) in pinsByNode)
            boxes[node] = boxes[node] with { Pins = pins };

        double PeerMedian(string node, string pin, MapPinSide side)
        {
            var coordinates = incident[(node, pin)].Select(i =>
            {
                var edge = edges[i];
                var peer = edge.LeftNode == node && edge.LeftPin == pin
                    ? pinsByNode[edge.RightNode][edge.RightPin].Point : pinsByNode[edge.LeftNode][edge.LeftPin].Point;
                return side is MapPinSide.Left or MapPinSide.Right ? peer.Y : peer.X;
            }).Order().ToArray();
            return (coordinates[coordinates.Length / 2] + (double)coordinates[(coordinates.Length - 1) / 2]) / 2;
        }

        Segment? ReadWire(MapEdge edge)
        {
            var a = pinsByNode[edge.LeftNode][edge.LeftPin].Point;
            var b = pinsByNode[edge.RightNode][edge.RightPin].Point;
            if (a == b) return null;
            return a.X < b.X || a.X == b.X && a.Y < b.Y ? new(a, b, true, true) : new(b, a, true, true);
        }

        int BoxHits(Segment? wire) => wire is { } segment ? obstacles.Count(segment.Hits) : 0;

        bool TryPlace(string node, (string Pin, MapPinPlacement Position)[] proposal)
        {
            var pins = pinsByNode[node];
            var changes = proposal.Where(move => pins[move.Pin] != move.Position).ToArray();
            if (changes.Length == 0) return false;
            var original = changes.Select(move => pins[move.Pin]).ToArray();
            var affected = changes.SelectMany(move => incident[(node, move.Pin)]).Distinct().Order().ToArray();
            var changedIndices = affected.ToHashSet();

            // 変更しない線同士は比較不要。対象の線同士は一度だけ数える。
            (int Boxes, int Crossings, int Conflict, double Length) Measure(Segment?[] candidates, int count)
            {
                int crossings = 0, conflict = 0;
                double length = 0;
                for (int i = 0; i < affected.Length; i++)
                {
                    if (candidates[i] is not { } candidate) continue;
                    length += MapFlowMotion.Distance(candidate.A, candidate.B);
                    for (int j = 0; j < wires.Length; j++)
                        if (!changedIndices.Contains(j) && wires[j] is { } wire) Add(candidate, wire);
                    for (int j = 0; j < i; j++)
                        if (candidates[j] is { } wire) Add(candidate, wire);
                }
                return (count, crossings, conflict, length);

                void Add(Segment a, Segment b)
                {
                    if (a.ProperCrosses(b)) crossings++;
                    conflict += a.Conflict(b);
                }
            }

            foreach (var (pin, position) in changes) pins[pin] = position;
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
            for (int i = 0; i < changes.Length; i++) pins[changes[i].Pin] = original[i];
            return false;
        }
    }

    private static int Axis(MapPinPlacement pin) => pin.Horizontal ? pin.Point.Y : pin.Point.X;

    /// @brief ピン間隔を保ち、空き区間の中心・端・相手方向から少数の位置を候補にする。
    private static IEnumerable<MapPinPlacement> FreePins(MapBox box, IEnumerable<MapPinPlacement> pins, MapPinSide side, MapPoint peer)
    {
        bool horizontal = side is MapPinSide.Left or MapPinSide.Right;
        int start = (horizontal ? box.Y : box.X) + PinInset;
        int end = (horizontal ? box.Y + box.Height : box.X + box.Width) - PinInset;
        int desired = horizontal ? peer.Y : peer.X;
        var candidates = new HashSet<int>();
        foreach (int used in pins.Where(pin => pin.Side == side).Select(Axis).Order().Append(end + PinPitch))
        {
            int last = Math.Min(end, used - PinPitch);
            if (last >= start)
            {
                candidates.Add(Math.Clamp(desired, start, last));
                candidates.Add(start);
                candidates.Add(last);
                candidates.Add(start + (last - start) / 2);
            }
            start = Math.Max(start, used + PinPitch);
        }
        foreach (int along in candidates.OrderBy(at => Math.Abs(at - desired)).ThenBy(at => at).Take(4))
            yield return new(horizontal ? new(box.X + (side == MapPinSide.Right ? box.Width : 0), along)
                : new(along, box.Y + (side == MapPinSide.Bottom ? box.Height : 0)), side);
    }
}
