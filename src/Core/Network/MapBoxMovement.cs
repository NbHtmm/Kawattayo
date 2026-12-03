namespace ShareFileWatch;

/// @brief 各箱が移動できる区画。座標は拡大前のマップ位置。
internal readonly record struct MapBoxArea(int Left, int Top, int Right, int Bottom);
internal readonly record struct MapMovingBox(string Key, MapBox Box, MapBoxArea Area);

/// @brief 範囲で箱を選び、全箱へ同じ移動量を適用する。
internal static class MapBoxMovement
{
    internal static string[] InRange(IReadOnlyDictionary<string, MapBox> boxes, MapPoint first, MapPoint last)
    {
        var range = new MapBoxArea(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y),
            Math.Max(first.X, last.X), Math.Max(first.Y, last.Y));
        return boxes.Where(pair => Overlaps(range, pair.Value, 0, 0, 0)).Select(pair => pair.Key).ToArray();
    }

    /// @brief 境界で移動量をまとめて制限し、別の箱にぶつかる位置への確定は拒否する。
    internal static bool TryMove(IReadOnlyList<MapMovingBox> moving, IReadOnlyList<MapBox> fixedBoxes,
        MapPoint requestedDelta, out MapPoint delta)
    {
        delta = default;
        if (moving.Count == 0)
        {
            return false;
        }
        int left = int.MinValue, right = int.MaxValue, top = int.MinValue, bottom = int.MaxValue;
        foreach (var item in moving)
        {
            var (_, box, area) = item;
            // 既存の箱が区画端からはみ出していても、逆方向へ強制ジャンプさせない。
            int lowX = Math.Min(0, area.Left - box.X), highX = Math.Max(0, area.Right - box.X - box.Width);
            int lowY = Math.Min(0, area.Top - box.Y), highY = Math.Max(0, area.Bottom - box.Y - box.Height);
            left = Math.Max(left, lowX);
            right = Math.Min(right, highX);
            top = Math.Max(top, lowY);
            bottom = Math.Min(bottom, highY);
        }
        delta = new(Math.Clamp(requestedDelta.X, left, right), Math.Clamp(requestedDelta.Y, top, bottom));
        foreach (var item in moving)
        {
            foreach (var obstacle in fixedBoxes)
            {
                var area = new MapBoxArea(obstacle.X, obstacle.Y, obstacle.X + obstacle.Width, obstacle.Y + obstacle.Height);
                if (Overlaps(area, item.Box, delta.X, delta.Y, CommunicationRoutes.ManualGap))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static bool Overlaps(MapBoxArea area, MapBox box, int dx, int dy, int gap) =>
        box.X + dx < area.Right + gap && box.X + box.Width + dx + gap > area.Left &&
        box.Y + dy < area.Bottom + gap && box.Y + box.Height + dy + gap > area.Top;
}
