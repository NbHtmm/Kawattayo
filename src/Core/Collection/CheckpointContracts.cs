namespace ShareFileWatch;

internal sealed record CheckpointInfo(string Id, string Name, string Root, bool Recursive, string[] Exclusions, DateTimeOffset At)
{
    internal CheckpointTarget[] Targets { get; init; } = [];
    internal bool ScanFile { get; init; }
    internal int ScanLimit { get; init; } = 50_000;
    internal int TargetCount => Math.Max(1, Targets.Length);
    internal CheckpointTarget TargetAt(int index) => Targets.Length == 0 ? new(Root, false) : Targets[index];
    internal string BucketAt(int index) => CheckpointTargets.Bucket(TargetAt(index), index);
    internal string ExportRelative(CheckpointDifference change) => Targets.Length > 1
        ? Path.Combine(BucketAt(change.TargetIndex), change.Relative)
        : change.Relative;
}
internal enum DifferenceKind { Added, Updated, Deleted, Unconfirmed }
internal sealed record CheckpointDifference(string Relative, DifferenceKind Kind, Fingerprint? Expected, string? Error = null)
{
    internal int TargetIndex { get; init; }
    internal string? TargetLabel { get; init; }
    internal bool CanDownload => Kind is DifferenceKind.Added or DifferenceKind.Updated;
}

internal sealed record CheckpointScan(Dictionary<string, Fingerprint> Files, Dictionary<string, string> Errors)
{
    internal int EntriesVisited { get; init; }
}
internal sealed record DownloadRequest(string Source, string Relative, Fingerprint? Expected = null, string? SourceRoot = null)
{
    internal DownloadConflict? ConfirmedOverwrite { get; init; }
}
internal sealed record DownloadConflict(string Destination, Fingerprint Existing, Fingerprint Source);
internal sealed record DownloadResult(string Source, string? Saved, string? Error)
{
    internal DownloadConflict? Conflict { get; init; }
}

internal interface ICheckpointRepository
{
    CheckpointInfo[] List();
    (CheckpointInfo Info, Dictionary<string, Fingerprint> Files) Read(string id, CancellationToken stop);
    void Save(CheckpointInfo info, Dictionary<string, Fingerprint> files, CancellationToken stop);
}

internal interface ICheckpointScanner
{
    CheckpointScan Scan(CheckpointInfo scope, CancellationToken stop);
}

internal interface ICheckpointDownloads
{
    DownloadResult[] Save(string output, IReadOnlyList<DownloadRequest> requests, CancellationToken stop);
}
