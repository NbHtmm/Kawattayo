namespace ShareFileWatch;

/// @brief 分割・タブ・閉じたパネルを表す、Dock の実装から独立した保存形式。
internal sealed record MapPaneNode(string Mode, double Weight, string[] Panes, string? Active, MapPaneNode[] Children)
{
    internal static MapPaneNode Empty => new("tabs", 1, [], null, []);
    internal static MapPaneNode Tab(params string[] ids) => new("tabs", 1, ids, ids.FirstOrDefault(), []);
    internal static MapPaneNode Split(string mode, params MapPaneNode[] children) => new(mode, 1, [], null, children);
    internal bool IsEmpty => Panes.Length == 0 && Children.Length == 0;
    internal bool Contains(string id) => Panes.Contains(id) || Children.Any(child => child.Contains(id));

    /// @brief 不正な設定の循環相当の深さ・重複・無限値を UI へ渡さない。
    internal bool IsValid(HashSet<string> allowed, HashSet<string> seen, int depth = 0)
    {
        // 幅や個数が不正なら、部分的に復元せず全体を既定に戻す。
        if (Panes is null || Children is null || !double.IsFinite(Weight) || Weight <= 0 ||
            Weight > 1 || depth > allowed.Count)
        {
            return false;
        }
        // パネルIDは配置全体で一意にし、非表示は配列に含めないことで表現する。
        if (Mode == "tabs")
        {
            return Children.Length == 0 && (depth == 0 || Panes.Length > 0) &&
                Panes.All(id => allowed.Contains(id) && seen.Add(id)) &&
                (Active is null || Panes.Contains(Active));
        }
        return Mode is "horizontal" or "vertical" && Panes.Length == 0 && Active is null &&
            Children.Length >= 2 && Children.Length <= allowed.Count &&
            Children.All(child => child is not null && child.IsValid(allowed, seen, depth + 1));
    }

    internal bool SameLayout(MapPaneNode? other) => other is not null && Mode == other.Mode &&
        Math.Abs(Weight - other.Weight) < 0.0001 && Active == other.Active && Panes.SequenceEqual(other.Panes) &&
        Children.Length == other.Children.Length && Children.Zip(other.Children).All(pair => pair.First.SameLayout(pair.Second));
}
