namespace ShareFileWatch;

/// @brief 固定した矩形と端子だけを受け取る、描画・観測処理から独立した直交ルーター。
internal static class OrthogonalRouter
{
    private const int Clearance = 8, RailSpacing = 8;
    private const int BendCost = 24, CrossingCost = 240, SharedCost = 18, NearbyCost = 2;
    private const int MaxVertices = 250_000, MaxSearchSteps = 8_000, RerouteLimit = 12;

    internal readonly record struct Obstacle(int Left, int Top, int Right, int Bottom)
    {
        internal Obstacle Inflate(int by) => new(Left - by, Top - by, Right + by, Bottom + by);
        internal bool Hits(MapPoint a, MapPoint b) => a.X == b.X
            ? a.X > Left && a.X < Right && Math.Min(a.Y, b.Y) < Bottom && Math.Max(a.Y, b.Y) > Top
            : a.Y > Top && a.Y < Bottom && Math.Min(a.X, b.X) < Right && Math.Max(a.X, b.X) > Left;
    }

    internal readonly record struct Port(MapPoint Point, MapPinSide Side)
    {
        internal MapPoint Escape => Side switch
        {
            MapPinSide.Left => Point with { X = Point.X - Clearance },
            MapPinSide.Right => Point with { X = Point.X + Clearance },
            MapPinSide.Top => Point with { Y = Point.Y - Clearance },
            _ => Point with { Y = Point.Y + Clearance }
        };
        internal int Heading => Side switch { MapPinSide.Right => 0, MapPinSide.Bottom => 1, MapPinSide.Left => 2, _ => 3 };
        internal int Axis => Heading % 2;
    }

    internal sealed record Wire(string Id, Port Source, Port Target, int MaxX = int.MaxValue);

    internal static Dictionary<string, MapPoint[]> Route(IReadOnlyList<Obstacle> boxes, IReadOnlyList<Wire> wires)
    {
        if (wires.Count == 0) return new(StringComparer.Ordinal);
        var obstacles = boxes.Select(box => box.Inflate(Clearance)).ToArray();
        var exits = wires.SelectMany(wire => new[] { wire.Source.Escape, wire.Target.Escape }).ToArray();
        var limits = wires.Where(wire => wire.MaxX != int.MaxValue).Select(wire => wire.MaxX);
        // 通れる縦横のレールを一度だけ作る。余白の外にもレールを用意し、同じ通路内に複数本を通す。
        var xs = Rails(obstacles.SelectMany(b => new[] { b.Left, b.Right }).Concat(exits.Select(p => p.X)))
            .Concat(limits).Distinct().Order().ToArray();
        var ys = Rails(obstacles.SelectMany(b => new[] { b.Top, b.Bottom }).Concat(exits.Select(p => p.Y)))
            .Distinct().Order().ToArray();
        if ((long)xs.Length * ys.Length > MaxVertices) return new(StringComparer.Ordinal);
        return new Scene(xs, ys, obstacles).Route(boxes, wires);

        static IEnumerable<int> Rails(IEnumerable<int> coordinates) => coordinates.Distinct()
            .SelectMany(x => new[] { x - RailSpacing, x, x + RailSpacing });
    }

    private sealed class Scene
    {
        private readonly int[] _xs, _ys;
        private readonly int _columns;
        private readonly Dictionary<int, int> _column, _row;
        // 各頂点から右・下に進む一区間の通行可否。使用数は永続設定ではなく、一回の配線の中だけで共有する。
        private readonly bool[] _blocked;
        private readonly int[] _usage, _through, _distance, _parent;

