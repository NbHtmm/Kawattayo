using System.ComponentModel;

namespace ShareFileWatch;

/// @brief フォルダのスナップショット取得と差分検出。
internal static class FolderProbe
{
    // 共有全体を誤って登録しても、メモリと巡回負荷が無制限にならないよう制限する。
    private const int EntryLimit = AppDefaults.DefaultEntryLimit;
    // 既定値の巡回負荷は増やさず、利用者が上限を引き上げた場合だけ列挙予算も増やす。
    private static int TraversalBudget(int limit) =>
        Math.Clamp(limit, AppDefaults.DefaultEntryLimit, AppDefaults.MaximumEntryLimit);

    /// @brief 入力から観測値または保存状態を読み込む。
    public static FolderResult Read(string root, bool recursive, Func<string, bool>? exclude = null, CancellationToken cancellation = default) =>
        ReadInventory(root, recursive, exclude, cancellation, FileProbe.ListDirectory);

    // 列挙先を差し替え、通信断と正常な空フォルダをファイルサーバーなしで区別できるようにする。
    internal static FolderResult ReadInventory(string root, bool recursive, Func<string, bool>? exclude, CancellationToken cancellation,
        Func<string, int, CancellationToken, List<FileProbe.DirectoryEntry>> enumerate, int limit = EntryLimit)
    {
        try
        {
            return new(TakeInventory(root, recursive, exclude, cancellation, enumerate: enumerate, limit: limit));
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            // 途中までしか読めない一覧を「大量に消えた」と扱わない。
            return new(null, ex.Message);
        }
    }

    /// @brief 監視範囲を走査し比較用辞書を構築する。
    internal static Dictionary<string, Fingerprint> TakeInventory(string root, bool recursive, Func<string, bool>? exclude, CancellationToken cancellation,
        Func<string, int, CancellationToken, List<FileProbe.DirectoryEntry>> enumerate, Action<string>? onEnumerate = null, int limit = EntryLimit)
    {
        var files = new Dictionary<string, Fingerprint>(StringComparer.OrdinalIgnoreCase);
        // 深いフォルダでも呼び出しスタックを消費せず、親の検索を閉じてから子を開く。
        var pending = new Stack<string>();
        pending.Push("");
        int visited = 0;
        var budget = TraversalBudget(limit);
        while (pending.TryPop(out var relative))
        {
            var directory = Path.Combine(root, relative);
            cancellation.ThrowIfCancellationRequested();
            onEnumerate?.Invoke(directory);
            foreach (var entry in enumerate(directory, budget - visited, cancellation))
            {
                cancellation.ThrowIfCancellationRequested();
                if (++visited > budget) throw new IOException("一度に列挙できる項目数の安全上限を超えました。");
                var path = Path.Combine(relative, entry.Name);
                // ファイルは相対パスと指紋を今回の比較対象に加える。
                if (!entry.IsFolder)
                {
                    if (exclude?.Invoke(Path.Combine(root, path)) != true)
                    {
                        files[path] = entry.Fingerprint;
                        if (files.Count > limit) throw new IOException("監視ファイル数の上限を超えました。");
                    }
                }
                // フォルダは再帰監視のときだけ、次の探索対象に加える。
                else if (recursive)
                {
                    pending.Push(path);
                }
            }
        }
        // 空の一覧を待っている間の中断も、正常な空フォルダとして返さない。
        cancellation.ThrowIfCancellationRequested();
        return files;
    }

    // Assemble a candidate locally. Never modify the last complete snapshot on a failed or cancelled read.
    internal static FolderResult ReadChanges(string root, bool recursive, Dictionary<string,Fingerprint> baseline,
        string[] paths, Func<string,bool> exclude, CancellationToken cancellation, Action<string>? onEnumerate = null, int limit = EntryLimit) =>
        ReadChanges(root, recursive, baseline, paths, exclude, cancellation,
            new(File.GetAttributes, FileProbe.Read, Directory.Exists, FileProbe.ListDirectory), limit, onEnumerate);

    // The reducer is unchanged when native lookups are replaced with scripted outcomes in UT.
    internal sealed record ChangeSource(Func<string, FileAttributes> Attributes, Func<string, ProbeResult> ReadFile,
        Func<string, bool> RootExists, Func<string, int, CancellationToken, List<FileProbe.DirectoryEntry>> List);

