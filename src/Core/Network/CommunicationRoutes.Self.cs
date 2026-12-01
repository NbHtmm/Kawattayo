namespace ShareFileWatch;

internal static partial class CommunicationRoutes
{
    /// @brief 自プロセス内の接続だけを箱の外に描く。通常の配線にはこの経路を含めない。
    internal static MapPoint[] SelfLinkRoute(MapBox box, string source, string target)
    {
        const int gap = 10;
        var a = box.Pins[source];
        var b = box.Pins[target];
        var start = a.Exit(gap);
        var end = b.Exit(gap);
        if (a.Point == b.Point)
        {
            var inner = a.Exit(gap / 2);
            // 同一ピンの送受信も一点にならないよう、箱の外に小さいループを描く。
            MapPoint Offset(MapPoint p, int delta) => a.Horizontal ? p with { Y = p.Y + delta } : p with { X = p.X + delta };
            return [a.Point, Offset(inner, -6), Offset(start, -6), Offset(start, 6), Offset(inner, 6), a.Point];
        }
        if (a.Side == b.Side) return Simplify([a.Point, start, end, b.Point]);

        MapPoint[] corners = [new(box.X - gap, box.Y - gap), new(box.X + box.Width + gap, box.Y - gap),
            new(box.X + box.Width + gap, box.Y + box.Height + gap), new(box.X - gap, box.Y + box.Height + gap)];
        int Face(MapPinSide side) => side switch
        {
            MapPinSide.Top => 0, MapPinSide.Right => 1, MapPinSide.Bottom => 2, _ => 3
        };
        MapPoint[] Around(int step)
        {
            var points = new List<MapPoint> { a.Point, start };
            for (int face = Face(a.Side); face != Face(b.Side); face = (face + step + 4) % 4)
                points.Add(corners[step > 0 ? (face + 1) % 4 : face]);
            points.Add(end);
            points.Add(b.Point);
            return Simplify(points.ToArray());
        }
        var clockwise = Around(1);
        var counterclockwise = Around(-1);
        return Segments(clockwise).Sum(s => s.Length) <= Segments(counterclockwise).Sum(s => s.Length)
            ? clockwise : counterclockwise;
    }
}
