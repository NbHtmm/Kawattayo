using Xunit;

namespace ShareFileWatch;

public sealed class RestoreCheckpointTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "KawattayoRestoreTest-" + Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(_base, "source");
    private string Data => Path.Combine(_base, "data");
    private CancellationToken Stop => TestContext.Current.CancellationToken;

    public RestoreCheckpointTests() { Directory.CreateDirectory(Source); Directory.CreateDirectory(Data); }
    public void Dispose() => Directory.Delete(_base, true);

    [Fact]
    public void CreateAndApply_RecreatesReplacesAndPreservesOriginalsAndUnrelatedFiles()
    {
        var service = new RestoreCheckpoint(Data);
        Write("a.ini", "original"); Write("deleted.log", "restore"); Write("other.db", "leave intact");
        var point = Point(service);
        Write("a.ini", "working!"); File.Delete(Path.Combine(Source, "deleted.log")); Write("z.log", "new");
        var plan = service.Preview(point, Stop);
        Assert.Equal(new[] { RestoreKind.Replace, RestoreKind.Recreate, RestoreKind.Retire }, plan.Steps.Select(x => x.Kind));
        Assert.Equal("working!", Read("a.ini"));
        Assert.Throws<IOException>(() => service.Apply(plan, false, Stop));
        var result = service.Apply(plan, true, Stop);
        Assert.Equal("完了", result.State);
        Assert.Equal("original", Read("a.ini"));
        Assert.Equal("restore", Read("deleted.log"));
        Assert.Equal("leave intact", Read("other.db"));
        Assert.False(File.Exists(Path.Combine(Source, "z.log")));
        Assert.Equal("working!", File.ReadAllText(Path.Combine(result.Backup, "a.ini")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(result.Backup, "z.log")));
        Assert.Empty(service.Preview(point, Stop).Steps);
    }

    [Fact]
    public void Apply_RejectsStateChangedAfterApprovalEvenWhenSizeMatches()
    {
        var service = new RestoreCheckpoint(Data);
        Write("a.ini", "000");
        var point = Point(service);
        Write("a.ini", "111");
        var plan = service.Preview(point, Stop);
        var file = Path.Combine(Source, "a.ini");
        var before = File.GetLastWriteTimeUtc(file);
        Write("a.ini", "222"); File.SetLastWriteTimeUtc(file, before);
        Assert.Throws<IOException>(() => service.Apply(plan, true, Stop));
        Assert.Equal("222", Read("a.ini"));
        Assert.Empty(service.History());
    }

    [Fact]
    public void History_DetectsChangeAfterSwitchBeforeCompletionRecordWithoutTouchingLaterFile()
    {
        var service = new RestoreCheckpoint(Data, () => throw new InvalidOperationException("simulated termination before completion record"));
        Write("a.ini", "checkpoint A"); Write("z.ini", "checkpoint Z");
        var point = Point(service);
        Write("a.ini", "working A"); Write("z.ini", "working Z");
        var plan = service.Preview(point, Stop);
        Assert.Throws<InvalidOperationException>(() => service.Apply(plan, true, Stop));

        // 新しいインスタンスで作業記録と実ファイルから再判定する。自動再開はしない。
        var result = Assert.Single(new RestoreCheckpoint(Data).History());
        Assert.Equal("中断・要確認", result.State);
        Assert.Contains("変更を確認（完了記録なし）", result.Results[0]);
        Assert.Contains("未実行", result.Results[1]);
        Assert.Equal("working A", File.ReadAllText(Path.Combine(result.Backup, "a.ini")));
        Assert.Equal("checkpoint A", Read("a.ini"));
        Assert.Equal("working Z", Read("z.ini"));
    }

    [Fact]
    public void Create_EmptyPointRetiresLaterMatchingFilesWithoutTakingDatabase()
    {
        var service = new RestoreCheckpoint(Data);
        Assert.Throws<ArgumentException>(() => RestoreCheckpoint.ParseExtensions(".sqlite .db"));
        var point = Point(service);
        Assert.Empty(point.Files);
        Write("new.log", "later"); Write("new.db", "leave");
        var result = service.Apply(service.Preview(point, Stop), true, Stop);
        Assert.Equal("完了", result.State);
        Assert.Equal("leave", Read("new.db"));
        Assert.Equal("later", File.ReadAllText(Path.Combine(result.Backup, "new.log")));
    }

    [Fact]
    public void Target_RejectsDriveRootUncAndApplicationData()
    {
        var service = new RestoreCheckpoint(Data);
        Assert.Throws<IOException>(() => service.Target(Path.GetPathRoot(Source)!));
        Assert.Throws<IOException>(() => service.Target(@"\\server\share\sandbox"));
        Assert.Throws<IOException>(() => service.Target(Data));
        Assert.Throws<IOException>(() => service.Target(_base));
    }

    [Fact]
    public void Apply_RejectsKnownRunningExecutable()
    {
        var service = new RestoreCheckpoint(Data);
        Write("a.ini", "before");
        var extensions = RestoreCheckpoint.ParseExtensions(".ini");
        var point = service.Create("baseline", Source, extensions, service.PreviewSelection(Source, extensions, Stop), Stop, Environment.ProcessPath);
        Write("a.ini", "after");
        Assert.Throws<IOException>(() => service.Apply(service.Preview(point, Stop), true, Stop));
        Assert.Equal("after", Read("a.ini"));
    }

    [Fact]
    public void Preview_RejectsCorruptArchivedBytes()
    {
        var service = new RestoreCheckpoint(Data);
        Write("a.ini", "prior");
        var point = Point(service);
        File.WriteAllText(Path.Combine(Data, RestoreCheckpoint.DirectoryName, "points", point.Id, "files", "a.ini"), "corrupt");
        Write("a.ini", "current");
        Assert.Throws<IOException>(() => service.Preview(point, Stop));
        Assert.Equal("current", Read("a.ini"));
    }

    [Fact]
    public void Create_RejectsChangeAfterSelectionAndDoesNotListIncompletePoint()
    {
        var service = new RestoreCheckpoint(Data);
        Write("a.ini", "first");
        string[] ext = [".ini"];
        var selection = service.PreviewSelection(Source, ext, Stop);
        Write("a.ini", "changed");
        Assert.Throws<IOException>(() => service.Create("base", Source, ext, selection, Stop));
        Assert.Empty(service.PointsList());
    }

    private RestorePoint Point(RestoreCheckpoint service)
    {
        string[] ext = [".ini", ".log"];
        return service.Create("baseline", Source, ext, service.PreviewSelection(Source, ext, Stop), Stop);
    }

    private void Write(string name, string text) => File.WriteAllText(Path.Combine(Source, name), text);
    private string Read(string name) => File.ReadAllText(Path.Combine(Source, name));
}
