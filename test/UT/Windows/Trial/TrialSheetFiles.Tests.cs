using Xunit;

namespace ShareFileWatch;

public sealed class TrialSheetFilesTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("kw-trial-storage-").FullName;

    private TrialProject Project(params TrialCase[] items) => new()
    {
        Cases = items, Source = items, ResultPath = Path.Combine(dir, "sheet_result.csv")
    };

    private static TrialCase Item(string n) => TrialReconcile.NewItem(new("1-2-3-" + n, "大", "中", "小", "通信", "接続", "100ms"));

    private static TrialRun Run(TrialProject project, TrialCase item, int number, string verdict)
    {
        var run = new TrialRun { Number = number, Specification = item, Verdict = verdict,
            Started = new DateTimeOffset(2026, 11, 30, 12, number, 0, TimeSpan.Zero), Completed = DateTimeOffset.UtcNow };
        run.EvidenceFolder = TrialFolders.Pending(run.Id);
        string root = TrialFolders.Root(project.ResultPath);
        TrialFolders.Initialize(root, run);
        string capture = Guid.NewGuid().ToString("N");
        var folder = TrialFolders.Within(root, Path.Combine(run.EvidenceFolder, TrialFolders.CaptureName(run, capture)));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "application.log"), run.Id);
        run.Captures.Add(new(capture, run.Started, [new("application.log","application.log","収集済み",null, SourceModified: 12345, Sha256: TrialEvidence.Digest(Path.Combine(folder, "application.log")))]));
        if (!project.Runs.TryGetValue(item.Key, out var list)) project.Runs[item.Key] = list = [];
        list.Add(run);
        return run;
    }

    [Fact]
    public void RepeatArchivesExactSpecificationAndRestoresOlderBackupByUuid()
    {
        var item = Item("1");
        var project = Project(item);
        var root = TrialFolders.Root(project.ResultPath);
        var first = Run(project, item, 1, "不合格");
        TrialSheetFiles.Save(project);
        TrialSheetFiles.Publish(project);
        string flat = TrialFolders.Within(root, first.EvidenceFolder);
        Assert.Equal(Path.Combine(TrialFolders.Published, item.Id), first.EvidenceFolder);
        Assert.False(File.Exists(Path.Combine(flat, "試験仕様.md")));
        byte[] before = File.ReadAllBytes(TrialSheetFiles.Recovery(project.ResultPath));
        var beforeLog = Path.Combine(flat, TrialFolders.CaptureName(first, first.Captures[0].Id), "application.log");
        DateTime timestamp = File.GetLastWriteTimeUtc(beforeLog);

        var second = Run(project, item, 2, "合格");
        TrialSheetFiles.Save(project);
        TrialSheetFiles.Publish(project);
        string firstDir = TrialFolders.Within(root, first.EvidenceFolder);
        Assert.EndsWith("_NG", firstDir);
        Assert.EndsWith("_OK", second.EvidenceFolder);
        Assert.Contains("100ms", File.ReadAllText(Path.Combine(firstDir, "試験仕様.md")));
        Assert.Contains("OriginalLastWriteUtc", File.ReadAllText(Path.Combine(firstDir, "manifest.json")));
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(Path.Combine(firstDir, TrialFolders.CaptureName(first, first.Captures[0].Id), "application.log")));
        Assert.Contains(second.Id, File.ReadAllText(project.ResultPath));
        Assert.DoesNotContain(first.Id, File.ReadAllText(project.ResultPath));

        var reopened = TrialSheetFiles.Open(project.ResultPath);
        Assert.Equal(2, reopened.Runs[item.Key].Count);
        var recovered = TrialSheetFiles.Restore(before, project.ResultPath);
        Assert.Equal(first.EvidenceFolder, recovered.Runs[item.Key].Single().EvidenceFolder);
    }

    [Fact]
    public void ConflictingRenumberMovesBothWithoutOverwritingAndRemainsResumable()
    {
        var a = Item("1");
        var b = Item("2");
        var p = Project(a, b);
        var runA = Run(p, a, 1, "合格");
        var runB = Run(p, b, 1, "不合格");
        TrialSheetFiles.Save(p);
        TrialSheetFiles.Publish(p);
        p.Cases = [b with { Id = a.Id }, a with { Id = b.Id }];
        TrialSheetFiles.Save(p);
        Assert.Equal(2, p.PendingMoves.Length);
        var root = TrialFolders.Root(p.ResultPath);
        var move = p.PendingMoves[0];
        var staged = TrialFolders.Within(root, move.Stage);
        Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
        Directory.Move(TrialFolders.Within(root, move.From), staged);
        p = TrialSheetFiles.Open(p.ResultPath);
        TrialSheetFiles.Publish(p);
        var runs = p.Runs.Values.SelectMany(x => x).ToDictionary(x => x.Id);
        Assert.EndsWith(b.Id, runs[runA.Id].EvidenceFolder);
        Assert.EndsWith(a.Id, runs[runB.Id].EvidenceFolder);
        Assert.True(TrialFolders.HasRunIdentity(TrialFolders.Within(root, runs[runB.Id].EvidenceFolder), runB.Id));
        TrialSheetFiles.Publish(p);
    }

    [Fact]
    public void SpecificationChangeStopsShowingPreviousPass()
    {
        var a = Item("1");
        var p = Project(a);
        var run = Run(p, a, 1, "合格");
        TrialSheetFiles.Save(p);
        TrialSheetFiles.Publish(p);
        p.Cases = [TrialReconcile.Revise(a, a with { Criteria = "80ms" })];
        TrialSheetFiles.Save(p);
        TrialSheetFiles.Publish(p);
        Assert.Contains("要再試験", File.ReadAllText(p.ResultPath));
        Assert.Contains("仕様v01", run.EvidenceFolder);
        Assert.Contains("100ms", File.ReadAllText(Path.Combine(TrialFolders.Within(TrialFolders.Root(p.ResultPath), run.EvidenceFolder), "試験仕様.md")));
    }

    [Fact]
    public void CsvConflictDoesNotLoseDbOrRecoveryAndDoesNotOverwriteCsv()
    {
        var a = Item("1");
        var p = Project(a);
        TrialSheetFiles.Save(p);
        TrialSheetFiles.Publish(p);
        File.WriteAllText(p.ResultPath, "Excelで編集した内容");
        Run(p, a, 1, "合格");
        TrialSheetFiles.Save(p);
        Assert.Throws<IOException>(() => TrialSheetFiles.Publish(p));
        Assert.Equal("Excelで編集した内容", File.ReadAllText(p.ResultPath));
        Assert.Single(TrialSheetFiles.Open(p.ResultPath).Runs[a.Key]);
        Assert.Single(TrialSheetFiles.Restore(File.ReadAllBytes(TrialSheetFiles.Recovery(p.ResultPath)), p.ResultPath).Runs[a.Key]);
    }

    [Fact]
    public void RecoveryCanBuildAnIndependentDbWhenOriginalDbIsUnreadable()
    {
        var item = Item("1");
        var p = Project(item);
        var run = Run(p, item, 1, "合格");
        TrialSheetFiles.Save(p);
        TrialSheetFiles.Publish(p);
        var bytes = File.ReadAllBytes(TrialSheetFiles.Recovery(p.ResultPath));
        string originalDatabase = TrialSheetFiles.Database(p.ResultPath);
        File.WriteAllText(originalDatabase, "damaged DB");
        string destination = Path.Combine(dir, "restored_result.csv");
        var restored = TrialSheetFiles.RestoreToNew(bytes, p.ResultPath, destination, CancellationToken.None);
        TrialSheetFiles.Save(restored);
        TrialSheetFiles.Publish(restored);
        Assert.Equal("damaged DB", File.ReadAllText(originalDatabase));
        var loaded = TrialSheetFiles.Open(destination).Runs[item.Key].Single();
        Assert.Equal(run.Id, loaded.Id);
        Assert.True(TrialFolders.HasRunIdentity(TrialFolders.Within(TrialFolders.Root(destination), loaded.EvidenceFolder), run.Id));
        Assert.True(TrialFolders.HasRunIdentity(TrialFolders.Within(TrialFolders.Root(p.ResultPath), run.EvidenceFolder), run.Id));
    }

    public void Dispose()
    {
        // A unique directory created by this test, never a user-selected path.
        Directory.Delete(dir, recursive: true);
    }
}
