namespace ShareFileWatch;

internal sealed class Checkpoints(ICheckpointRepository repository, ICheckpointScanner scanner, ICheckpointDownloads downloads, TimeProvider clock)
{
    internal const int MaxTargets = 32;

    internal CheckpointInfo[] List() => repository.List();

    // 従来の単独フォルダ呼び出しは保存形式も出力位置も維持する。
    internal CheckpointInfo Create(string name, string root, bool recursive, string exclusions, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var path = NormalizeTarget(root);
        return SaveBaseline(NewInfo(name, path, recursive, exclusions), stop);
    }

    internal CheckpointInfo CreateTargets(string name, IReadOnlyList<string> paths, bool recursive, string exclusions,
        CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (paths.Count is 0 or > MaxTargets) throw new ArgumentException("対象を1〜32件指定してください。");
        var normalized = paths.Select(NormalizeTarget).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var info = NewInfo(name, normalized[0], recursive, exclusions);
        var targets = new List<CheckpointTarget>();
        foreach (var path in normalized)
        {
            stop.ThrowIfCancellationRequested();
            var flags = File.GetAttributes(path);
            if ((flags & FileAttributes.ReparsePoint) != 0) throw new IOException($"リンクは指定できません：{path}");
            targets.Add(new(path, (flags & FileAttributes.Directory) == 0));
        }
        return SaveBaseline(info with { Targets = targets.ToArray() }, stop);
    }

    private CheckpointInfo NewInfo(string name, string root, bool recursive, string exclusions)
    {
        name = name.Trim();
        if (name.Length is 0 or > 100) throw new ArgumentException("名前は1〜100文字で指定してください。");
        return new(Guid.NewGuid().ToString("N"), name, root, recursive, FileExclusions.Parse(exclusions), clock.GetUtcNow());
    }

