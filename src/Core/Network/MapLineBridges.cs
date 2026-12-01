namespace ShareFileWatch;

internal sealed record MapDisplayRoute(MapPoint[] Points, MapPoint[][] Bridges);

/// @brief 経路は変えず、接続されていない線が実際に交差する所だけ小さなアーチを付ける。
internal static class MapLineBridges
{
    private const int HalfSpan = 9, Height = 7, Clearance = 5;
    private readonly record struct Segment(MapPoint Start, MapPoint End)
    {
        internal double Length => MapFlowMotion.Distance(Start, End);
        internal double X => End.X - (double)Start.X;
        internal double Y => End.Y - (double)Start.Y;
    }

    private readonly record struct Arch(double At, MapPoint[] Points, int Left, int Top, int Right, int Bottom)
    {
        internal bool Overlaps(Arch other) => Left <= other.Right && Right >= other.Left &&
            Top <= other.Bottom && Bottom >= other.Top;
    }

    internal static Dictionary<string, MapDisplayRoute> Decorate(MapDrawing drawing)
    {
        var routes = drawing.Routes.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        var segments = routes.Select(pair => pair.Value.Zip(pair.Value.Skip(1), (a, b) => new Segment(a, b)).ToArray()).ToArray();
        var arches = new List<Arch>();
        var assigned = new Dictionary<(int Route, int Segment), List<Arch>>();
        for (int i = 0; i < routes.Length; i++)
        for (int j = i + 1; j < routes.Length; j++)
        for (int a = 0; a < segments[i].Length; a++)
        for (int b = 0; b < segments[j].Length; b++)
        {
            var first = segments[i][a];
            var second = segments[j][b];
            if (!TryCross(first, second, out double onFirst, out double onSecond)) continue;

            // 水平に近い線を優先。片側に空間がなければもう片側を試す。
            bool firstMoreHorizontal = Math.Abs(first.X) / first.Length > Math.Abs(second.X) / second.Length;
            if (firstMoreHorizontal)
            {
                if (!Assign(i, a, first, onFirst)) Assign(j, b, second, onSecond);
            }
            else if (!Assign(j, b, second, onSecond))
            {
                Assign(i, a, first, onFirst);
            }
        }

        var result = new Dictionary<string, MapDisplayRoute>(StringComparer.Ordinal);
        for (int i = 0; i < routes.Length; i++)
        {
            var points = new List<MapPoint> { routes[i].Value[0] };
            var bridges = new List<MapPoint[]>();
            for (int s = 0; s < segments[i].Length; s++)
            {
                if (assigned.TryGetValue((i, s), out var jumps))
                {
                    foreach (var arch in jumps.OrderBy(item => item.At))
                    {
                        points.AddRange(arch.Points);
                        bridges.Add(arch.Points);
                    }
                }
                points.Add(segments[i][s].End);
            }
            result.Add(routes[i].Key, bridges.Count == 0
                ? new(routes[i].Value, []) : new(points.ToArray(), bridges.ToArray()));
        }
        return result;

        bool Assign(int route, int index, Segment segment, double fraction)
        {
            double length = segment.Length;
            double along = fraction * length;
            if (along < HalfSpan + Clearance || length - along < HalfSpan + Clearance) return false;
            var unitX = segment.X / length;
            var unitY = segment.Y / length;
            // 進行方向にかかわらず、水平付近なら上、縦付近なら右へ出す。
            double sign = Math.Abs(unitX) >= Math.Abs(unitY)
                ? (unitX > 0 ? -1 : 1) : (unitY > 0 ? -1 : 1);
            for (int side = 0; side < 2; side++, sign = -sign)
            {
                var points = new MapPoint[9];
                for (int k = 0; k < points.Length; k++)
                {
                    double t = k / (points.Length - 1.0);
                    double offset = along + (2 * t - 1) * HalfSpan;
                    double lift = Height * Math.Sin(t * Math.PI) * sign;
                    points[k] = new((int)Math.Round(segment.Start.X + unitX * offset - unitY * lift),
                        (int)Math.Round(segment.Start.Y + unitY * offset + unitX * lift));
                }
                var arch = new Arch(along, points, points.Min(p => p.X) - Clearance, points.Min(p => p.Y) - Clearance,
                    points.Max(p => p.X) + Clearance, points.Max(p => p.Y) + Clearance);
                // 別エリアを塗りつぶしたり、ピンや箱や別のアーチにかぶせたりしない。
                if (arch.Left < 0 || arch.Top < 0 || arch.Right >= drawing.Width || arch.Bottom >= drawing.Height ||
                    (arch.Left < drawing.ExternalZoneStart && arch.Right >= drawing.ExternalZoneStart) ||
                    drawing.Boxes.Values.Any(box => arch.Left <= box.X + box.Width && arch.Right >= box.X &&
                        arch.Top <= box.Y + box.Height && arch.Bottom >= box.Y) ||
                    arches.Any(other => arch.Overlaps(other))) continue;

                if (!assigned.TryGetValue((route, index), out var jumps)) assigned.Add((route, index), jumps = []);
                jumps.Add(arch);
                arches.Add(arch);
                return true;
            }
            return false;
        }
    }

    /// @brief 共有ピン・折れ点での接触や同一直線上の重なりは、交差として扱わない。
    private static bool TryCross(Segment a, Segment b, out double t, out double u)
    {
        t = u = 0;
        double cross = a.X * b.Y - a.Y * b.X;
        if (Math.Abs(cross) < 0.001 ||
            Math.Abs(cross) < 0.35 * a.Length * b.Length) return false;
        double x = b.Start.X - (double)a.Start.X, y = b.Start.Y - (double)a.Start.Y;
        t = (x * b.Y - y * b.X) / cross;
        u = (x * a.Y - y * a.X) / cross;
        return t is > 0 and < 1 && u is > 0 and < 1;
    }
}
