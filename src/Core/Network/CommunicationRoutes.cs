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
/// @brief 自動配置の列と行の数。既定はこの PC の 2 列と外部の 1 列で、行は置いた箱から決める。
internal readonly record struct MapGridShape(int Lanes, int ExternalLane, int Slots = 0)
{
    internal static MapGridShape Default => new(3, 2);
}
internal sealed record MapDrawing(IReadOnlyDictionary<string, MapBox> Boxes,
    IReadOnlyDictionary<string, MapPoint[]> Routes, int Width, int Height, int ExternalZoneStart);

/// @brief 相手の位置に合わせてピンを並べ、直線を優先しつつ箱と交差を避ける。
internal static partial class CommunicationRoutes
{
    private const int Margin = 24, BoxWidth = 138, BoxHeight = 60, ColumnGap = 119, RowGap = 46;
    private const int PinInset = 12, PinPitch = 20;
    private const int CrossingPenalty = 950, ManualRerouteLimit = 12;
    private static readonly int[] TrackOffsets = [20, 37, 54, 71];

    // 同じレーン・行の最大の箱に合わせ、サイズが変わっても通路の余白を保つ。
    private sealed record Grid(int[] Columns, int[] Rows, int[] Widths, int[] Heights, int ExternalLane)
    {
        internal int ExternalZoneStart => Columns[ExternalLane] - ColumnGap / 2;
        internal int Width => Columns[^1] - ColumnGap + Margin + 80;
        internal int Height => Math.Max(275, Rows[^1] - RowGap + Margin + 25);

        internal IEnumerable<int> VerticalTracks =>
            Widths.Select((width, i) => Columns[i] + width + 36).Prepend(4);

        internal MapPoint CommonExit(MapPinPlacement pin, (int Lane, int Slot) place) => pin.Side switch
        {
            MapPinSide.Left => pin.Point with { X = Columns[place.Lane] - 16 },
            MapPinSide.Right => pin.Point with { X = Columns[place.Lane] + Widths[place.Lane] + 16 },
            MapPinSide.Top => pin.Point with { Y = Rows[place.Slot] - 16 },
            _ => pin.Point with { Y = Rows[place.Slot] + Heights[place.Slot] + 16 }
        };
    }

    private readonly record struct RankedPin(MapPin Pin, MapPinSide Side, double Rank, string Order, int Bias);

