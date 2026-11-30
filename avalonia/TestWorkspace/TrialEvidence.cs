namespace ShareFileWatch;

internal sealed record TrialMatch(TrialArtifact File, int Line, string Context);
internal sealed record TrialSearch(TrialMatch[] Rows, int Skipped, bool Limited);

internal static class TrialEvidence
{
    internal static string Digest(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, FileOptions.SequentialScan);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
    }

    internal const int MaxTextBytes = 16 * 1024 * 1024;
    internal const int MaxImageBytes = 20 * 1024 * 1024;

    internal static HashSet<string> Extensions(string input) =>
        input.Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(x => "." + x.TrimStart('.'))
            .Where(x => x.Length > 1 && x.Skip(1).All(char.IsLetterOrDigit))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static string ExistingCopy(string directory, TrialArtifact item)
    {
        if (item.Status != "収集済み" || Path.IsPathRooted(item.Relative) || item.Relative.Contains(':'))
            throw new IOException("収集済みコピーがありません。");
        var root = Path.GetFullPath(directory);
        var target = Path.GetFullPath(Path.Combine(root, item.Relative));
        if (!target.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("収集フォルダ外のファイルは開きません。");
        for (var p = target; p is not null; p = Path.GetDirectoryName(p))
        {
            if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("リンク先は開きません。");
            if (string.Equals(p, root, StringComparison.OrdinalIgnoreCase)) break;
        }
        return target;
    }

    internal static async Task<byte[]> ReadBounded(string path, int cap, CancellationToken stop)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, true);
        if (file.Length > cap) throw new IOException($"このファイルは上限 {cap / 1024 / 1024} MB を超えています。");
        var bytes = new byte[(int)file.Length];
        await file.ReadExactlyAsync(bytes, stop);
        if (file.ReadByte() != -1) throw new IOException("読み取り中にファイルが変更されました。");
        return bytes;
    }

    internal static async Task<TrialSearch> Search(string directory, IEnumerable<TrialArtifact> files, HashSet<string> extensions, string query, CancellationToken stop)
    {
        var matches = new List<TrialMatch>();
        int skipped = 0;
        foreach (var file in files)
        {
            stop.ThrowIfCancellationRequested();
            if (file.Status != "収集済み" || !extensions.Contains(Path.GetExtension(file.Name))) continue;
            try
            {
                var content = TrialCsv.Decode(await ReadBounded(ExistingCopy(directory, file), MaxTextBytes, stop));
                using var lines = new StringReader(content);
                for (int n = 1; lines.ReadLine() is { } line; n++)
                {
                    stop.ThrowIfCancellationRequested();
                    var pos = line.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                    if (pos < 0) continue;
                    if (matches.Count == 300) return new(matches.ToArray(), skipped, true);
                    int start = Math.Max(0, pos - 100);
                    matches.Add(new(file, n, line.Substring(start, Math.Min(240, line.Length - start))));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException) { skipped++; }
        }
        return new(matches.ToArray(), skipped, false);
    }

    internal static TrialCapture Collect(Checkpoints service, string baseline, string id, string output, CancellationToken stop) =>
        Collect(service, [baseline], id, output, stop);

    internal static TrialCapture Collect(Checkpoints service, string[] baselines, string id, string output, CancellationToken stop)
    {
        List<TrialArtifact> rows = [];
        foreach (string baseline in baselines)
        {
            try
            {
                if (!Guid.TryParseExact(baseline, "N", out _)) throw new IOException("収集基準IDが無効です。");
                var location = baselines.Length == 1 ? output : Path.Combine(output, baseline);
                AddCaptureRows(service, baseline, location, output, rows, stop);
            }
            catch (OperationCanceledException) { return new(id, DateTimeOffset.UtcNow, rows, "中止"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
            { rows.Add(new(baseline, "", "収集失敗", e.Message)); }
        }
        if (stop.IsCancellationRequested) return new(id, DateTimeOffset.UtcNow, rows, "中止");
        int errors = rows.Count(x => x.Status is "収集失敗" or "確認不可");
        return new(id, DateTimeOffset.UtcNow, rows, errors == 0 ? "成功" : errors == rows.Count ? "収集失敗" : "一部成功");
    }

    private static void AddCaptureRows(Checkpoints service, string baseline, string location, string output, List<TrialArtifact> rows, CancellationToken stop)
    {
        var (info, changes) = service.Compare(baseline, stop);
        var copies = service.Collect(info, changes, location, stop);
        int copyIndex = 0;
        foreach (var change in changes)
        {
            var relative = info.ExportRelative(change);
            string name = location == output ? relative : Path.Combine(info.TargetAt(0).Leaf + " [" + baseline[..8] + "]", relative);
            if (!change.CanDownload)
            {
                rows.Add(new(name, "", change.Kind == DifferenceKind.Deleted ? "削除・記録のみ" : "確認不可", change.Error, change.Kind.ToString()));
                continue;
            }
            // LocalDownloads returns results in request order, even for overlapping targets or canceled copies.
            var copy = copies[copyIndex++];
            if (copy?.Saved is not { } saved)
            {
                rows.Add(new(name, "", "収集失敗", copy?.Error, change.Kind.ToString()));
                continue;
            }
            try { rows.Add(new(name, Path.GetRelativePath(output, saved), "収集済み", null, change.Kind.ToString(), change.Expected?.Modified, Digest(saved))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { rows.Add(new(name, "", "収集失敗", e.Message, change.Kind.ToString())); }
        }
    }
}
