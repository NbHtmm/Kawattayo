namespace ShareFileWatch;

internal readonly record struct MapPoint(int X, int Y);
internal enum MapPinSide { Left, Right, Top, Bottom }
internal readonly record struct MapPinPlacement(MapPoint Point, MapPinSide Side)
{
    internal bool Horizontal => Side is MapPinSide.Left or MapPinSide.Right;
    internal MapPoint Exit(int distance) => Side switch
    {
        MapPinSide.Left => Point with { X = Math.Max(4, Point.X - distance) },
        MapPinSide.Right => Point with { X = Point.X + distance },
        MapPinSide.Top => Point with { Y = Math.Max(4, Point.Y - distance) },
        _ => Point with { Y = Point.Y + distance }
    };
    internal bool Faces(MapPoint toward) => Side switch
    {
        MapPinSide.Left => toward.X < Point.X,
        MapPinSide.Right => toward.X > Point.X,
        MapPinSide.Top => toward.Y < Point.Y,
        _ => toward.Y > Point.Y
    };
}
internal sealed record MapBox(int X, int Y, int Width, int Height, IReadOnlyDictionary<string, MapPinPlacement> Pins);
internal sealed record MapDrawing(IReadOnlyDictionary<string, MapBox> Boxes,
    IReadOnlyDictionary<string, MapPoint[]> Routes, int Width, int Height);

/// @brief 相手の位置に合わせてピンを並べ、直線を優先しつつ箱と交差を避ける。
internal static class CommunicationRoutes
{
    private const int Column = 257, Row = 106, Margin = 24, BoxWidth = 138, BoxHeight = 60;
    // 外部レーンと手元のPCの二つのレーンの間で、描画側にも同じ境界を使う。
    internal const int ExternalZoneStart = Margin + (Column * 2) - (Column - BoxWidth) / 2;
    private static readonly int[] TrackOffsets = [20, 37, 54, 71];

    internal static MapDrawing Route(MapGraph graph, IReadOnlyDictionary<string, (int Lane, int Slot)> places, bool preferStraight = true)
    {
        var boxes = BuildBoxes(graph, places);
        int slots = places.Count == 0 ? 0 : places.Values.Max(p => p.Slot) + 1;
        var routes = new Dictionary<string, MapPoint[]>(StringComparer.Ordinal);
        var occupied = new Dictionary<string, Segment[]>(StringComparer.Ordinal);
        var edges = graph.Edges.OrderByDescending(e => Math.Abs(places[e.LeftNode].Lane - places[e.RightNode].Lane))
            .ThenBy(e => e.Key, StringComparer.Ordinal).ToArray();
        foreach (var edge in edges)
        {
            RouteEdge(edge, boxes, slots, routes, occupied, preferStraight);
        }
        // 後から足した線と交差した先行ルートにも、同じ配置のまま別経路を一度試す。
        foreach (var edge in edges)
        {
            var current = occupied[edge.Key];
            occupied.Remove(edge.Key);
            if (ConflictCost(current, occupied.Values) > 0)
            {
                RouteEdge(edge, boxes, slots, routes, occupied, preferStraight, routes[edge.Key]);
            }
            else
            {
                occupied.Add(edge.Key, current);
            }
        }
        return new(boxes, routes, Margin * 2 + Column * 2 + BoxWidth + 80,
            Math.Max(275, Margin * 2 + Math.Max(0, slots - 1) * Row + BoxHeight + 25));
    }

