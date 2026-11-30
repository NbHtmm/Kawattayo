namespace ShareFileWatch;

internal readonly record struct MapPoint(int X, int Y);
internal readonly record struct MapPinPlacement(MapPoint Point, bool Right);
internal sealed record MapBox(int X, int Y, int Width, int Height, IReadOnlyDictionary<string, MapPinPlacement> Pins);
internal sealed record MapDrawing(IReadOnlyDictionary<string, MapBox> Boxes,
    IReadOnlyDictionary<string, MapPoint[]> Routes, int Width, int Height);

/// @brief 各ピンを箱の左右に割り当て、箱の間の通路で直交配線する。
internal static class CommunicationRoutes
{
    private const int Column = 296, Row = 140, Margin = 26, BoxWidth = 174, BoxHeight = 96;

    internal static MapDrawing Route(MapGraph graph, IReadOnlyDictionary<string, (int Lane, int Slot)> places)
    {
        var boxes = new Dictionary<string, MapBox>(StringComparer.Ordinal);
        var ends = graph.Edges.SelectMany(e => new[] { (Node: e.LeftNode, Pin: e.LeftPin, Peer: e.RightNode),
            (Node: e.RightNode, Pin: e.RightPin, Peer: e.LeftNode) }).ToLookup(e => (e.Node, e.Pin));
        foreach (var node in graph.Nodes)
        {
            var place = places[node.Key];
            int x = Margin + place.Lane * Column;
            int y = Margin + place.Slot * Row;
            var left = new List<string>();
            var right = new List<string>();
            foreach (var pin in node.Pins.OrderBy(p => p.Protocol).ThenBy(p => p.Endpoint.Port).ThenBy(p => p.Key, StringComparer.Ordinal))
            {
                var peers = ends[(node.Key, pin.Key)].Select(e => places[e.Peer].Lane - place.Lane).ToArray();
                // 接続先が多い側を優先する。同じ列の接続と未接続ピンは右側に集める。
                bool onRight = peers.Count(d => d >= 0) >= peers.Count(d => d < 0);
                (onRight ? right : left).Add(pin.Key);
            }
            var pins = new Dictionary<string, MapPinPlacement>(StringComparer.Ordinal);
            PlacePins(pins, left, x, y, false);
            PlacePins(pins, right, x + BoxWidth, y, true);
            boxes.Add(node.Key, new(x, y, BoxWidth, BoxHeight, pins));
        }
        var routes = new Dictionary<string, MapPoint[]>(StringComparer.Ordinal);
        int slotCount = places.Count == 0 ? 0 : places.Values.Max(p => p.Slot) + 1;
        var used = new Dictionary<(MapPoint, MapPoint), int>();
        foreach (var edge in graph.Edges.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            var a = boxes[edge.LeftNode].Pins[edge.LeftPin];
            var b = boxes[edge.RightNode].Pins[edge.RightPin];
            var route = FindRoute(a, b, boxes.Values, slotCount, used);
            routes.Add(edge.Key, route);
            foreach (var segment in Segments(route))
            {
                used[segment] = used.GetValueOrDefault(segment) + 1;
            }
        }
        return new(boxes, routes, Margin * 2 + Column * 2 + BoxWidth + 24,
            Math.Max(275, Margin * 2 + Math.Max(0, slotCount - 1) * Row + BoxHeight + 25));
    }

    private static void PlacePins(Dictionary<string, MapPinPlacement> pins, List<string> keys, int x, int y, bool right)
    {
        for (int i = 0; i < keys.Count; i++)
        {
            pins.Add(keys[i], new(new(x, y + 12 + (BoxHeight - 24) * (i + 1) / (keys.Count + 1)), right));
        }
    }

    private static MapPoint[] FindRoute(MapPinPlacement a, MapPinPlacement b, IEnumerable<MapBox> boxes,
        int slots, Dictionary<(MapPoint, MapPoint), int> used)
    {
        var start = a.Point;
        var end = b.Point;
        int ax = start.X + (a.Right ? 16 : -16);
        int bx = end.X + (b.Right ? 16 : -16);
        var rows = Enumerable.Range(0, slots + 1).Select(i => Margin - 13 + Row * i)
            .Concat(new[] { start.Y, end.Y }).Distinct();
        // 箱の間の水平通路と列の外側の縦通路だけを候補にして、箱内部には配線しない。
        return rows.Select(y => new[] { start, new(ax, start.Y), new(ax, y), new(bx, y), new(bx, end.Y), end })
            .Where(path => !HitsBox(path, boxes))
            .OrderBy(path => Segments(path).Sum(s => Math.Abs(s.Item1.X - s.Item2.X) +
                Math.Abs(s.Item1.Y - s.Item2.Y) + used.GetValueOrDefault(s) * 20))
            .First();
    }

    private static IEnumerable<(MapPoint, MapPoint)> Segments(MapPoint[] points)
    {
        for (int i = 0; i + 1 < points.Length; i++)
        {
            var a = points[i];
            var b = points[i + 1];
            if (a != b)
            {
                yield return a.X < b.X || a.X == b.X && a.Y < b.Y ? (a, b) : (b, a);
            }
        }
    }

    private static bool HitsBox(MapPoint[] route, IEnumerable<MapBox> boxes) =>
        Segments(route).Any(s => boxes.Any(b => s.Item1.X == s.Item2.X
            ? s.Item1.X > b.X && s.Item1.X < b.X + b.Width && s.Item1.Y < b.Y + b.Height && s.Item2.Y > b.Y
            : s.Item1.Y > b.Y && s.Item1.Y < b.Y + b.Height && s.Item1.X < b.X + b.Width && s.Item2.X > b.X));
}
