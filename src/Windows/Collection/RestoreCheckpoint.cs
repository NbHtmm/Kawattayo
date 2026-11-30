using System.Security.Cryptography;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShareFileWatch;

internal sealed record RestoreFile(string Relative, string Hash, long Bytes, DateTime ModifiedUtc);
internal sealed record RestorePoint(string Id, string Name, string Root, string[] Extensions, DateTimeOffset Created, RestoreFile[] Files, string? Executable = null)
{
    public override string ToString() => $"{Created.ToLocalTime():MM/dd HH:mm}  {Name}  ({Files.Length} 件)";
}
internal enum RestoreKind { Replace, Recreate, Retire }
internal sealed record RestoreStep(string Relative, RestoreKind Kind, string? Before, string? After);
internal sealed record RestorePlan(RestorePoint Point, RestoreStep[] Steps, long VaultBytes, long TargetBytes, string VaultDirectory);
internal sealed record RestoreJournal(string Id, string PointId, string Root, RestoreStep[] Steps);
internal sealed record RestoreHistory(string Id, string Root, string State, string Backup, string[] Results)
{
    public override string ToString() => $"{State}  |  {Root}  |  {Id}";
}

[JsonSerializable(typeof(RestorePoint))]
[JsonSerializable(typeof(RestoreJournal))]
internal sealed partial class RestoreJson : JsonSerializerContext;

// 復元用コピーと履歴は収集基準・試行データから独立させる。途中終了時に自動再開しない。
internal sealed class RestoreCheckpoint(string dataDirectory, Action? afterSwitch = null)
{
    internal const string DirectoryName = "trial-restore";
    private static readonly string[] Allowed = [".log", ".txt", ".ini", ".cfg", ".conf", ".config", ".xml", ".json", ".yaml", ".yml", ".toml", ".properties", ".csv", ".out", ".err"];
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Running = new(Names);
    private readonly string _data = Path.GetFullPath(dataDirectory);
    private string Vault => Path.Combine(_data, DirectoryName);
    private string Points => Path.Combine(Vault, "points");
    private string Jobs => Path.Combine(Vault, "jobs");

    internal string Target(string root)
    {
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("ローカルの専用試験フォルダを指定してください。");
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (new DriveInfo(Path.GetPathRoot(root)!).DriveType != DriveType.Fixed || Names.Equals(root, Path.GetPathRoot(root)) ||
            Within(root, _data) || Within(_data, root))
            throw new IOException("固定ドライブ上の専用フォルダを指定してください。アプリの保存領域やドライブ全体には復元できません。");
        string[] protectedFolders = [Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)];
        if (protectedFolders.Any(p => p.Length > 0 && (Within(p, root) || Within(root, p))))
            throw new IOException("WindowsやProgram Filesを含む場所は復元できません。");
        Guard(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        return root;
    }