        internal Scene(int[] xs, int[] ys, Obstacle[] boxes)
        {
            _xs = xs;
            _ys = ys;
            _columns = xs.Length;
            _column = xs.Select((x, i) => (x, i)).ToDictionary(p => p.x, p => p.i);
            _row = ys.Select((y, i) => (y, i)).ToDictionary(p => p.y, p => p.i);
            int length = 2 * xs.Length * ys.Length;
            _blocked = new bool[length];
            _usage = new int[length];
            _through = new int[length];
            _distance = new int[2 * length];
            _parent = new int[2 * length];
            foreach (var obstacle in boxes)
            {
                int l = _column[obstacle.Left], r = _column[obstacle.Right];
                int t = _row[obstacle.Top], b = _row[obstacle.Bottom];
                for (int y = t; y <= b; y++)
                for (int x = l; x <= r; x++)
                {
                    int cell = y * _columns + x;
                    if (y > t && y < b && x < r) _blocked[2 * cell] = true;
                    if (x > l && x < r && y < b) _blocked[2 * cell + 1] = true;
                }
            }
        }

        internal Dictionary<string, MapPoint[]> Route(IReadOnlyList<Obstacle> boxes, IReadOnlyList<Wire> wires)
        {
            var paths = new Dictionary<string, int[]>(StringComparer.Ordinal);
            var ordered = wires.OrderBy(wire => wire.Id, StringComparer.Ordinal).ToArray();
            foreach (var wire in ordered)
            {
                if (wire.Source.Point == wire.Target.Point || boxes.Any(box =>
                    box.Hits(wire.Source.Point, wire.Source.Escape) || box.Hits(wire.Target.Point, wire.Target.Escape))) continue;
                if (Search(wire) is not { } path) continue;
                paths.Add(wire.Id, path);
                Occupy(path, 1);
            }

            // 混んだ通路だけを引き直す。既存線を障害物扱いにはせず、代案が良い場合に限って切り替える。
            foreach (var wire in ordered.Where(w => paths.TryGetValue(w.Id, out var path) && HasSharedRail(path)).Take(RerouteLimit))
            {
                var before = paths[wire.Id];
                Occupy(before, -1);
                if (Search(wire) is { } candidate && PathCost(candidate, wire) < PathCost(before, wire))
                    paths[wire.Id] = candidate;
                Occupy(paths[wire.Id], 1);
            }

            var result = new Dictionary<string, MapPoint[]>(StringComparer.Ordinal);
            foreach (var wire in ordered)
            {
                if (!paths.TryGetValue(wire.Id, out var path)) continue;
                result.Add(wire.Id, Compact([wire.Source.Point, .. path.Select(PointAt), wire.Target.Point]));
            }
            return result;
        }

        private int[]? Search(Wire wire)
        {
            int start = CellAt(wire.Source.Escape), goal = CellAt(wire.Target.Escape);
            int goalX = goal % _columns, goalY = goal / _columns;
            if (wire.Source.Point.X > wire.MaxX || wire.Target.Point.X > wire.MaxX ||
                wire.Source.Escape.X > wire.MaxX || wire.Target.Escape.X > wire.MaxX) return null;

            Array.Fill(_distance, int.MaxValue);
            var queue = new PriorityQueue<(int State, int Cost), (int Estimate, int Sequence)>();
            int initial = 4 * start + wire.Source.Heading;
            int sequence = 0;
            _distance[initial] = 0;
            _parent[initial] = -1;
            queue.Enqueue((initial, 0), (0, sequence++));
            int best = int.MaxValue, end = -1, steps = 0;
            while (queue.TryDequeue(out var item, out var priority))
            {
                if (priority.Estimate >= best) break;
                if (item.Cost != _distance[item.State]) continue;
                if (++steps > MaxSearchSteps) break;
                int cell = item.State / 4, heading = item.State % 4;
                int x = cell % _columns, y = cell / _columns;
                if (cell == goal)
                {
                    if (heading == wire.Target.Heading) continue;
                    int cost = item.Cost + (heading % 2 == wire.Target.Axis ? 0 : BendCost);
                    if (cost < best) (best, end) = (cost, item.State);
                    continue;
                }

                if (x > 0) Try(cell - 1, 2);
                if (x + 1 < _columns && _xs[x + 1] <= wire.MaxX) Try(cell + 1, 0);
                if (y > 0) Try(cell - _columns, 3);
                if (y + 1 < _ys.Length) Try(cell + _columns, 1);

                void Try(int to, int direction)
                {
                    if (((heading + 2) % 4) == direction) return;
                    int axis = direction % 2;
                    int link = 2 * Math.Min(cell, to) + axis;
                    if (_blocked[link]) return;
                    int cost = item.Cost + StepCost(cell, to, axis, heading % 2);
                    int state = 4 * to + direction;
                    if (cost >= _distance[state]) return;
                    _distance[state] = cost;
                    _parent[state] = item.State;
                    int remaining = Math.Abs(_xs[to % _columns] - _xs[goalX]) +
                        Math.Abs(_ys[to / _columns] - _ys[goalY]);
                    queue.Enqueue((state, cost), (cost + remaining, sequence++));
                }
            }

            if (end < 0) return null;
            var path = new List<int>();
            for (int state = end; state >= 0; state = _parent[state]) path.Add(state / 4);
            path.Reverse();
            return path.ToArray();
        }

