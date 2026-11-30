namespace ShareFileWatch;

// 不変のIDと履歴はUIやSQLiteから独立した試験モデルで扱う。
internal sealed record TrialCase(string Id, string Major, string Middle, string Minor, string Title, string Procedure, string Criteria)
{
    public string ItemKey { get; init; } = "";
    public string SourceId { get; init; } = "";
    public int Revision { get; init; } = 1;
    public string Key => ItemKey.Length == 0 ? Id : ItemKey;
}
internal sealed record TrialDefect(string Text, string Procedure, string Criteria, string? CaptureId = null, string? EvidencePath = null);
internal sealed record TrialArtifact(string Name, string Relative, string Status, string? Error, string? ChangeKind = null, long? SourceModified = null, string? Sha256 = null);
internal sealed record TrialCapture(string Id, DateTimeOffset At, List<TrialArtifact> Files, string Outcome = "");
internal sealed class TrialRun
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public int Number { get; set; }
    public TrialCase? Specification { get; set; }
    public bool SpecificationUnknown { get; set; }
    public string EvidenceFolder { get; set; } = "";
    public DateTimeOffset Started { get; set; }
    public DateTimeOffset? Completed { get; set; }
    public string Verdict { get; set; } = "未確定";
    public string StopReason { get; set; } = "";
    public string GitNote { get; set; } = "";
    public string Result { get; set; } = "";
    public string Sha { get; set; } = "";
    public string Baseline { get; set; } = "";
    public string[] Baselines { get; set; } = [];
    public List<TrialDefect> Defects { get; set; } = [];
    public List<TrialCapture> Captures { get; set; } = [];
}
internal sealed class TrialProject
{
    public string CsvPath { get; set; } = "";
    public string ResultPath { get; set; } = "";
    public TrialCase[] Cases { get; set; } = [];
    public TrialCase[] Archived { get; set; } = [];
    public TrialCase[] Source { get; set; } = [];
    public long Generation { get; set; }
    public string? CsvDigest { get; set; }
    public string? RecoveryDigest { get; set; }
    public TrialFolderMove[] PendingMoves { get; set; } = [];
    public Dictionary<string, List<TrialRun>> Runs { get; set; } = [];
}
internal sealed class TrialPreferences
{
    public string[] EvidenceRoots { get; set; } = [];
    public bool EvidenceRecursive { get; set; } = true;
    public string EvidenceExclusions { get; set; } = "";
    public string GitDirectory { get; set; } = "";
    public string[] DiagnosticsExecutables { get; set; } = [];
    public bool AutoCollectOnVerdict { get; set; }
    public bool CaptureAllPackets { get; set; }
    public PacketCaptureOptions PacketCapture { get; set; } = new();
    public TrialCsvImportOptions CsvImport { get; set; } = new();
    public string LastProject { get; set; } = "";
    public string LastResultPath { get; set; } = "";
    public string TextExtensions { get; set; } = ".log .txt .csv .json .xml .ini";
    public string ImageExtensions { get; set; } = ".png .jpg .jpeg .bmp .gif .webp";
    internal TrialPreferences WithPreviewTypes(string text, string image)
    {
        var copy = (TrialPreferences)MemberwiseClone();
        copy.TextExtensions = text;
        copy.ImageExtensions = image;
        return copy;
    }
}

internal sealed record TrialFolderMove(string From, string Stage, string To);

internal interface ITrialProjectStore
{
    TrialProject Open(string resultPath);
    void Save(TrialProject project);
    void Publish(TrialProject project);
}
