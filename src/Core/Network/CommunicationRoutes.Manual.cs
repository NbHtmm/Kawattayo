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
        var autoBoxes = graph.Nodes.Where(n => !IsRemote(n.Key) && !positions.ContainsKey(n.Key))
            .Select(n => automatic[n.Key]).ToArray();
        var autoShift = AdjustInternalBoundary(autoBoxes, grid.ExternalZoneStart, boundary);
        if (positions.Count == 0) boundary = autoShift.Boundary;
        var result = new Dictionary<string, MapBox>(StringComparer.Ordinal);
        var priorities = positions.Keys.Select((key, index) => (key, index)).ToDictionary(x => x.key, x => x.index);
        foreach (var node in graph.Nodes.OrderBy(n => priorities.GetValueOrDefault(n.Key, int.MaxValue)))
        {
            var box = automatic[node.Key];
            bool remote = IsRemote(node.Key);
            var position = positions.GetValueOrDefault(node.Key, new(box.X, box.Y));
            int x = remote ? Math.Max(boundary + ManualGap,
                    positions.ContainsKey(node.Key) ? position.X : position.X + boundary - grid.ExternalZoneStart)
                : positions.ContainsKey(node.Key)
                    ? Math.Clamp(position.X, Margin, boundary - box.Width - ManualGap)
                    : Math.Clamp(position.X + autoShift.Offset, Margin, boundary - box.Width - ManualGap);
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
            result.Add(node.Key, box with { X = x, Y = y });
        }
        return (result, boundary, Math.Max(boundary + BoxWidth + 110,
            result.Values.Select(b => b.X + b.Width + 80).DefaultIfEmpty(grid.Width).Max()),
            Math.Max(275, result.Values.Select(b => b.Y + b.Height + 36).DefaultIfEmpty().Max()));
    }

    /// @brief 箱をひとかたまりのまま移動し、入りきらない幅までは境界を狭めない。
    internal static (int Boundary, int Offset) AdjustInternalBoundary(MapBox[] boxes, int previous, int requested)
    {
        if (boxes.Length == 0) return (Math.Clamp(requested, 250, MapSetLayout.MaxCoordinate), 0);
        int left = boxes.Min(box => box.X), right = boxes.Max(box => box.X + box.Width);
        int minimum = Math.Max(250, right - left + Margin + ManualGap);
        int boundary = Math.Clamp(requested, Math.Min(minimum, MapSetLayout.MaxCoordinate), MapSetLayout.MaxCoordinate);
        int lower = Margin - left, upper = boundary - right - ManualGap;
        int offset = Math.Clamp((int)Math.Round((boundary - previous) / 2.0), Math.Min(lower, upper), upper);
        return (boundary, offset);
    }

    private static (Dictionary<string, MapBox> Boxes, int Boundary, int Width, int Height) ArrangeManualPins(
        MapGraph graph, Dictionary<string, MapBox> dimensions, Grid grid, int? boundary,
        IReadOnlyDictionary<string, MapPoint> positions)
    {
        var endpoints = graph.Edges.SelectMany(edge => new[]
        {
            (Node: edge.LeftNode, Pin: edge.LeftPin, Peer: edge.RightNode, PeerPin: edge.RightPin),
            (Node: edge.RightNode, Pin: edge.RightPin, Peer: edge.LeftNode, PeerPin: edge.LeftPin)
        }).ToLookup(end => (end.Node, end.Pin));

        // 自動配置の行・列ではなく、ドロップ後の箱の位置を基準にする。
        // 面の変更でピンが集中したときは必要な方向だけ拡大し、箱の重なりを再解決する。
        Dictionary<string, RankedPin[][]> plans = new(StringComparer.Ordinal);
        var sides = Enum.GetValues<MapPinSide>();
        for (int pass = 0; pass < 3; pass++)
        {
            var arranged = ArrangeManual(graph, dimensions, grid, boundary, positions);
            plans.Clear();
            bool grew = false;
            foreach (var node in graph.Nodes)
            {
                var nodeBox = arranged.Boxes[node.Key];
                var center = Center(nodeBox);
                var ranked = node.Pins.Select(pin =>
                {
                    var links = endpoints[(node.Key, pin.Key)].ToArray();
                    var peers = links.Where(end => end.Peer != node.Key).Select(end => arranged.Boxes[end.Peer]);
                    var facing = peers.GroupBy(peer => FacingSide(nodeBox, peer)).OrderByDescending(group => group.Count())
                        .ThenBy(group => group.Key).FirstOrDefault();
                    var side = facing?.Key ?? MapPinSide.Right;
                    bool alongX = side is MapPinSide.Top or MapPinSide.Bottom;
                    double axis = alongX ? center.X : center.Y;
                    double rank = facing?.Average(peer => FacingPosition(nodeBox, peer, alongX)) ?? axis;
                    // 同じ箱へ向かう線は両端で共通のキーを使い、ポート番号の逆順による交差を避ける。
                    string order = PinOrder(node.Key, pin.Key, links);
                    return new RankedPin(pin, side, rank, order, Math.Sign(rank - axis));
                }).OrderBy(pin => pin.Rank).ThenBy(pin => pin.Order, StringComparer.Ordinal).ToLookup(pin => pin.Side);
                plans.Add(node.Key, sides.Select(side => ranked[side].ToArray()).ToArray());
                var box = dimensions[node.Key];
                int width = SpanForPins(box.Width, Math.Max(ranked[MapPinSide.Top].Count(), ranked[MapPinSide.Bottom].Count()));
                int height = SpanForPins(box.Height, Math.Max(ranked[MapPinSide.Left].Count(), ranked[MapPinSide.Right].Count()));
                if (width == box.Width && height == box.Height) continue;
                dimensions[node.Key] = box with { Width = width, Height = height };
                grew = true;
            }
            if (!grew) return FillPins(arranged);
        }
        // 上限に達した場合も直近の計画に必要なサイズを確保している。
        return FillPins(ArrangeManual(graph, dimensions, grid, boundary, positions));

        (Dictionary<string, MapBox> Boxes, int Boundary, int Width, int Height) FillPins(
            (Dictionary<string, MapBox> Boxes, int Boundary, int Width, int Height) arranged)
        {
            foreach (var (key, plan) in plans)
            {
                var box = arranged.Boxes[key];
                var pins = new Dictionary<string, MapPinPlacement>(StringComparer.Ordinal);
                foreach (var side in sides)
                {
                    PlaceManualPins(pins, plan[(int)side], box, side);
                }
                arranged.Boxes[key] = box with { Pins = pins };
            }
            return arranged;
        }
    }

    private static MapPoint Center(MapBox box) => new(box.X + box.Width / 2, box.Y + box.Height / 2);

    /// @brief 箱の中心間ではなく外周間の通路を調べ、向かい合う面を選ぶ。
    private static MapPinSide FacingSide(MapBox box, MapBox peer)
    {
        int gapX = Math.Max(peer.X - (box.X + box.Width), box.X - (peer.X + peer.Width));
        int gapY = Math.Max(peer.Y - (box.Y + box.Height), box.Y - (peer.Y + peer.Height));
        MapPoint center = Center(box), target = Center(peer);
        // 軸の一方で重なるときは、重ならない方の面を選ぶ。斜めの場合は広い方を出口にする。
        if (gapY > gapX || (gapY == gapX && Math.Abs(target.Y - center.Y) > Math.Abs(target.X - center.X)))
        {
            return target.Y < center.Y ? MapPinSide.Top : MapPinSide.Bottom;
        }
        return target.X < center.X ? MapPinSide.Left : MapPinSide.Right;
    }

    /// @brief 両方の面に同じ座標を取れるなら中央へ揃え、取れないなら近い角へ寄せる。
    private static double FacingPosition(MapBox box, MapBox peer, bool alongX)
    {
        int start = (alongX ? box.X : box.Y) + PinInset;
        int end = (alongX ? box.X + box.Width : box.Y + box.Height) - PinInset;
        int overlapStart = Math.Max(start, (alongX ? peer.X : peer.Y) + PinInset);
        int overlapEnd = Math.Min(end, (alongX ? peer.X + peer.Width : peer.Y + peer.Height) - PinInset);
        return Math.Clamp((overlapStart + overlapEnd) / 2.0, start, end);
    }

    /// @brief 単独のピンは相手に揃え、複数のピンは従来どおり順序と間隔を保つ。
    private static void PlaceManualPins(Dictionary<string, MapPinPlacement> pins, RankedPin[] ranked,
        MapBox box, MapPinSide side)
    {
        // 同じ面に複数の端子があれば、密集しない既存の割り当てを使う。
        if (ranked.Length != 1)
        {
            PlacePins(pins, ranked, box, side);
            return;
        }

        bool alongX = side is MapPinSide.Top or MapPinSide.Bottom;
        int start = alongX ? box.X : box.Y;
        int length = alongX ? box.Width : box.Height;
        int at = Math.Clamp((int)Math.Round(ranked[0].Rank), start + PinInset, start + length - PinInset);
        var point = alongX ? new MapPoint(at, box.Y + (side == MapPinSide.Bottom ? box.Height : 0))
            : new MapPoint(box.X + (side == MapPinSide.Right ? box.Width : 0), at);
        pins.Add(ranked[0].Pin.Key, new(point, side));
    }

    private static bool IsRemote(string key) => key.StartsWith("remote:", StringComparison.Ordinal);

    private static MapPoint[]? FindManualRoute(MapEdge edge, Dictionary<string, MapBox> boxes, int boundary, bool straight,
        IEnumerable<Segment[]> occupied, MapPoint[]? keep = null)
    {
        var a = boxes[edge.LeftNode].Pins[edge.LeftPin];
        var b = boxes[edge.RightNode].Pins[edge.RightPin];
        int maxX = !IsRemote(edge.LeftNode) && !IsRemote(edge.RightNode) ? boundary - 2 : int.MaxValue;
        var u = a.Exit(10);
        var v = b.Exit(10);
        var obstacles = boxes.Values.ToArray();
        bool Open(MapPoint p, MapPoint q) => p.X <= maxX && q.X <= maxX && !(p.X < q.X || (p.X == q.X && p.Y < q.Y)
                ? new Segment(p, q, false, false) : new Segment(q, p, false, false)).HitsAny(obstacles);
        MapPoint[]? best = keep;
        int bestCost = keep is null ? int.MaxValue : RouteCost(Segments(keep), occupied);
        void TryPath(MapPoint[] path)
        {
            path = Simplify(path);
            if (!LeavesFromPins(path, a, b) || path.Any(p => p.X > maxX)) return;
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
                TryPath(path.ToArray());
                return best;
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