        private int StepCost(int from, int to, int axis, int previous)
        {
            int low = Math.Min(from, to);
            int index = 2 * low + axis;
            var a = PointAt(from);
            var b = PointAt(to);
            int length = Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
            int cost = length + (previous == axis ? 0 : BendCost) + _usage[index] * length * SharedCost;
            if (previous == axis) cost += _through[2 * from + (1 - axis)] * CrossingCost;
            int column = low % _columns, row = low / _columns;
            if (axis == 0)
            {
                if (row > 0 && _ys[row] - _ys[row - 1] < RailSpacing) cost += _usage[index - 2 * _columns] * length * NearbyCost;
                if (row + 1 < _ys.Length && _ys[row + 1] - _ys[row] < RailSpacing) cost += _usage[index + 2 * _columns] * length * NearbyCost;
            }
            else
            {
                if (column > 0 && _xs[column] - _xs[column - 1] < RailSpacing) cost += _usage[index - 2] * length * NearbyCost;
                if (column + 1 < _columns && _xs[column + 1] - _xs[column] < RailSpacing) cost += _usage[index + 2] * length * NearbyCost;
            }
            return cost;
        }

        private int PathCost(int[] path, Wire wire)
        {
            int axis = wire.Source.Axis, cost = 0;
            for (int i = 1; i < path.Length; i++)
            {
                int next = AxisBetween(path[i - 1], path[i]);
                cost += StepCost(path[i - 1], path[i], next, axis);
                axis = next;
            }
            return cost + (axis == wire.Target.Axis ? 0 : BendCost);
        }

        private void Occupy(int[] path, int amount)
        {
            for (int i = 1; i < path.Length; i++)
            {
                int axis = AxisBetween(path[i - 1], path[i]);
                _usage[2 * Math.Min(path[i - 1], path[i]) + axis] += amount;
                if (i + 1 < path.Length && AxisBetween(path[i], path[i + 1]) == axis)
                    _through[2 * path[i] + axis] += amount;
            }
        }

        private bool HasSharedRail(int[] path)
        {
            for (int i = 1; i < path.Length; i++)
            {
                int axis = AxisBetween(path[i - 1], path[i]);
                if (_usage[2 * Math.Min(path[i - 1], path[i]) + axis] > 1 ||
                    _through[2 * path[i - 1] + (1 - axis)] > 0) return true;
            }
            return false;
        }

        private int AxisBetween(int a, int b) => Math.Abs(a - b) == 1 ? 0 : 1;
        private int CellAt(MapPoint p) => _row[p.Y] * _columns + _column[p.X];
        private MapPoint PointAt(int cell) => new(_xs[cell % _columns], _ys[cell / _columns]);

        private static MapPoint[] Compact(MapPoint[] points)
        {
            var result = new List<MapPoint>();
            foreach (var p in points)
            {
                if (result.Count > 0 && p == result[^1]) continue;
                if (result.Count >= 2 &&
                    (p.X == result[^1].X && p.X == result[^2].X || p.Y == result[^1].Y && p.Y == result[^2].Y))
                    result[^1] = p;
                else result.Add(p);
            }
            return result.ToArray();
        }
    }
}