    internal static FolderResult ReadChanges(string root, bool recursive, Dictionary<string, Fingerprint> baseline,
        string[] paths, Func<string, bool> exclude, CancellationToken cancellation, ChangeSource source, int entryLimit,
        Action<string>? onEnumerate = null)
    {
        var files = new Dictionary<string,Fingerprint>(baseline, StringComparer.OrdinalIgnoreCase);
        HashSet<string>? formerFolders = null;
        bool sawMissing = false;
        int remaining = TraversalBudget(entryLimit);
        try
        {
            var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p.Length))
            {
                cancellation.ThrowIfCancellationRequested();
                if (--remaining < 0) throw EnumerationLimit();
                var relative = Path.GetRelativePath(root,path);
                if (relative == "." || relative == ".." || relative.StartsWith(@"..\") || Path.IsPathRooted(relative))
                    return ReadInventory(root, recursive, exclude, cancellation, ListWithinBudget, entryLimit);
                if (CoveredByParent(relative)) continue;
                bool CoveredByParent(string name)
                {
                    for (var p = Path.GetDirectoryName(name); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
                        if (covered.Contains(p)) return true;
                    return false;
                }
                FileAttributes attributes;
                try { attributes = source.Attributes(path); }
                catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    sawMissing = true;
                    RemoveTree(relative);
                    covered.Add(relative);
                    continue;
                }
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) { RemoveTree(relative); covered.Add(relative); continue; }
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    RemoveTree(relative);
                    if (recursive)
                        foreach (var (child,value) in TakeInventory(path, true, exclude, cancellation, ListWithinBudget, onEnumerate, entryLimit))
                            files[Path.Combine(relative,child)] = value;
                    covered.Add(relative);
                }
                else
                {
                    // A single coalesced name can represent directory deletion followed by file creation.
                    if (recursive && !files.ContainsKey(relative) && WasFolder(relative)) RemoveTree(relative);
                    covered.Add(relative);
                    if (exclude(path)) { files.Remove(relative); continue; }
                    var result = source.ReadFile(path);
                    if (result.State == ProbeState.Unavailable) return new(null,result.Error);
                    if (result.Fingerprint is {} fp) files[relative] = fp; else RemoveTree(relative);
                }
            }
            // 消失ごとに共有ルートへ再照会しない。一覧を公開する前に一度だけ通信断を確認する。
            cancellation.ThrowIfCancellationRequested();
            if (sawMissing && !source.RootExists(root)) return new(null, "登録フォルダに接続できません");
            if (files.Count > entryLimit) return new(null, "監視ファイル数の上限を超えました。");
            return new(files);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException) { return new(null,ex.Message); }

        List<FileProbe.DirectoryEntry> ListWithinBudget(string directory, int maximum, CancellationToken stop)
        {
            if (remaining < 0) throw EnumerationLimit();
            var entries = source.List(directory, Math.Min(maximum, remaining), stop);
            remaining -= entries.Count;
            if (remaining < 0) throw EnumerationLimit();
            return entries;
        }

        static IOException EnumerationLimit() => new("一度に列挙できる項目数の安全上限を超えました。");

        bool WasFolder(string relative)
        {
            if (formerFolders == null)
            {
                formerFolders = new(StringComparer.OrdinalIgnoreCase);
                foreach (var name in baseline.Keys)
                {
                    cancellation.ThrowIfCancellationRequested();
                    for (var p = Path.GetDirectoryName(name); !string.IsNullOrEmpty(p) && formerFolders.Add(p); p = Path.GetDirectoryName(p)) { }
                }
            }
            return formerFolders.Contains(relative);
        }

        void RemoveTree(string relative)
        {
            // 前回が通常ファイルなら子孫は存在しない。大量削除で毎回全件走査しない。
            if (files.Remove(relative) || !recursive || !WasFolder(relative)) return;
            string prefix = relative + Path.DirectorySeparatorChar;
            foreach (var key in files.Keys.Where(k => k.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).ToArray()) files.Remove(key);
        }
    }
}
