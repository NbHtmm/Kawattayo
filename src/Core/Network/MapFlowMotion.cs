namespace ShareFileWatch;

/// @brief ノードの両端とイベントを照合し、経路の距離で動くマーカーを計算する。
internal static class MapFlowMotion
{
    internal readonly record struct Key(string Protocol, string Source, string Destination);

    internal static Key Forward(MapEdge edge) => new(edge.Protocol, edge.LeftPin, edge.RightPin);
    internal static Key Backward(MapEdge edge) => new(edge.Protocol, edge.RightPin, edge.LeftPin);
    internal static Key EventKey(MapTraffic item) => new(item.Protocol, CommunicationMap.PinKey(item.Protocol, item.Source),
        CommunicationMap.PinKey(item.Protocol, item.Destination));

    /// @brief 始点から終点までの実距離で補間する。折れ曲がりの短い区間だけが遅くならない。
    internal static (double X, double Y) Sample(MapPoint[] path, double fraction, bool reverse)
    {
        double phase = Math.Clamp(fraction, 0, 1);
        double total = 0;
        for (int i = 1; i < path.Length; i++)
        {
            total += Distance(path[i - 1], path[i]);
        }
        double distance = total * (reverse ? 1 - phase : phase);
        for (int i = 1; i < path.Length; i++)
        {
            var a = path[i - 1];
            var b = path[i];
            double length = Distance(a, b);
            // 重複点は距離がないので補間から外す。
            if (length > 0 && distance <= length)
            {
                double progress = distance / length;
                return (a.X + (b.X - a.X) * progress, a.Y + (b.Y - a.Y) * progress);
            }
            distance -= length;
        }
        return (path[^1].X, path[^1].Y);
    }

    internal static double Distance(MapPoint a, MapPoint b)
    {
        double x = b.X - a.X, y = b.Y - a.Y;
        return Math.Sqrt(x * x + y * y);
    }
}