    internal static string NormalizeTarget(string input)
    {
        string path = input.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\") ||
            path.IndexOfAny(['*', '?', '"', '<', '>', '|', '\0']) >= 0)
            throw new ArgumentException("対象のフォルダまたはファイルは通常の絶対パスで指定してください。");
        if (path[Path.GetPathRoot(path)!.Length..].Contains(':'))
            throw new ArgumentException("代替データストリームは指定できません。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private CheckpointInfo SaveBaseline(CheckpointInfo info, CancellationToken stop)
    {
        var all = new Dictionary<string, Fingerprint>(StringComparer.OrdinalIgnoreCase);
        int remaining = info.ScanLimit;
        for (int index = 0; index < info.TargetCount; index++)
        {
            var target = info.TargetAt(index);
            var view = ScanTarget(info, target, remaining, stop);
            remaining = Math.Max(0, remaining - view.EntriesVisited);
            if (view.Errors.Count != 0)
            {
                AppLog.Warning("checkpoint.baseline.unconfirmed");
                throw new IOException($"基準を保存できません。確認不能：{target.Path}（{view.Errors.Count}件） {view.Errors.First().Value}");
            }
            if (target.IsFile && view.Files.Count == 0)
                throw new IOException($"基準を保存できません。指定したファイルが見つかりません：{target.Path}");
            foreach (var (relative, value) in view.Files)
            {
                stop.ThrowIfCancellationRequested();
                all.Add(CheckpointTargets.Key(info, index, relative), value);
                if (all.Count > 50_000) throw new IOException("全対象の合計が基準ファイルの上限5万件を超えました。");
            }
        }
        var result = info with { At = clock.GetUtcNow() };
        repository.Save(result, all, stop);
        AppLog.Info("checkpoint.baseline.saved");
        return result;
    }

    private CheckpointScan ScanTarget(CheckpointInfo info, CheckpointTarget target, int remaining, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (remaining == 0) return new(new(StringComparer.OrdinalIgnoreCase),
            new(StringComparer.OrdinalIgnoreCase) { [""] = "全対象の照会上限に達しました。" });
        var view = scanner.Scan(info with { Root = target.Path, ScanFile = target.IsFile, ScanLimit = remaining }, stop);
        stop.ThrowIfCancellationRequested();
        return view;
    }

    internal (CheckpointInfo Info, CheckpointDifference[] Changes) Compare(string id, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var (info, files) = repository.Read(id, stop);
        var baselines = Enumerable.Range(0, info.TargetCount)
            .Select(_ => new Dictionary<string, Fingerprint>(StringComparer.OrdinalIgnoreCase)).ToArray();
        foreach (var (key, fingerprint) in files)
        {
            stop.ThrowIfCancellationRequested();
            var (index, relative) = CheckpointTargets.Split(info, key);
            baselines[index].Add(relative, fingerprint);
        }
        var changes = new List<CheckpointDifference>();
        int remaining = info.ScanLimit;
        for (int index = 0; index < info.TargetCount; index++)
        {
            var target = info.TargetAt(index);
            var view = ScanTarget(info, target, remaining, stop);
            remaining = Math.Max(0, remaining - view.EntriesVisited);
            var label = info.Targets.Length > 1 ? info.BucketAt(index) : null;
            changes.AddRange(CompareTarget(baselines[index], view, stop)
                .OrderBy(x => x.Relative, StringComparer.OrdinalIgnoreCase)
                .Select(x => x with { TargetIndex = index, TargetLabel = label }));
        }
        stop.ThrowIfCancellationRequested();
        if (changes.Any(change => change.Kind == DifferenceKind.Unconfirmed))
        {
            AppLog.Warning("checkpoint.compare.unconfirmed");
        }
        return (info, changes.ToArray());
    }

    private static IEnumerable<CheckpointDifference> CompareTarget(Dictionary<string, Fingerprint> baseline, CheckpointScan view,
        CancellationToken stop)
    {
        foreach (var (name, current) in view.Files)
        {
            stop.ThrowIfCancellationRequested();
            if (!baseline.TryGetValue(name, out var before)) yield return new(name, DifferenceKind.Added, current);
            else if (before.Modified != current.Modified || before.Bytes != current.Bytes)
                yield return new(name, DifferenceKind.Updated, current);
        }
        foreach (var name in baseline.Keys)
        {
            stop.ThrowIfCancellationRequested();
            if (!view.Files.ContainsKey(name) && !IsUnconfirmed(name, view.Errors))
                yield return new(name, DifferenceKind.Deleted, null);
        }
        foreach (var (relative, error) in view.Errors)
            yield return new(relative, DifferenceKind.Unconfirmed, null, error);
    }

    internal DownloadResult[] Collect(CheckpointInfo info, IEnumerable<CheckpointDifference> changes, string output, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        output = Path.GetFullPath(output);
        var targets = Enumerable.Range(0, info.TargetCount).Select(info.TargetAt).ToArray();
        if (targets.Any(t => Touches(t, output))) throw new IOException("すべての対象フォルダの外に保存してください。");
        var requests = new List<DownloadRequest>();
        foreach (var change in changes.Where(x => x.CanDownload))
        {
            stop.ThrowIfCancellationRequested();
            if ((uint)change.TargetIndex >= (uint)targets.Length) throw new IOException("対象番号が無効です。");
            var target = targets[change.TargetIndex];
            var path = CheckpointTargets.SourcePath(target, change.Relative);
            var relative = info.ExportRelative(change);
            var destination = Path.GetFullPath(Path.Combine(output, relative));
            if (Path.IsPathRooted(change.Relative) || change.Relative.Contains(':') ||
                change.Relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Any(p => p is "." or ".." or "") ||
                !Within(output, destination) || targets.Any(t => Touches(t, destination)) ||
                (target.IsFile ? !string.Equals(target.Leaf, change.Relative, StringComparison.OrdinalIgnoreCase) : !Within(target.Path, path)))
                throw new IOException("対象フォルダの内外をまたぐ保存はできません。");
            var sourceRoot = target.IsFile ? Path.TrimEndingDirectorySeparator(Path.GetPathRoot(target.Path)!) : target.Path;
            requests.Add(new(path, relative, change.Expected, sourceRoot));
        }
        // バッチ全体を検証してから、対象の外にのみ書き込む。
        stop.ThrowIfCancellationRequested();
        var results = downloads.Save(output, requests, stop);
        if (results.Any(item => item.Saved is null))
        {
            AppLog.Warning("checkpoint.collect.partial");
        }
        else
        {
            AppLog.Info("checkpoint.collect.completed");
        }
        return results;
    }

    private static bool Touches(CheckpointTarget target, string path) => target.IsFile
        ? string.Equals(target.Path, path, StringComparison.OrdinalIgnoreCase) : Within(target.Path, path);

    private static bool Within(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    private static bool IsUnconfirmed(string file, Dictionary<string, string> errors)
    {
        if (errors.ContainsKey("")) return true;
        for (string? folder = Path.GetDirectoryName(file); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            if (errors.ContainsKey(folder)) return true;
        return false;
    }
}
