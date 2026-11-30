using System.Globalization;

namespace ShareFileWatch;

internal sealed record CheckpointTarget(string Path, bool IsFile)
{
    internal string Leaf => System.IO.Path.GetFileName(Path.TrimEnd('\\', '/')) is { Length: > 0 } leaf ? leaf : "root";
}

internal static class CheckpointTargets
{
    internal static string Key(CheckpointInfo info, int index, string relative) =>
        info.Targets.Length > 1 ? $"{index.ToString(CultureInfo.InvariantCulture)}:{relative}" : relative;

    internal static (int Index, string Relative) Split(CheckpointInfo info, string key)
    {
        if (info.Targets.Length <= 1) return (0, key);
        int separator = key.IndexOf(':');
        if (separator <= 0 || !int.TryParse(key.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
            index < 0 || index >= info.Targets.Length)
            throw new IOException("チェックポイントの対象番号が無効です。");
        return (index, key[(separator + 1)..]);
    }

    internal static string Bucket(CheckpointTarget target, int index)
    {
        var leaf = string.Concat(target.Leaf.Take(48).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c))
            .TrimEnd('.', ' ');
        // 番号で衝突を防ぎ、同名フォルダでも登録順と対応する短い名前にする。
        return $"{(index + 1).ToString("D2", CultureInfo.InvariantCulture)}-{leaf}";
    }

    internal static string ScopeText(CheckpointInfo info) => info.Targets.Length <= 1
        ? info.Root : $"{info.Targets.Length}対象 ｜ {string.Join(" / ", info.Targets.Select(t => t.Path))}";

    internal static string SourcePath(CheckpointTarget target, string relative) =>
        target.IsFile ? target.Path : Path.GetFullPath(Path.Combine(target.Path, relative));
}
