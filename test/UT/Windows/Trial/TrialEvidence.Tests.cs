using Xunit;

namespace ShareFileWatch;

public class TrialEvidenceTests
{
    [Fact]
    public async Task Search_UsesLiteralSelectionAndOnlyCollectedMatchingExtensions()
    {
        var stop = TestContext.Current.CancellationToken;
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "startup.LOG"), "ok\n[WARN] 起動時間(ms): 41\nWARN 起動時間: 41\n", stop);
            await File.WriteAllTextAsync(Path.Combine(directory, "failed.log"), "[WARN] 起動時間(ms): 41", stop);
            var files = new TrialArtifact[] { new("startup.LOG", "startup.LOG", "収集済み", null), new("failed.log", "failed.log", "収集失敗", "拒否") };
            var search = await TrialEvidence.Search(directory, files, TrialEvidence.Extensions(".log"), "[WARN] 起動時間(ms)", stop);
            var hit = Assert.Single(search.Rows);
            Assert.Equal("startup.LOG", hit.File.Name);
            Assert.Equal(2, hit.Line);
        }
        finally
        {
            foreach (var name in new[] { "startup.LOG", "failed.log" }) File.Delete(Path.Combine(directory, name));
            Directory.Delete(directory);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_FromTwoRootsPreservesDistinctCopiesAndEarlierCaptures(bool grouped)
    {
        var stop = TestContext.Current.CancellationToken;
        var folder = Path.Combine(Path.GetTempPath(), "KawattayoCaptureTest-" + Guid.NewGuid().ToString("N"));
        var first = Path.Combine(folder, "source1");
        var second = Path.Combine(folder, "source2");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        try
        {
            var service = new Checkpoints(new SqliteCheckpointRepository(Path.Combine(folder, "trial.sqlite3"), _ => false),
                new WindowsCheckpointScanner(_ => false), new LocalDownloads(), TimeProvider.System);
            var removed = Path.Combine(first, "removed.txt");
            File.WriteAllText(removed, "gone");
            var ids = grouped ? new[] { service.CreateTargets("both", [first, second], true, "", stop).Id }
                : [service.Create("one", first, true, "", stop).Id, service.Create("two", second, true, "", stop).Id];
            File.Delete(removed);
            File.WriteAllText(Path.Combine(first, "same.log"), "one");
            File.WriteAllText(Path.Combine(second, "same.log"), "two");
            var a = Path.Combine(folder, "a");
            var one = TrialEvidence.Collect(service, ids, "a", a, stop);
            Assert.Equal("成功", one.Outcome);
            Assert.Equal(2, one.Files.Count(x => x.ChangeKind == "Added"));
            Assert.Single(one.Files, x => x.ChangeKind == "Deleted");
            var copies = one.Files.Where(x => x.Status == "収集済み").Select(x => TrialEvidence.ExistingCopy(a, x)).ToArray();
            Assert.Equal(new[] { "one", "two" }, copies.Select(File.ReadAllText));
            File.WriteAllText(Path.Combine(first, "same.log"), "changed");
            var b = Path.Combine(folder, "b");
            var two = TrialEvidence.Collect(service, ids, "b", b, stop);
            Assert.Equal("changed", File.ReadAllText(TrialEvidence.ExistingCopy(b, two.Files.First(x => x.Status == "収集済み"))));
            Assert.Equal("one", File.ReadAllText(copies[0]));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Collect_AlreadyCancelledIsNotSuccessful()
    {
        var cancelled = new CancellationToken(true);
        var result = TrialEvidence.Collect(null!, [], "cancelled", "", cancelled);
        Assert.Equal("中止", result.Outcome);
        Assert.Empty(result.Files);
    }

    [Fact]
    public void ExistingCopy_RejectsOutsideAndUnconfirmedFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "trial");
        Assert.Throws<IOException>(() => TrialEvidence.ExistingCopy(root, new("x.log", "../x.log", "収集済み", null)));
        Assert.Throws<IOException>(() => TrialEvidence.ExistingCopy(root, new("x.log", "x.log", "収集失敗", null)));
    }
}