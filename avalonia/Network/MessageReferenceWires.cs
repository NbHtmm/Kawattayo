using Avalonia;

namespace ShareFileWatch;

internal sealed record MessageReferenceWire(MessageReferenceEdge Edge, MapDisplayRoute Path, bool EnterFromRight);

/// <summary>参照先に向かう折れ線を引き、通信マップと同じ交差表示を適用する。</summary>
internal static class MessageReferenceWires
{
    internal static IReadOnlyList<MessageReferenceWire> Arrange(IReadOnlyList<MessageReferenceEdge> edges,
        IReadOnlyDictionary<string, Rect> boxes, int width, int height, double columnPitch, double topLane)
    {
        // 同じ列間を通る縦線を少しずつずらす。枝が折れ点で重ならず、交差する線を見分けやすい。
        var slots = new Dictionary<double, int>();
        var paths = new Dictionary<string, MapPoint[]>(StringComparer.Ordinal);
        string Key(int index) => index.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        for (int index = 0; index < edges.Count; index++)
        {
            var edge = edges[index];
            Rect from = boxes[edge.Source], to = boxes[edge.Target];
            int slot = slots.GetValueOrDefault(from.Left);
            slots[from.Left] = slot + 1;
            paths.Add(Key(index), Route(from, to, slot, columnPitch, topLane));
        }
        var mapBoxes = boxes.ToDictionary(box => box.Key, box => new MapBox((int)box.Value.X, (int)box.Value.Y,
            (int)box.Value.Width, (int)box.Value.Height, new Dictionary<string, MapPinPlacement>()), StringComparer.Ordinal);
        // 参照グラフに内部・外部の境界はない。箱と端点だけを避けてアーチを作る。
        var decorated = MapLineBridges.Decorate(new MapDrawing(mapBoxes, paths, width, height, width));
        return edges.Select((edge, index) => new MessageReferenceWire(edge, decorated[Key(index)],
            boxes[edge.Source].Left == boxes[edge.Target].Left)).ToArray();
    }

    private static MapPoint[] Route(Rect from, Rect to, int slot, double columnPitch, double topLane)
    {
        bool sameColumn = from.Left == to.Left;
        var start = new Point(from.Right, from.Center.Y);
        var end = new Point(sameColumn ? to.Right : to.Left, to.Center.Y);
        if (from == to)
        {
            start = new Point(start.X, start.Y - 11);
            end = new Point(end.X, end.Y + 11);
        }

        var points = new List<Point> { start };
        if (to.Left - from.Left > columnPitch)
        {
            // 中間の箱を通り抜けないように上側の余白を通す。
            double a = start.X + 16, b = end.X - 16;
            points.AddRange([new Point(a, start.Y), new Point(a, topLane), new Point(b, topLane), new Point(b, end.Y)]);
        }
        else
        {
            // 交差の両側にアーチを描く余裕を残す。
            double middle = sameColumn
                ? from.Right + 16 + (slot % 3) * 15
                : start.X + (end.X - start.X) * (0.25 + (slot % 3) * 0.25);
            points.AddRange([new Point(middle, start.Y), new Point(middle, end.Y)]);
        }
        points.Add(end);
        var route = new List<MapPoint>();
        foreach (Point point in points)
        {
            var rounded = new MapPoint((int)Math.Round(point.X), (int)Math.Round(point.Y));
            if (route.Count == 0 || route[^1] != rounded) route.Add(rounded);
        }
        return route.ToArray();
    }
}