    internal static MapDrawing Route(MapGraph graph, IReadOnlyDictionary<string, (int Lane, int Slot)> places,
        bool preferStraight = true, int? boundary = null, IReadOnlyDictionary<string, MapPoint>? positions = null,
        bool straightOnly = false, IReadOnlyDictionary<string, MapBoxSize>? sizes = null, MapGridShape? shape = null)
    {
        var (boxes, grid) = BuildBoxes(graph, places, sizes, shape ?? MapGridShape.Default);
        if (boundary.HasValue || positions is { Count: > 0 })
        {
            var (manual, split, width, height) = ArrangeManualPins(graph, boxes, grid, boundary,
                positions ?? new Dictionary<string, MapPoint>());
            if (straightOnly)
            {
                ImproveStraightPins(graph, manual);
                return new(manual, StraightRoutes(graph, manual), width, height, split);
            }
            var manualRoutes = preferStraight ? new(StringComparer.Ordinal) : RouteOrthogonally(graph, manual, split);
            var laid = manualRoutes.ToDictionary(pair => pair.Key, pair => Segments(pair.Value), StringComparer.Ordinal);
            var ordered = graph.Edges.OrderBy(e => e.Key, StringComparer.Ordinal).ToArray();
            foreach (var edge in ordered)
            {
                // 探索上限や狭すぎる通路で見つからなかった線だけ、従来の候補を試す。
                if (manualRoutes.ContainsKey(edge.Key) ||
                    FindManualRoute(edge, manual, split, preferStraight, laid.Values) is not { } route) continue;
                manualRoutes.Add(edge.Key, route);
                laid.Add(edge.Key, Segments(route));
            }
            if (!preferStraight) return FitDrawing(manual, manualRoutes, width, height, split);
            // 手動配置にも再配線を適用する。先に引いた線は、後の線との衝突が大きいものから見直す。
            var worst = ordered.Where(e => laid.ContainsKey(e.Key))
                .Select(e => (Edge: e, Cost: ConflictCost(laid[e.Key], laid.Where(p => p.Key != e.Key).Select(p => p.Value))))
                .Where(item => item.Cost >= CrossingPenalty).OrderByDescending(item => item.Cost).Take(ManualRerouteLimit).ToArray();
            foreach (var (edge, _) in worst)
            {
                laid.Remove(edge.Key);
                var revised = FindManualRoute(edge, manual, split, preferStraight, laid.Values, manualRoutes[edge.Key])!;
                manualRoutes[edge.Key] = revised;
                laid[edge.Key] = Segments(revised);
            }
            return FitDrawing(manual, manualRoutes, width, height, split);
        }
        if (straightOnly)
        {
            ImproveStraightPins(graph, boxes);
            return new(boxes, StraightRoutes(graph, boxes), grid.Width, grid.Height, grid.ExternalZoneStart);
        }
        var routes = preferStraight ? new(StringComparer.Ordinal) : RouteOrthogonally(graph, boxes, grid.ExternalZoneStart);
        var occupied = routes.ToDictionary(pair => pair.Key, pair => Segments(pair.Value), StringComparer.Ordinal);
        var edges = graph.Edges.OrderByDescending(e => Math.Abs(places[e.LeftNode].Lane - places[e.RightNode].Lane))
            .ThenBy(e => e.Key, StringComparer.Ordinal).ToArray();
        foreach (var edge in edges)
        {
            if (!routes.ContainsKey(edge.Key)) RouteEdge(edge, boxes, grid, places, routes, occupied, preferStraight);
        }
        if (!preferStraight) return FitDrawing(boxes, routes, grid.Width, grid.Height, grid.ExternalZoneStart);
        // 後から足した線と交差した先行ルートにも、同じ配置のまま別経路を一度試す。
        foreach (var edge in edges)
        {
            if (!occupied.Remove(edge.Key, out var current)) continue;
            if (ConflictCost(current, occupied.Values) > 0)
            {
                RouteEdge(edge, boxes, grid, places, routes, occupied, preferStraight, routes[edge.Key]);
            }
            else
            {
                occupied.Add(edge.Key, current);
            }
        }
        return FitDrawing(boxes, routes, grid.Width, grid.Height, grid.ExternalZoneStart);
    }

    private static MapDrawing FitDrawing(Dictionary<string, MapBox> boxes, Dictionary<string, MapPoint[]> routes,
        int width, int height, int boundary)
    {
        // 迂回レーンが箱の描画範囲をはみ出しても、線とその当たり判定を切らない。
        foreach (var p in routes.Values.SelectMany(path => path))
        {
            width = Math.Max(width, p.X + Margin);
            height = Math.Max(height, p.Y + Margin);
        }
        return new(boxes, routes, width, height, boundary);
    }

    private static bool LeavesFromPins(MapPoint[] path, MapPinPlacement a, MapPinPlacement b) =>
        path.Length >= 2 && a.Faces(path[1]) && b.Faces(path[^2]);

    /// @brief 障害物や交差の検査をせず、2つのピンを1区間で結ぶ。
    private static Dictionary<string, MapPoint[]> StraightRoutes(MapGraph graph, Dictionary<string, MapBox> boxes)
    {
        var routes = new Dictionary<string, MapPoint[]>(StringComparer.Ordinal);
        foreach (var edge in graph.Edges)
        {
            var a = boxes[edge.LeftNode].Pins[edge.LeftPin].Point;
            var b = boxes[edge.RightNode].Pins[edge.RightPin].Point;
            // 一つのピンから自分自身へは直線が見えない。ピン側の詳細には接続を残す。
            if (a != b) routes.Add(edge.Key, [a, b]);
        }
        return routes;
    }

