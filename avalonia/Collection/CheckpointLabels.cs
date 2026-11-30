namespace ShareFileWatch;

internal static class CheckpointLabels
{
    internal static string Describe(CheckpointInfo point) =>
        $"{point.Name} ｜ {point.At.ToLocalTime():yyyy/MM/dd HH:mm:ss} ｜ {CheckpointTargets.ScopeText(point)}";

    internal static string Describe(CheckpointDifference difference) =>
$"{Kind(difference.Kind)} ｜ {(difference.TargetLabel is { } label ? label + " ｜ " : "")}{(difference.Relative.Length == 0 ? "対象フォルダ" : difference.Relative)}" +
        (difference.Error is null ? "" : " ｜ " + difference.Error);

    internal static string Kind(DifferenceKind kind) => kind switch
    {
        DifferenceKind.Added => "追加", DifferenceKind.Updated => "更新",
        DifferenceKind.Deleted => "削除", _ => "確認不能"
    };
}