    internal static string[] ParseExtensions(string value)
    {
        var extensions = value.Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => "." + s.TrimStart('.').ToLowerInvariant()).Distinct(Names).Order(Names).ToArray();
        if (extensions.Length == 0 || extensions.Any(s => !Allowed.Contains(s, Names)))
            throw new ArgumentException("指定できるログ・設定形式：" + string.Join(" ", Allowed));
        return extensions;
    }

    internal RestoreFile[] PreviewSelection(string root, string[] extensions, CancellationToken stop) =>
        Scan(Target(root), ParseExtensions(string.Join(' ', extensions)), stop);

    internal RestorePoint Create(string name, string root, string[] extensions, RestoreFile[] approved, CancellationToken stop, string? executable = null)
    {
        root = Target(root);
        executable = CheckExecutable(executable);
        name = name.Trim();
        if (name.Length is 0 or > 100) throw new ArgumentException("名前は1〜100文字で指定してください。");
        extensions = ParseExtensions(string.Join(' ', extensions));
        var files = Scan(root, extensions, stop);
        if (!files.SequenceEqual(approved)) throw new IOException("対象が変更されました。対象を再確認してください。");
        Ensure(Points);
        string id = Guid.NewGuid().ToString("N"), folder = Child(Points, id);
        Ensure(folder);
        foreach (var file in files)
            CopyVerified(Child(root, file.Relative), Child(Path.Combine(folder, "files"), file.Relative), file.Hash, stop);
        stop.ThrowIfCancellationRequested();
        var point = new RestorePoint(id, name, root, extensions, DateTimeOffset.UtcNow, files, executable);
        // 一覧に出すのは全コピーを検証してメタデータを確定したものだけ。
        Save(Path.Combine(folder, "point.json"), JsonSerializer.Serialize(point, RestoreJson.Default.RestorePoint));
        return point;
    }

    internal RestorePoint[] PointsList() => Entries(Points, "point.json")
        .Select(p => JsonSerializer.Deserialize(File.ReadAllText(p), RestoreJson.Default.RestorePoint) ?? throw new IOException("復元点を読めません。"))
        .OrderByDescending(p => p.Created).ToArray();

    internal RestorePlan Preview(RestorePoint point, CancellationToken stop)
    {
        var root = Target(point.Root);
        var current = Scan(root, ParseExtensions(string.Join(' ', point.Extensions)), stop)
            .ToDictionary(f => f.Relative, f => f.Hash, Names);
        var steps = new List<RestoreStep>();
        long vaultBytes = 0, targetBytes = 0;
        foreach (var original in point.Files)
        {
            current.Remove(original.Relative, out var before);
            if (original.Hash == before) continue;
            string source = Child(Path.Combine(PointFolder(point.Id), "files"), original.Relative);
            if (Hash(source, stop) != original.Hash) throw new IOException($"保存した内容と一致しません：{original.Relative}");
            targetBytes = checked(targetBytes + new FileInfo(source).Length);
            var target = Child(root, original.Relative);
            if (Directory.Exists(target)) throw new IOException($"同名のフォルダがあるため復元できません：{original.Relative}");
            if (before is not null) vaultBytes = checked(vaultBytes + new FileInfo(target).Length);
            steps.Add(new(original.Relative, before is null ? RestoreKind.Recreate : RestoreKind.Replace, before, original.Hash));
        }
        foreach (var (relative, hash) in current)
        {
            // 余分なファイルの退避は移動と別の検証済みコピーを残すため、容量を保守的に見積もる。
            vaultBytes = checked(vaultBytes + 2 * new FileInfo(Child(root, relative)).Length);
            steps.Add(new(relative, RestoreKind.Retire, hash, null));
        }
        return new(point, steps.OrderBy(x => x.Relative, Names).ToArray(), vaultBytes, targetBytes, Jobs);
    }

    internal RestoreHistory Apply(RestorePlan approved, bool stopped, CancellationToken stop)
    {
        if (!stopped) throw new IOException("試験対象アプリの停止を確認してください。");
        Ensure(Vault);
        using var gate = new FileStream(Path.Combine(Vault, "restore.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        AssertStopped(approved.Point.Executable);
        var plan = Preview(approved.Point, stop);
        if (!plan.Steps.SequenceEqual(approved.Steps)) throw new IOException("対象が変更されました。復元内容を再確認してください。");
        var id = Guid.NewGuid().ToString("N");
        string job = Child(Jobs, id);
        CheckSpace(plan);
        Ensure(job);
        var journal = new RestoreJournal(id, plan.Point.Id, plan.Point.Root, plan.Steps);
        Save(Path.Combine(job, "journal.json"), JsonSerializer.Serialize(journal, RestoreJson.Default.RestoreJournal));
        Running.TryAdd(job, 0);
        try { ApplySteps(plan, job, stop); }
        finally { Running.TryRemove(job, out _); }
        return ReadHistory(job, journal);
    }

    private void ApplySteps(RestorePlan plan, string job, CancellationToken stop)
    {
        var originalTimes = plan.Point.Files.ToDictionary(x => x.Relative, x => x.ModifiedUtc, Names);
        for (int i = 0; i < plan.Steps.Length; i++)
        {
            try
            {
                stop.ThrowIfCancellationRequested();
                AssertStopped(plan.Point.Executable);
                var step = plan.Steps[i];
                string target = Child(Target(plan.Point.Root), step.Relative);
                VerifyCurrent(target, step.Before, stop);
                if (step.Before is { } before)
                    CopyVerified(target, Child(Path.Combine(job, "backup"), step.Relative), before, stop);
                Save(Marker(job, i, "ready"), "");
                VerifyCurrent(target, step.Before, stop);
                Switch(plan.Point, step, target, job, originalTimes, stop);
                afterSwitch?.Invoke();
                Save(Marker(job, i, "done"), "");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                Save(Marker(job, i, "error"), e.Message);
                Save(Path.Combine(job, "failed"), "");
                return;
            }
        }
        Save(Path.Combine(job, "complete"), "");
    }

    private void Switch(RestorePoint point, RestoreStep step, string target, string job, Dictionary<string, DateTime> originalTimes, CancellationToken stop)
    {
        if (step.Kind == RestoreKind.Retire)
        {
            string removed = Child(Path.Combine(job, "retired"), step.Relative);
            Ensure(Path.GetDirectoryName(removed)!);
            File.Move(target, removed);
            return;
        }

        Ensure(Path.GetDirectoryName(target)!);
        string temporary = target + ".kawattayo-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            CopyVerified(Child(Path.Combine(PointFolder(point.Id), "files"), step.Relative), temporary, step.After!, stop);
            File.SetLastWriteTimeUtc(temporary, originalTimes[step.Relative]);
            VerifyCurrent(target, step.Before, stop);
            if (step.Kind == RestoreKind.Replace) File.Replace(temporary, target, null);
            else File.Move(temporary, target);
        }
        finally { File.Delete(temporary); }
    }

    internal RestoreHistory[] History() => Entries(Jobs, "journal.json").Select(path =>
    {
        var journal = JsonSerializer.Deserialize(File.ReadAllText(path), RestoreJson.Default.RestoreJournal) ?? throw new IOException("復元履歴を読めません。");
        return ReadHistory(Path.GetDirectoryName(path)!, journal);
    }).OrderByDescending(x => Directory.GetCreationTimeUtc(Path.Combine(Jobs, x.Id))).ToArray();

    private RestoreHistory ReadHistory(string job, RestoreJournal journal)
    {
        var backup = Path.Combine(job, "backup");
        bool finished = File.Exists(Path.Combine(job, "complete")), failed = File.Exists(Path.Combine(job, "failed"));
        bool running = Running.ContainsKey(job);
        var rows = journal.Steps.Select((step, i) =>
        {
            string error = Marker(job, i, "error");
            string state = File.Exists(error) ? "失敗：" + File.ReadAllText(error) :
                File.Exists(Marker(job, i, "done")) ? "完了" :
                !running && File.Exists(Marker(job, i, "ready")) ? Inspect(journal.Root, step, backup) : "未実行";
            return $"{step.Relative}：{state}";
        }).ToArray();
        return new(journal.Id, journal.Root, finished ? "完了" : running ? "実行中" : failed ? "失敗" : "中断・要確認", backup, rows);
    }

    private string Inspect(string root, RestoreStep step, string backup)
    {
        try
        {
            string path = Child(Target(root), step.Relative);
            string? current = CurrentHash(path, CancellationToken.None);
            if (step.Before is { } before && Hash(Child(backup, step.Relative), CancellationToken.None) != before)
                return "要確認（退避内容が一致しません）";
            return current == step.After ? "変更を確認（完了記録なし）" :
                current == step.Before ? "変更前の内容を確認" : "要確認（想定外の内容または欠落）";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "要確認：" + e.Message; }
    }

    private static string? CheckExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!Path.IsPathFullyQualified(path) || !Names.Equals(Path.GetExtension(path), ".exe"))
            throw new ArgumentException("停止を確認するEXEを絶対パスで指定してください。");
        path = Path.GetFullPath(path);
        Guard(path);
        if (!File.Exists(path)) throw new IOException("指定したEXEが見つかりません。");
        return path;
    }

    private static void AssertStopped(string? path)
    {
        if (path is null) return;
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        try
        {
            foreach (var process in processes)
            {
                if (process.HasExited) continue;
                string? image;
                try { image = process.MainModule?.FileName; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                { throw new IOException("同名プロセスの停止を確認できません。", e); }
                if (image is null || Names.Equals(image, path))
                    throw new IOException("指定した試験対象アプリが起動中、または停止を確認できません。");
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static string Marker(string job, int i, string state) => Path.Combine(job, $"{i:D8}.{state}");

    private static RestoreFile[] Scan(string root, string[] extensions, CancellationToken stop)
    {
        var entries = new List<RestoreFile>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            stop.ThrowIfCancellationRequested();
            Guard(directory);
            foreach (string p in Directory.EnumerateFileSystemEntries(directory))
            {
                stop.ThrowIfCancellationRequested();
                var flags = File.GetAttributes(p);
                if (flags.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"リンクを含む試験フォルダには復元できません：{p}");
                if (flags.HasFlag(FileAttributes.Directory)) pending.Push(p);
                else if (extensions.Contains(Path.GetExtension(p), Names))
                {
                    var info = new FileInfo(p);
                    if (entries.Count >= 50_000) throw new IOException("対象ファイルの上限（50,000件）を超えました。");
                    entries.Add(new(Path.GetRelativePath(root, p), Hash(p, stop), info.Length, info.LastWriteTimeUtc));
                }
            }
        }
        return entries.OrderBy(x => x.Relative, Names).ToArray();
    }

    private static bool Within(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    private static string Child(string root, string relative)
    {
        if (relative.Length == 0 || relative.Contains(':') || Path.IsPathRooted(relative) ||
            relative.Split(['\\', '/']).Any(x => x is "" or "." or ".." || x.EndsWith('.') || x.EndsWith(' ')))
            throw new IOException("相対パスが無効です。");
        string path = Path.GetFullPath(Path.Combine(root, relative));
        if (!Within(root, path) || Names.Equals(path, root)) throw new IOException("許可したフォルダの外は操作できません。");
        Guard(path);
        return path;
    }

    private static void Guard(string path)
    {
        for (string? p = path; p is not null; p = Path.GetDirectoryName(p))
        {
            try
            {
                if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"リンクを経由するパスは操作できません：{p}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private string PointFolder(string id) => Guid.TryParseExact(id, "N", out _) ? Child(Points, id) : throw new IOException("復元点IDが無効です。");

    private static IEnumerable<string> Entries(string directory, string file)
    {
        Guard(directory);
        if (!Directory.Exists(directory)) yield break;
        foreach (string folder in Directory.GetDirectories(directory).Order(Names))
        {
            string path = Child(folder, file);
            if (File.Exists(path)) yield return path;
        }
    }

    private static void Ensure(string directory)
    {
        Guard(directory); Directory.CreateDirectory(directory); Guard(directory);
    }

    private static void CheckSpace(RestorePlan plan)
    {
        var vault = new DriveInfo(Path.GetPathRoot(plan.VaultDirectory)!);
        var target = new DriveInfo(Path.GetPathRoot(plan.Point.Root)!);
        if (Names.Equals(vault.Name, target.Name) ? vault.AvailableFreeSpace < checked(plan.VaultBytes + plan.TargetBytes)
            : vault.AvailableFreeSpace < plan.VaultBytes || target.AvailableFreeSpace < plan.TargetBytes)
            throw new IOException("復元に必要な空き容量が不足しています。");
    }

    private static void VerifyCurrent(string path, string? expected, CancellationToken stop)
    {
        if (CurrentHash(path, stop) != expected) throw new IOException($"復元直前に変化しました：{path}");
    }

    private static string? CurrentHash(string path, CancellationToken stop)
    {
        try { return Hash(path, stop); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static string Hash(string path, CancellationToken stop)
    {
        Guard(path);
        using var buffer = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var bytes = new byte[65536];
        int n;
        while ((n = buffer.Read(bytes)) != 0) { stop.ThrowIfCancellationRequested(); hash.AppendData(bytes, 0, n); }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void CopyVerified(string source, string destination, string expected, CancellationToken stop)
    {
        Guard(source);
        Ensure(Path.GetDirectoryName(destination)!);
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var bytes = new byte[65536];
            int n;
            while ((n = input.Read(bytes)) != 0) { stop.ThrowIfCancellationRequested(); output.Write(bytes, 0, n); }
            output.Flush(true);
        }
        if (Hash(destination, stop) != expected || Hash(source, stop) != expected)
            throw new IOException($"コピーの整合性を確認できません：{source}");
    }

    private static void Save(string path, string value)
    {
        Guard(path);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(System.Text.Encoding.UTF8.GetBytes(value)); file.Flush(true);
        }
        File.Move(temp, path);
    }
}