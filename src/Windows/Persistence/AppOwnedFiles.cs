namespace ShareFileWatch;

internal sealed class AppOwnedFiles(string file, string database)
{
    internal const string TrialDatabase = "trial-workspace.sqlite3";
    internal const string TrialEvidenceDirectory = "trial-evidence";
    internal const string TrialPacketWorkDirectory = "trial-packet-work";
    private readonly string[] _internalDirectories = [.. new[] { TrialEvidenceDirectory, RestoreCheckpoint.DirectoryName,
        TrialPacketWorkDirectory, AppLog.DirectoryName }.Select(name => Path.Combine(Path.GetDirectoryName(database)!, name))];
    private readonly string[] _atomicFiles = [Path.Combine(Path.GetDirectoryName(database)!, CommunicationMapSettings.FileName),
        Path.Combine(Path.GetDirectoryName(database)!, UpdateHooks.FileName)];
    private readonly HashSet<string> __internalFiles = InternalFiles(file, database);

    private static HashSet<string> InternalFiles(string file, string db)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { file, file + ".bak", file + ".tmp" };
        foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" })
        {
            paths.Add(db + suffix);
            paths.Add(Path.Combine(Path.GetDirectoryName(db)!, TrialDatabase) + suffix);
        }
        // 旧版を同じフォルダに置いたままでも、そのキャッシュを通常の変更として通知しない。
        if (Path.GetFileName(file) == AppDefaults.SettingsFileName)
        {
            var old = Path.Combine(Path.GetDirectoryName(file)!, "cache.json");
            foreach (var suffix in new[] { "", ".bak", ".tmp" }) paths.Add(old + suffix);
        }
        return paths;
    }

    internal bool Contains(string path)
    {
        var name = Path.GetFullPath(path);
        // 診断ログ自身を監視や収集に含めると、通知やフックを再発火させる可能性がある。
        if (__internalFiles.Contains(name) || _internalDirectories.Any(directory =>
            string.Equals(Path.TrimEndingDirectorySeparator(name), directory, StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) ||
            _atomicFiles.Any(path => IsAtomicFile(name, path))) return true;
        string prefix = file + ".broken-";
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out _);
    }

    private static bool IsAtomicFile(string name, string path) =>
        name.Equals(path, StringComparison.OrdinalIgnoreCase) ||
        (name.Length == path.Length + 37 && name.StartsWith(path + ".", StringComparison.OrdinalIgnoreCase) &&
         name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) &&
         Guid.TryParseExact(name.AsSpan(path.Length + 1, 32), "N", out _));
}