    /// @brief 同じ側のピンを相手の行順にし、同じ行なら大きな迂回線を上に逃がす。
    private static Dictionary<string, MapBox> BuildBoxes(MapGraph graph, IReadOnlyDictionary<string, (int Lane, int Slot)> places)
    {
        var ends = graph.Edges.SelectMany(e => new[] { (Node: e.LeftNode, Pin: e.LeftPin, Peer: e.RightNode, PeerPin: e.RightPin),
            (Node: e.RightNode, Pin: e.RightPin, Peer: e.LeftNode, PeerPin: e.LeftPin) }).ToLookup(e => (e.Node, e.Pin));
        var boxes = new Dictionary<string, MapBox>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            var (lane, slot) = places[node.Key];
            int x = Margin + lane * Column, y = Margin + slot * Row;
            var ranked = node.Pins.Select(pin =>
            {
                var links = ends[(node.Key, pin.Key)].ToArray();
                var peers = links.Select(e => places[e.Peer]).ToArray();
                var side = PinSideFor(peers, lane, slot);
                bool vertical = side is MapPinSide.Top or MapPinSide.Bottom;
                double rank = peers.Length == 0 ? slot + .75 : vertical ? peers.Average(p => p.Lane) :
                    peers.Average(p => p.Slot - (p.Slot == slot ? .2 * Math.Abs(p.Lane - lane) : 0));
                int bias = peers.Length == 0 ? 0 : Math.Sign(rank - (vertical ? lane : slot));
                // 並行線では両端が同じ順に並ぶよう、一方の箱のピンを共通の基準にする。
                string order = links.Length == 1 && string.CompareOrdinal(node.Key, links[0].Peer) > 0
                    ? links[0].Peer + "/" + links[0].PeerPin : node.Key + "/" + pin.Key;
                return (Pin: pin, Side: side, Rank: rank, Order: order, Bias: bias);
            }).OrderBy(p => p.Rank).ThenBy(p => p.Order, StringComparer.Ordinal)
                .ThenBy(p => p.Pin.Endpoint.Port).ThenBy(p => p.Pin.Key, StringComparer.Ordinal).ToArray();
            var pins = new Dictionary<string, MapPinPlacement>(StringComparer.Ordinal);
            foreach (var side in Enum.GetValues<MapPinSide>())
            {
                PlacePins(pins, ranked.Where(p => p.Side == side).Select(p => (p.Pin.Key, p.Bias)).ToArray(), x, y, side);
            }
            boxes.Add(node.Key, new(x, y, BoxWidth, BoxHeight, pins));
        }
        return boxes;
    }

    /// @brief 大きい方向成分で面を選ぶ。同じ箱や未接続のピンは従来どおり右へ出す。
    private static MapPinSide PinSideFor((int Lane, int Slot)[] peers, int lane, int slot)
    {
        if (peers.Length == 0)
        {
            return MapPinSide.Right;
        }
        return peers.Select(p =>
        {
            int dx = (p.Lane - lane) * Column, dy = (p.Slot - slot) * Row;
            return Math.Abs(dy) > Math.Abs(dx) ? (dy < 0 ? MapPinSide.Top : MapPinSide.Bottom)
                : dx < 0 ? MapPinSide.Left : MapPinSide.Right;
        }).GroupBy(side => side).OrderByDescending(group => group.Count()).ThenBy(group => group.Key).First().Key;
    }

    private static void PlacePins(Dictionary<string, MapPinPlacement> pins, (string Key, int Bias)[] keys, int x, int y, MapPinSide side)
    {
        bool vertical = side is MapPinSide.Top or MapPinSide.Bottom;
        int size = vertical ? BoxWidth : BoxHeight;
        for (int i = 0; i < keys.Length; i++)
        {
            int at = 12 + (size - 24) * (i + 1) / (keys.Length + 1);
            // 一本だけのときは、角そのものを避けつつ相手側の角へ寄せる。
            if (keys.Length == 1)
            {
                at += keys[i].Bias * ((size - 24) / 4);
            }
            var point = vertical ? new MapPoint(x + at, y + (side == MapPinSide.Bottom ? BoxHeight : 0))
                : new MapPoint(x + (side == MapPinSide.Right ? BoxWidth : 0), y + at);
            pins.Add(keys[i].Key, new(point, side));
        }
    }

    /// @brief 交差の罰点を距離・折れの増加より重くする。再探索では現在の経路より悪くしない。
    private static void RouteEdge(MapEdge edge, Dictionary<string, MapBox> boxes, int slots,
        Dictionary<string, MapPoint[]> routes, Dictionary<string, Segment[]> occupied, bool preferStraight, MapPoint[]? keep = null)
    {
        var leftBox = boxes[edge.LeftNode];
        var rightBox = boxes[edge.RightNode];
        var a = leftBox.Pins[edge.LeftPin];
        var b = rightBox.Pins[edge.RightPin];
        bool internalOnly = leftBox.X < ExternalZoneStart && rightBox.X < ExternalZoneStart;
        var best = keep;
        Segment[] bestSegments = keep is null ? [] : Segments(keep);
        int bestCost = keep is null ? int.MaxValue : RouteCost(bestSegments, occupied.Values);
        foreach (var path in Candidates(a, b, slots, preferStraight))
        {
            // 同じ通信口に戻る候補が一点に縮んだ場合は、折り返す別候補を選ぶ。
            if (path.Length < 2)
            {
                continue;
            }
            // 両端がこの PC の通信は、迂回しても外部エリアに出さない。
            if (internalOnly && path.Any(p => p.X >= ExternalZoneStart))
            {
                continue;
            }
            var segments = Segments(path);
            if (segments.Any(s => boxes.Values.Any(s.Hits)))
            {
                continue;
            }
            int cost = RouteCost(segments, occupied.Values);
            if (cost < bestCost)
            {
                best = path;
                bestSegments = segments;
                bestCost = cost;
            }
        }
        routes[edge.Key] = best ?? throw new InvalidOperationException("通行可能な配線経路がありません。");
        occupied.Add(edge.Key, bestSegments);
    }

    /// @brief 縦のレーンに複数トラックを作り、水平通路を少しずらした経路も候補にする。
    private static IEnumerable<MapPoint[]> Candidates(MapPinPlacement a, MapPinPlacement b, int slots, bool preferStraight)
    {
        var start = a.Point;
        var end = b.Point;
        // 両端から正しく外側へ出る場合だけ直結する。真上・真下の直結は折れ線モードでも使える。
        if (a.Faces(end) && b.Faces(start) && (preferStraight || start.X == end.X || start.Y == end.Y))
        {
            yield return [start, end];
        }
        if (!a.Horizontal || !b.Horizontal)
        {
            foreach (var candidate in VerticalPortCandidates(a, b))
            {
                yield return candidate;
            }
            yield break;
        }
        var rows = Enumerable.Range(0, slots + 1)
            .SelectMany(i => new[] { Margin - 16 + Row * i, Margin - 4 + Row * i })
            .OrderBy(y => Math.Abs(start.Y - y) + Math.Abs(end.Y - y))
            .ThenBy(y => Math.Abs((start.Y + end.Y) / 2 - y)).ThenBy(y => y)
            .Take(8).Concat([start.Y, end.Y]).Distinct().ToArray();
        foreach (int offA in TrackOffsets)
        {
            int ax = a.Exit(offA).X;
            foreach (int offB in TrackOffsets)
            {
                int bx = b.Exit(offB).X;
                foreach (int y in rows)
                {
                    yield return Simplify([start, new(ax, start.Y), new(ax, y), new(bx, y), new(bx, end.Y), end]);
                }
            }
        }
    }

    /// @brief 上下ピンを行間に出し、必要なら箱列の外にある縦通路を通す。
    private static IEnumerable<MapPoint[]> VerticalPortCandidates(MapPinPlacement a, MapPinPlacement b)
    {
        foreach (int offset in new[] { 16, 26 })
        {
            var u = a.Exit(offset);
            var v = b.Exit(offset);
            yield return Simplify([a.Point, u, new(u.X, v.Y), v, b.Point]);
            yield return Simplify([a.Point, u, new(v.X, u.Y), v, b.Point]);
            foreach (int x in new[] { 4, Margin + BoxWidth + 36, Margin + BoxWidth + Column + 36, Margin + BoxWidth + 2 * Column + 36 })
            {
                foreach (int rowA in EscapeRows(a, u))
                {
                    foreach (int rowB in EscapeRows(b, v))
                    {
                        yield return Simplify([a.Point, u, new(u.X, rowA), new(x, rowA), new(x, rowB),
                            new(v.X, rowB), v, b.Point]);
                    }
                }
            }
        }
    }

    private static IEnumerable<int> EscapeRows(MapPinPlacement pin, MapPoint exit)
    {
        if (!pin.Horizontal)
        {
            yield return exit.Y;
            yield break;
        }
        int boxTop = Margin + ((pin.Point.Y - Margin) / Row) * Row;
        yield return boxTop - 11;
        yield return boxTop + BoxHeight + 11;
    }

    /// @brief 重複点や引き返しを取り除き、描画側が両端の実際の進行方向を読める形にする。
    private static MapPoint[] Simplify(MapPoint[] points)
    {
        var result = new List<MapPoint>(points.Length);
        foreach (var point in points)
        {
            if (result.Count >= 2 && ((result[^2].X == point.X && result[^1].X == point.X) ||
                (result[^2].Y == point.Y && result[^1].Y == point.Y)))
            {
                result.RemoveAt(result.Count - 1);
            }
            if (result.Count == 0 || result[^1] != point)
            {
                result.Add(point);
            }
        }
        return result.ToArray();
    }

    private static Segment[] Segments(MapPoint[] path)
    {
        var result = new Segment[path.Length - 1];
        for (int i = 0; i < result.Length; i++)
        {
            var a = path[i];
            var b = path[i + 1];
            bool ordered = a.X < b.X || (a.X == b.X && a.Y < b.Y);
            result[i] = ordered ? new(a, b, i == 0, i == result.Length - 1)
                : new(b, a, i == result.Length - 1, i == 0);
        }
        return result;
    }

    private static int RouteCost(Segment[] segments, IEnumerable<Segment[]> occupied) =>
        segments.Sum(s => s.Length) + 12 * segments.Length + ConflictCost(segments, occupied);

    private static int ConflictCost(Segment[] segments, IEnumerable<Segment[]> occupied)
    {
        int cost = 0;
        foreach (var other in occupied)
        {
            foreach (var a in segments)
            {
                foreach (var b in other)
                {
                    cost += a.Conflict(b);
                }
            }
        }
        return cost;
    }

    private readonly record struct Segment(MapPoint A, MapPoint B, bool AtPortA, bool AtPortB)
    {
        private bool Vertical => A.X == B.X;
        private bool Diagonal => !Vertical && A.Y != B.Y;
        internal int Length => (int)Math.Round(MapFlowMotion.Distance(A, B));

        internal bool Hits(MapBox box)
        {
            if (Vertical)
            {
                return A.X > box.X && A.X < box.X + box.Width && A.Y < box.Y + box.Height && B.Y > box.Y;
            }
            // 箱の横幅と重なる区間だけを調べ、端のピンに接するだけなら衝突にしない。
            int from = Math.Max(A.X, box.X), to = Math.Min(B.X, box.X + box.Width);
            if (from >= to)
            {
                return false;
            }
            double slope = (double)(B.Y - A.Y) / (B.X - A.X);
            double y1 = A.Y + (from - A.X) * slope, y2 = A.Y + (to - A.X) * slope;
            return Math.Min(y1, y2) < box.Y + box.Height && Math.Max(y1, y2) > box.Y;
        }

        /// @brief 完全一致だけでなく部分重複・直交・折れ点への接触を区別する。
        internal int Conflict(Segment other)
        {
            // 斜めの候補では外積で線分同士の交差を判定する。直交区間には既存の平行間隔の罰点を適用する。
            if (Diagonal || other.Diagonal)
            {
                return DiagonalConflict(other);
            }
            if (Vertical != other.Vertical)
            {
                var v = Vertical ? this : other;
                var h = Vertical ? other : this;
                return v.A.X >= h.A.X && v.A.X <= h.B.X && h.A.Y >= v.A.Y && h.A.Y <= v.B.Y ? 950 : 0;
            }
            if (Vertical && A.X == other.A.X)
            {
                return Overlap(A.Y, B.Y, other.A.Y, other.B.Y) * 9;
            }
            if (!Vertical && A.Y == other.A.Y)
            {
                int overlap = Overlap(A.X, B.X, other.A.X, other.B.X);
                // 同じピンから分岐する線の短い共通部分は交差として扱わない。
                bool sameStem = (AtPortA && other.AtPortA && A == other.A) || (AtPortB && other.AtPortB && B == other.B);
                return Math.Max(0, overlap - (sameStem ? TrackOffsets[0] : 0)) * 9;
            }
            // 同じ向きに長く並ぶ線は、12 DIP未満の隙間に集中しないようにする。
            int gap = Vertical ? Math.Abs(A.X - other.A.X) : Math.Abs(A.Y - other.A.Y);
            int overlapLength = Vertical ? Overlap(A.Y, B.Y, other.A.Y, other.B.Y)
                : Overlap(A.X, B.X, other.A.X, other.B.X);
            return gap < 12 ? Math.Min(250, overlapLength * (12 - gap) / 12) : 0;
        }

        private int DiagonalConflict(Segment other)
        {
            int start = Cross(A, B, other.A), end = Cross(A, B, other.B);
            if (start == 0 && end == 0)
            {
                int overlap = Overlap(A.X, B.X, other.A.X, other.B.X);
                bool sharedPort = (AtPortA && other.AtPortA && A == other.A) ||
                    (AtPortB && other.AtPortB && B == other.B);
                return Math.Max(0, overlap - (sharedPort ? TrackOffsets[0] : 0)) * 9;
            }
            if (Math.Max(A.X, other.A.X) > Math.Min(B.X, other.B.X) ||
                Math.Max(Math.Min(A.Y, B.Y), Math.Min(other.A.Y, other.B.Y)) > Math.Min(Math.Max(A.Y, B.Y), Math.Max(other.A.Y, other.B.Y)))
            {
                return 0;
            }
            // 共通ピンから違う方向へ出る正常な分岐を交差として数えない。
            if (AtPortA && (other.AtPortA && A == other.A || other.AtPortB && A == other.B) ||
                AtPortB && (other.AtPortA && B == other.A || other.AtPortB && B == other.B))
            {
                return 0;
            }
            int near = Cross(other.A, other.B, A), far = Cross(other.A, other.B, B);
            return Math.Sign(start) * Math.Sign(end) <= 0 && Math.Sign(near) * Math.Sign(far) <= 0 ? 950 : 0;
        }

        private static int Cross(MapPoint a, MapPoint b, MapPoint c) =>
            (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        private static int Overlap(int from1, int to1, int from2, int to2) =>
            Math.Max(0, Math.Min(to1, to2) - Math.Max(from1, from2));
    }
}