    /// @brief 接続相手を基準にピンの向きを決め、面ごとの必要寸法から箱と通路を作る。
    private static (Dictionary<string, MapBox> Boxes, Grid Grid) BuildBoxes(
        MapGraph graph, IReadOnlyDictionary<string, (int Lane, int Slot)> places,
        IReadOnlyDictionary<string, MapBoxSize>? sizes, MapGridShape shape)
    {
        var ends = graph.Edges.SelectMany(e => new[] { (Node: e.LeftNode, Pin: e.LeftPin, Peer: e.RightNode, PeerPin: e.RightPin),
            (Node: e.RightNode, Pin: e.RightPin, Peer: e.LeftNode, PeerPin: e.LeftPin) }).ToLookup(e => (e.Node, e.Pin));
        // 計画済みの配置では、まだ出ていない箱の行と列も確保して、再生が進んでも図の大きさを変えない。
        int slots = Math.Max(Math.Max(1, shape.Slots), graph.Nodes.Select(n => places[n.Key].Slot + 1).DefaultIfEmpty().Max());
        int lanes = Math.Max(shape.Lanes, graph.Nodes.Select(n => places[n.Key].Lane + 1).DefaultIfEmpty().Max());
        int[] widths = Enumerable.Repeat(BoxWidth, lanes).ToArray();
        int[] heights = Enumerable.Repeat(BoxHeight, slots).ToArray();
        var plans = new Dictionary<string, (int Width, int Height, RankedPin[][] Pins)>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            var (lane, slot) = places[node.Key];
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
                string order = PinOrder(node.Key, pin.Key, links);
                return new RankedPin(pin, side, rank, order, bias);
            }).OrderBy(p => p.Rank).ThenBy(p => p.Order, StringComparer.Ordinal)
                .ThenBy(p => p.Pin.Endpoint.Port).ThenBy(p => p.Pin.Key, StringComparer.Ordinal).ToLookup(p => p.Side);
            RankedPin[][] sides = Enum.GetValues<MapPinSide>().Select(side => ranked[side].ToArray()).ToArray();
            int PinsOn(MapPinSide side) => sides[(int)side].Length;
            int width = SpanForPins(BoxWidth, Math.Max(PinsOn(MapPinSide.Top), PinsOn(MapPinSide.Bottom)));
            int height = SpanForPins(BoxHeight, Math.Max(PinsOn(MapPinSide.Left), PinsOn(MapPinSide.Right)));
            if (sizes?.TryGetValue(node.Key, out var requested) == true)
            {
                requested = requested.Normalize();
                width = Math.Max(width, requested.Width);
                height = Math.Max(height, requested.Height);
            }
            widths[lane] = Math.Max(widths[lane], width);
            heights[slot] = Math.Max(heights[slot], height);
            plans.Add(node.Key, (width, height, sides));
        }
        var grid = new Grid(GridOffsets(widths, ColumnGap), GridOffsets(heights, RowGap), widths, heights,
            Math.Clamp(shape.ExternalLane, 0, lanes));
        var boxes = new Dictionary<string, MapBox>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            var (lane, slot) = places[node.Key];
            var (width, height, sides) = plans[node.Key];
            int x = grid.Columns[lane], y = grid.Rows[slot];
            var pins = new Dictionary<string, MapPinPlacement>(StringComparer.Ordinal);
            var box = new MapBox(x, y, width, height, pins);
            foreach (var side in Enum.GetValues<MapPinSide>())
            {
                PlacePins(pins, sides[(int)side], box, side);
            }
            boxes.Add(node.Key, box);
        }
        return (boxes, grid);
    }

    private static string PinOrder(string node, string pin,
        (string Node, string Pin, string Peer, string PeerPin)[] links) =>
        links.Length == 1 && string.CompareOrdinal(node, links[0].Peer) > 0
            ? links[0].Peer + "/" + links[0].PeerPin : node + "/" + pin;

    /// @brief 縮小しても現在のピン同士の間隔とタイトルの寸法は確保する。
    internal static MapBoxSize Resize(MapBox box, int deltaX, int deltaY)
    {
        var sides = box.Pins.Values.ToLookup(pin => pin.Side);
        int minWidth = SpanForPins(BoxWidth, Math.Max(sides[MapPinSide.Top].Count(), sides[MapPinSide.Bottom].Count()));
        int minHeight = SpanForPins(BoxHeight, Math.Max(sides[MapPinSide.Left].Count(), sides[MapPinSide.Right].Count()));
        var requested = new MapBoxSize(box.Width + deltaX, box.Height + deltaY).Normalize();
        return new(Math.Max(requested.Width, minWidth), Math.Max(requested.Height, minHeight));
    }

    private static int SpanForPins(int minimum, int count) =>
        count < 2 ? minimum : Math.Max(minimum, 2 * PinInset + (count - 1) * PinPitch);

    private static int[] GridOffsets(int[] sizes, int gap)
    {
        var result = new int[sizes.Length + 1];
        result[0] = Margin;
        for (int i = 0; i < sizes.Length; i++)
        {
            result[i + 1] = result[i] + sizes[i] + gap;
        }
        return result;
    }

    /// @brief 別の列の相手には左右の面、同じ列の相手には上下の面を向ける。同じ箱や未接続のピンは従来どおり右へ出す。
    ///
    /// 列が違えば、何行離れていても列の間の通路を縦に通れる。上下の面から出すと、箱を回り込む線になる。
    private static MapPinSide PinSideFor((int Lane, int Slot)[] peers, int lane, int slot)
    {
        if (peers.Length == 0)
        {
            return MapPinSide.Right;
        }
        return peers.Select(p => p.Lane != lane ? (p.Lane < lane ? MapPinSide.Left : MapPinSide.Right)
                : p.Slot < slot ? MapPinSide.Top : p.Slot > slot ? MapPinSide.Bottom : MapPinSide.Right)
            .GroupBy(side => side).OrderByDescending(group => group.Count()).ThenBy(group => group.Key).First().Key;
    }

    private static void PlacePins(Dictionary<string, MapPinPlacement> pins, RankedPin[] keys, MapBox box, MapPinSide side)
    {
        bool vertical = side is MapPinSide.Top or MapPinSide.Bottom;
        int size = vertical ? box.Width : box.Height;
        for (int i = 0; i < keys.Length; i++)
        {
            // 少数の場合は従来通り中央に寄せる。多い場合もピン間隔は 20 DIP 未満にならない。
            int at = keys.Length switch
            {
                1 => size / 2 + keys[i].Bias * ((size - 2 * PinInset) / 4),
                2 => size / 2 + (i == 0 ? -1 : 1) * Math.Max(PinPitch / 2, (size - 2 * PinInset) / 6),
                _ => PinInset + (int)((long)(size - 2 * PinInset) * i / (keys.Length - 1))
            };
            var point = vertical ? new MapPoint(box.X + at, box.Y + (side == MapPinSide.Bottom ? box.Height : 0))
                : new MapPoint(box.X + (side == MapPinSide.Right ? box.Width : 0), box.Y + at);
            pins.Add(keys[i].Pin.Key, new(point, side));
        }
    }

    /// @brief 交差の罰点を距離・折れの増加より重くする。再探索では現在の経路より悪くしない。
    private static void RouteEdge(MapEdge edge, Dictionary<string, MapBox> boxes, Grid grid,
        IReadOnlyDictionary<string, (int Lane, int Slot)> places,
        Dictionary<string, MapPoint[]> routes, Dictionary<string, Segment[]> occupied, bool preferStraight, MapPoint[]? keep = null)
    {
        var leftBox = boxes[edge.LeftNode];
        var rightBox = boxes[edge.RightNode];
        var a = leftBox.Pins[edge.LeftPin];
        var b = rightBox.Pins[edge.RightPin];
        bool internalOnly = leftBox.X < grid.ExternalZoneStart && rightBox.X < grid.ExternalZoneStart;
        var best = keep;
        Segment[] bestSegments = keep is null ? [] : Segments(keep);
        int bestCost = keep is null ? int.MaxValue : RouteCost(bestSegments, occupied.Values);
        foreach (var path in Candidates(a, b, grid, places[edge.LeftNode], places[edge.RightNode], preferStraight))
        {
            // 簡略化で線が潰れたり、ピンの面に沿って出入りしたりする候補は除く。
            if (!LeavesFromPins(path, a, b))
            {
                continue;
            }
            // 両端がこの PC の通信は、迂回しても外部エリアに出さない。
            if (internalOnly && path.Any(p => p.X >= grid.ExternalZoneStart))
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
        if (best is null && FindManualRoute(edge, boxes, grid.ExternalZoneStart, preferStraight, occupied.Values) is { } fallback)
        {
            best = fallback;
            bestSegments = Segments(fallback);
        }
        // 高密度で全候補が詰まっても、他の線とピンは表示を続ける。
        if (best is null) return;
        routes[edge.Key] = best;
        occupied.Add(edge.Key, bestSegments);
    }

    /// @brief 縦のレーンに複数トラックを作り、水平通路を少しずらした経路も候補にする。
    private static IEnumerable<MapPoint[]> Candidates(MapPinPlacement a, MapPinPlacement b, Grid grid,
        (int Lane, int Slot) placeA, (int Lane, int Slot) placeB, bool preferStraight)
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
            foreach (var candidate in VerticalPortCandidates(a, b, grid, placeA, placeB))
            {
                yield return candidate;
            }
            yield break;
        }
        var rows = grid.Rows.SelectMany(y => new[] { y - 16, y - 4 })
            .OrderBy(y => Math.Abs(start.Y - y) + Math.Abs(end.Y - y))
            .ThenBy(y => Math.Abs((start.Y + end.Y) / 2 - y)).ThenBy(y => y)
            .Take(8).Concat([start.Y, end.Y]).Distinct().ToArray();
        foreach (int ax in TrackOffsets.Select(off => a.Exit(off).X).Append(grid.CommonExit(a, placeA).X).Distinct())
        {
            foreach (int bx in TrackOffsets.Select(off => b.Exit(off).X).Append(grid.CommonExit(b, placeB).X).Distinct())
            {
                foreach (int y in rows)
                {
                    yield return Simplify([start, new(ax, start.Y), new(ax, y), new(bx, y), new(bx, end.Y), end]);
                }
            }
        }
    }

    /// @brief 上下ピンを行間に出し、必要なら箱列の外にある縦通路を通す。
    private static IEnumerable<MapPoint[]> VerticalPortCandidates(MapPinPlacement a, MapPinPlacement b, Grid grid,
        (int Lane, int Slot) placeA, (int Lane, int Slot) placeB)
    {
        foreach (var (u, v) in new[] { (a.Exit(16), b.Exit(16)), (a.Exit(26), b.Exit(26)),
                     (grid.CommonExit(a, placeA), grid.CommonExit(b, placeB)) })
        {
            yield return Simplify([a.Point, u, new(u.X, v.Y), v, b.Point]);
            yield return Simplify([a.Point, u, new(v.X, u.Y), v, b.Point]);
            foreach (int x in grid.VerticalTracks)
            {
                foreach (int rowA in EscapeRows(a, u, grid, placeA.Slot))
                {
                    foreach (int rowB in EscapeRows(b, v, grid, placeB.Slot))
                    {
                        yield return Simplify([a.Point, u, new(u.X, rowA), new(x, rowA), new(x, rowB),
                            new(v.X, rowB), v, b.Point]);
                    }
                }
            }
        }
    }

    private static IEnumerable<int> EscapeRows(MapPinPlacement pin, MapPoint exit, Grid grid, int slot)
    {
        if (!pin.Horizontal)
        {
            yield return exit.Y;
            yield break;
        }
        yield return grid.Rows[slot] - 11;
        yield return grid.Rows[slot] + grid.Heights[slot] + 11;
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
                return v.A.X >= h.A.X && v.A.X <= h.B.X && h.A.Y >= v.A.Y && h.A.Y <= v.B.Y ? CrossingPenalty : 0;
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

        // 接続を共有する端点や、同一直線上での重なりは、内部同士の交差に含めない。
        internal bool ProperCrosses(Segment other) =>
            Math.Sign(Cross(A, B, other.A)) * Math.Sign(Cross(A, B, other.B)) < 0 &&
            Math.Sign(Cross(other.A, other.B, A)) * Math.Sign(Cross(other.A, other.B, B)) < 0;

        private int DiagonalConflict(Segment other)
        {
            long start = Cross(A, B, other.A), end = Cross(A, B, other.B);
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
            long near = Cross(other.A, other.B, A), far = Cross(other.A, other.B, B);
            return Math.Sign(start) * Math.Sign(end) <= 0 && Math.Sign(near) * Math.Sign(far) <= 0 ? CrossingPenalty : 0;
        }

        internal bool HitsAny(MapBox[] boxes)
        {
            foreach (var box in boxes)
                if (Hits(box)) return true;
            return false;
        }

        private static long Cross(MapPoint a, MapPoint b, MapPoint c) =>
            (long)(b.X - a.X) * (c.Y - a.Y) - (long)(b.Y - a.Y) * (c.X - a.X);

        private static int Overlap(int from1, int to1, int from2, int to2) =>
            Math.Max(0, Math.Min(to1, to2) - Math.Max(from1, from2));
    }
}
