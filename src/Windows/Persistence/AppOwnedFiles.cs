namespace ShareFileWatch;

internal sealed class AppOwnedFiles(string file, string database)
{
    internal const string TrialDatabase = "trial-workspace.sqlite3";
    internal const string TrialEvidenceDirectory = "trial-evidence";
    private readonly string _trialEvidence = Path.Combine(Path.GetDirectoryName(database)!, TrialEvidenceDirectory) + Path.DirectorySeparatorChar;
    private readonly string _trialRestore = Path.Combine(Path.GetDirectoryName(database)!, RestoreCheckpoint.DirectoryName) + Path.DirectorySeparatorChar;
    private readonly HashSet<string> __internalFiles = InternalFiles(file, database);
    private static readonly string? LogDirectory = AppLog.DirectoryPath;
    private static readonly string? LogPrefix = LogDirectory is null ? null : LogDirectory + Path.DirectorySeparatorChar;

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
        if (LogDirectory is not null && (string.Equals(Path.TrimEndingDirectorySeparator(name), LogDirectory, StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(LogPrefix!, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        if (__internalFiles.Contains(name) || name.StartsWith(_trialEvidence, StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(_trialRestore, StringComparison.OrdinalIgnoreCase)) return true;
        string prefix = file + ".broken-";
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out _);
    }
}
