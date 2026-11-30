using ShareFileWatch;
using Xunit;

public sealed class SqliteCheckpointRepositoryTests
{
    [Fact]
    public void MultiTargetCheckpointPersistsFolderAndFileIdentityAndCollectsWithoutCollision()
    {
        using var fixture = new Fixture();
        var service = fixture.Open();
        var old = service.Create("旧形式", fixture.First, false, "", CancellationToken.None);
        var point = service.CreateTargets("混在", [fixture.First, fixture.Second, fixture.Config, fixture.First],
            true, "", CancellationToken.None);

        File.WriteAllText(fixture.FirstLog, "A の更新");
        File.WriteAllText(fixture.SecondLog, "B の更新");
        File.WriteAllText(fixture.Config, "個別の設定ファイルを更新");
        service = fixture.Open();
        var list = service.List();
        Assert.Equal(3, list.Single(x => x.Id == point.Id).TargetCount);
        Assert.Empty(list.Single(x => x.Id == old.Id).Targets);
        var legacy = service.Compare(old.Id, CancellationToken.None);
        Assert.Null(Assert.Single(legacy.Changes).TargetLabel);
        var (info, changes) = service.Compare(point.Id, CancellationToken.None);
        Assert.Equal(new[] { false, false, true }, info.Targets.Select(x => x.IsFile));
        Assert.Equal(new[] { 0, 1, 2 }, changes.Select(x => x.TargetIndex));
        Assert.All(changes, x => Assert.Equal(DifferenceKind.Updated, x.Kind));

        string output = Path.Combine(fixture.DirectoryPath, "output");
        var copies = service.Collect(info, changes, output, CancellationToken.None);
        Assert.Equal(new[] { "A の更新", "B の更新", "個別の設定ファイルを更新" },
            copies.Select(x => File.ReadAllText(x.Saved!)));
        Assert.Equal(new[] { @"01-logs\same.log", @"02-logs\same.log", @"03-config.txt\config.txt" },
            copies.Select(x => Path.GetRelativePath(output, x.Saved!)));
        Assert.All(service.Collect(info, changes, output, CancellationToken.None), x => Assert.Null(x.Saved));
        Assert.Throws<IOException>(() => service.Collect(info, [changes[0]], fixture.Second, CancellationToken.None));

        File.Delete(fixture.Config);
        var after = service.Compare(point.Id, CancellationToken.None);
        Assert.Equal(DifferenceKind.Deleted, after.Changes.Single(x => x.TargetIndex == 2).Kind);
    }

    [Fact]
    public void BadTargetDoesNotSavePartialCheckpointAndUnavailableTargetDoesNotEraseItsBaseline()
    {
        using var fixture = new Fixture();
        var service = fixture.Open();
        Assert.ThrowsAny<IOException>(() => service.CreateTargets("保存不可", [fixture.First, Path.Combine(fixture.DirectoryPath, "missing")],
            true, "", CancellationToken.None));
        Assert.Empty(service.List());
        var point = service.CreateTargets("保存可", [fixture.First, fixture.Second], true, "", CancellationToken.None);
        Directory.Move(fixture.Second, fixture.Second + "-offline");
        File.WriteAllText(fixture.FirstLog, "A だけが確認できる");
        var (_, changes) = service.Compare(point.Id, CancellationToken.None);
        Assert.Equal(DifferenceKind.Updated, Assert.Single(changes, x => x.TargetIndex == 0).Kind);
        Assert.Equal(DifferenceKind.Unconfirmed, Assert.Single(changes, x => x.TargetIndex == 1).Kind);
    }

    private sealed class Fixture : IDisposable
    {
        internal string DirectoryPath { get; } = Directory.CreateTempSubdirectory("kw-targets-").FullName;
        internal string First => Path.Combine(DirectoryPath, "appA", "logs");
        internal string Second => Path.Combine(DirectoryPath, "appB", "logs");
        internal string FirstLog => Path.Combine(First, "same.log");
        internal string SecondLog => Path.Combine(Second, "same.log");
        internal string Config => Path.Combine(DirectoryPath, "config.txt");

        internal Fixture()
        {
            Directory.CreateDirectory(First);
            Directory.CreateDirectory(Second);
            File.WriteAllText(FirstLog, "A");
            File.WriteAllText(SecondLog, "B");
            File.WriteAllText(Config, "old");
        }

        internal Checkpoints Open() => new(new SqliteCheckpointRepository(Path.Combine(DirectoryPath, "db.sqlite"), _ => false),
            new WindowsCheckpointScanner(_ => false), new LocalDownloads(), TimeProvider.System);

        public void Dispose() => Directory.Delete(DirectoryPath, recursive: true);
    }
}
