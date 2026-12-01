namespace ShareFileWatch;

internal static partial class CommunicationRoutes
{
    // 余白を確保しておけば、左右の区画内で箱を避けて引き直せる。
    internal const int ManualGap = 28;

    private static (Dictionary<string, MapBox> Boxes, int Boundary, int Width, int Height) ArrangeManual(
        MapGraph graph, Dictionary<string, MapBox> automatic, Grid grid, int? requestedBoundary,
        IReadOnlyDictionary<string, MapPoint> positions)
    {
        int internalWidth = graph.Nodes.Where(n => !IsRemote(n.Key)).Select(n => automatic[n.Key].Width).DefaultIfEmpty(BoxWidth).Max();
        int boundary = Math.Clamp(requestedBoundary ?? grid.ExternalZoneStart,
            Math.Max(250, internalWidth + Margin + ManualGap), MapSetLayout.MaxCoordinate);
        var result = new Dictionary<string, MapBox>(StringComparer.Ordinal);
        var priorities = positions.Keys.Select((key, index) => (key, index)).ToDictionary(x => x.key, x => x.index);
        foreach (var node in graph.Nodes.OrderBy(n => priorities.GetValueOrDefault(n.Key, int.MaxValue)))
        {
            var box = automatic[node.Key];
            bool remote = IsRemote(node.Key);
            var position = positions.GetValueOrDefault(node.Key, new(box.X, box.Y));
            int x = remote ? Math.Max(boundary + ManualGap, position.X + boundary - grid.ExternalZoneStart)
                : Math.Clamp(position.X, Margin, boundary - box.Width - ManualGap);
            int y = Math.Max(Margin, position.Y);
            // 固定した箱を優先。後から出現した箱や、境界縮小でぶつかる箱だけ空き行へ送る。
            foreach (var other in result.Values.OrderBy(b => b.Y))
            {
                if (x < other.X + other.Width + ManualGap && x + box.Width + ManualGap > other.X &&
                    y < other.Y + other.Height + ManualGap && y + box.Height + ManualGap > other.Y)
                {
                    y = other.Y + other.Height + ManualGap;
                }
            }
            result.Add(node.Key, box with
            {
                X = x, Y = y, Pins = box.Pins.ToDictionary(pin => pin.Key, pin => pin.Value with
                {
                    Point = new(pin.Value.Point.X + x - box.X, pin.Value.Point.Y + y - box.Y)
                }, StringComparer.Ordinal)
            });
        }
        return (result, boundary, Math.Max(boundary + BoxWidth + 110,
            result.Values.Select(b => b.X + b.Width + 80).DefaultIfEmpty(grid.Width).Max()),
            Math.Max(275, result.Values.Select(b => b.Y + b.Height + 36).DefaultIfEmpty().Max()));
    }

    private static bool IsRemote(string key) => key.StartsWith("remote:", StringComparison.Ordinal);

