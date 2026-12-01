using System.ComponentModel;

namespace ShareFileWatch;

internal sealed class WindowsCheckpointScanner(Func<string, bool> isInternalFile) : ICheckpointScanner
{
    public CheckpointScan Scan(CheckpointInfo scope, CancellationToken stop) =>
        scope.ScanFile ? ScanFile(scope, stop) : Scan(scope, stop, File.GetAttributes, FileProbe.ListDirectory, scope.ScanLimit);

    private CheckpointScan ScanFile(CheckpointInfo scope, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var files = new Dictionary<string, Fingerprint>(StringComparer.OrdinalIgnoreCase);
        var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (isInternalFile(scope.Root)) throw new IOException("アプリの管理ファイルは指定できません。");
            var volume = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(scope.Root)!);
            LocalDownloads.EnsureSourceDirectories(scope.Root, volume, File.GetAttributes);
            var result = FileProbe.Read(scope.Root);
            if (result is { State: ProbeState.Found, Fingerprint: { } fingerprint })
                files.Add(Path.GetFileName(scope.Root), fingerprint);
            else if (result.State != ProbeState.Missing)
                errors.Add("", result.Error ?? "ファイルを確認できません。");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            errors[""] = e.Message;
        }
        return new(files, errors) { EntriesVisited = 1 };
    }

    // Inject only the filesystem boundary so traversal and limits run unchanged in UT.
    internal CheckpointScan Scan(CheckpointInfo scope, CancellationToken stop,
        Func<string, FileAttributes> attributes, Func<string, int, CancellationToken, List<FileProbe.DirectoryEntry>> list,
        int entryLimit)
    {
        var files = new Dictionary<string, Fingerprint>(StringComparer.OrdinalIgnoreCase);
        var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push("");
        int remaining = entryLimit;
        while (pending.TryPop(out var relative))
        {
            stop.ThrowIfCancellationRequested();
            var folder = Path.Combine(scope.Root, relative);
            try
            {
                var flags = attributes(folder);
                if ((flags & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new IOException("通常のフォルダを指定してください。");
                foreach (var entry in list(folder, remaining, stop))
                {
                    remaining--;
                    var name = Path.Combine(relative, entry.Name);
                    if (entry.IsFolder)
                    {
                        if (scope.Recursive) pending.Push(name);
                    }
                    else if (!FileExclusions.Matches(name, scope.Exclusions) && !isInternalFile(Path.Combine(scope.Root, name)))
                        files[name] = entry.Fingerprint;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
            {
                errors[relative] = error.Message;
                if (error is FileProbe.DirectoryEntryLimitException) remaining = 0;
            }
        }
        return new(files, errors) { EntriesVisited = entryLimit - remaining };
    }
}
