namespace ShareFileWatch;

internal readonly record struct MapBoxSize(int Width, int Height)
{
    internal const int MaxRequested = 2000;
    internal MapBoxSize Normalize() => new(Math.Clamp(Width, 1, MaxRequested), Math.Clamp(Height, 1, MaxRequested));
}

/// @brief 保存する座標は拡大前のDIP。PIDは再起動で変わるため、パスと実行中に維持する配置番号で箱を識別する。
internal sealed record MapSetLayout
{
    internal const int MaxCoordinate = 20_000;
    public int? Boundary { get; set; }
    public Dictionary<string, MapPoint> Positions { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, MapBoxSize> Sizes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    internal static string Key(string path, int instance) => instance + "|" + path;
    internal static string MemberOf(string placementKey) => placementKey[(placementKey.IndexOf('|') + 1)..];
    internal static string MissingKey(string placementKey) => "missing:" + placementKey.ToUpperInvariant();
    internal static MapPoint Clamp(MapPoint point) =>
        new(Math.Clamp(point.X, 24, MaxCoordinate), Math.Clamp(point.Y, 24, MaxCoordinate));
}