    private static MapPoint[]? FindManualRoute(MapEdge edge, Dictionary<string, MapBox> boxes, int boundary, bool straight,
        IEnumerable<Segment[]> occupied)
    {
        var a = boxes[edge.LeftNode].Pins[edge.LeftPin];
        var b = boxes[edge.RightNode].Pins[edge.RightPin];
        int maxX = !IsRemote(edge.LeftNode) && !IsRemote(edge.RightNode) ? boundary - 2 : int.MaxValue;
        var u = a.Exit(10);
        var v = b.Exit(10);
        var obstacles = boxes.Values.ToArray();
        bool Open(MapPoint p, MapPoint q) => p.X <= maxX && q.X <= maxX && !(p.X < q.X || (p.X == q.X && p.Y < q.Y)
                ? new Segment(p, q, false, false) : new Segment(q, p, false, false)).HitsAny(obstacles);
        MapPoint[]? best = null;
        int bestCost = int.MaxValue;
        void TryPath(MapPoint[] path)
        {
            path = Simplify(path);
            if (path.Length < 2 || path.Any(p => p.X > maxX)) return;
            var segments = Segments(path);
            if (segments.Any(s => s.HitsAny(obstacles))) return;
            int cost = RouteCost(segments, occupied);
            if (cost >= bestCost) return;
            best = path;
            bestCost = cost;
        }
        if (a.Faces(b.Point) && b.Faces(a.Point) && (straight || a.Point.X == b.Point.X || a.Point.Y == b.Point.Y))
            TryPath([a.Point, b.Point]);
        if (u != v)
        {
            TryPath([a.Point, u, new(u.X, v.Y), v, b.Point]);
            TryPath([a.Point, u, new(v.X, u.Y), v, b.Point]);
        }
        int[] xs = obstacles.SelectMany(box => new[] { box.X - 10, box.X + box.Width + 10 })
            .Concat([4, u.X, v.X, (u.X + v.X) / 2]).Where(x => x > 0 && x <= maxX).Distinct().Order().ToArray();
        int[] ys = obstacles.SelectMany(box => new[] { box.Y - 10, box.Y + box.Height + 10 })
            .Concat([4, u.Y, v.Y, (u.Y + v.Y) / 2]).Distinct().Order().ToArray();
        foreach (int x in xs.OrderBy(x => Math.Abs(x - (u.X + v.X) / 2)).Take(10))
            TryPath([a.Point, u, new(x, u.Y), new(x, v.Y), v, b.Point]);
        foreach (int y in ys.OrderBy(y => Math.Abs(y - (u.Y + v.Y) / 2)).Take(10))
            TryPath([a.Point, u, new(u.X, y), new(v.X, y), v, b.Point]);
        if (best is not null) return best;

        // 箱が複雑に並んだ場合だけ、周囲の可視格子で最短経路を探す。
        if (u == v || u.X > maxX || v.X > maxX || !Open(a.Point, u) || !Open(v, b.Point)) return null;
        var start = (X: Array.IndexOf(xs, u.X), Y: Array.IndexOf(ys, u.Y));
        var end = (X: Array.IndexOf(xs, v.X), Y: Array.IndexOf(ys, v.Y));
        var queue = new PriorityQueue<(int X, int Y), int>();
        var costByPoint = new Dictionary<(int X, int Y), int> { [start] = 0 };
        var cameFrom = new Dictionary<(int X, int Y), (int X, int Y)>();
        (int X, int Y)[] directions = [(1, 0), (0, 1), (-1, 0), (0, -1)];
        queue.Enqueue(start, 0);
        var visited = new HashSet<(int X, int Y)>();
        while (queue.TryDequeue(out var point, out _))
        {
            if (!visited.Add(point)) continue;
            if (point == end)
            {
                var path = new List<MapPoint> { b.Point, v };
                while (point != start)
                {
                    point = cameFrom[point];
                    path.Add(new(xs[point.X], ys[point.Y]));
                }
                path.Add(a.Point);
                path.Reverse();
                return Simplify(path.ToArray());
            }
            foreach (var direction in directions)
            {
                var next = (X: point.X + direction.X, Y: point.Y + direction.Y);
                if (next.X < 0 || next.X >= xs.Length || next.Y < 0 || next.Y >= ys.Length || visited.Contains(next)) continue;
                var target = new MapPoint(xs[next.X], ys[next.Y]);
                var current = new MapPoint(xs[point.X], ys[point.Y]);
                int cost = costByPoint[point] + Math.Abs(target.X - current.X) + Math.Abs(target.Y - current.Y);
                if (cost >= costByPoint.GetValueOrDefault(next, int.MaxValue) || !Open(current, target)) continue;
                cameFrom[next] = point;
                costByPoint[next] = cost;
                queue.Enqueue(next, cost + Math.Abs(v.X - target.X) + Math.Abs(v.Y - target.Y));
            }
        }
        return null;
    }
}
