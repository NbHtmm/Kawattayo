using Xunit;

namespace ShareFileWatch;

public class TrialResultFilesTests
{
    [Fact]
    public void SavesPriorRevisionAndRestoresWithoutOriginalSpecificationOrDatabase()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var input = Path.Combine(dir.FullName, "試験.csv");
            File.WriteAllText(input, "元の仕様");
            var item = new TrialCase("A-1-2-3", "", "", "", "", "手順", "規格");
            var project = new TrialProject { CsvPath = input, Cases = [item], ResultPath = TrialResultFiles.ResultPath(input),
                Runs = { [item.Id] = [new() { Number = 1, Started = DateTimeOffset.UtcNow, Result = "下書き" }] } };
            var backup = project.ResultPath + ".bak";
            var first = TrialLegacyFixture.Save(project, null);
            Assert.Equal(File.ReadAllBytes(project.ResultPath), File.ReadAllBytes(backup));
            project.Runs[item.Id][0].Result = "最新の結果";
            var second = TrialLegacyFixture.Save(project, first);
            Assert.Equal("元の仕様", File.ReadAllText(input));
            Assert.Equal(first, TrialLegacyFixture.Read(backup).Revision);
            Assert.Equal(second, TrialLegacyFixture.Read(project.ResultPath).Revision);
            Assert.Throws<IOException>(() => TrialLegacyFixture.Save(project, first));
            Assert.Equal(first, TrialLegacyFixture.Read(backup).Revision);

            File.Delete(input);
            var restored = TrialLegacyFixture.Read(backup).Project;
            restored.ResultPath = TrialResultFiles.ResultPath(Path.Combine(dir.FullName, "復元"));
            TrialLegacyFixture.Save(restored, null);
            Assert.Equal("下書き", TrialLegacyFixture.Read(restored.ResultPath).Project.Runs[item.Id][0].Result);
            Assert.Equal("最新の結果", TrialLegacyFixture.Read(project.ResultPath).Project.Runs[item.Id][0].Result);
            Assert.Throws<IOException>(() => TrialLegacyFixture.Save(restored, null));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void LockedResult_DoesNotChangePreviousBackup()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var project = new TrialProject { ResultPath = Path.Combine(dir.FullName, "locked_result.csv") };
            var first = TrialLegacyFixture.Save(project, null);
            var backup = File.ReadAllBytes(project.ResultPath + ".bak");
            using (var open = File.Open(project.ResultPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.ThrowsAny<IOException>(() => TrialLegacyFixture.Save(project, first));
            Assert.Equal(backup, File.ReadAllBytes(project.ResultPath + ".bak"));
            Assert.Equal(first, TrialLegacyFixture.Read(project.ResultPath).Revision);
        }
        finally { dir.Delete(recursive: true); }
    }
}
