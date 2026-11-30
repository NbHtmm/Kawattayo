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
            var first = TrialResultFiles.Save(project, null);
            Assert.Equal(File.ReadAllBytes(project.ResultPath), File.ReadAllBytes(backup));
            project.Runs[item.Id][0].Result = "最新の結果";
            var second = TrialResultFiles.Save(project, first);
            Assert.Equal("元の仕様", File.ReadAllText(input));
            Assert.Equal(first, TrialResultFiles.Read(backup).Revision);
            Assert.Equal(second, TrialResultFiles.Read(project.ResultPath).Revision);
            Assert.Throws<IOException>(() => TrialResultFiles.Save(project, first));
            Assert.Equal(first, TrialResultFiles.Read(backup).Revision);

            File.Delete(input);
            var restored = TrialResultFiles.Read(backup).Project;
            restored.ResultPath = TrialResultFiles.ResultPath(Path.Combine(dir.FullName, "復元"));
            TrialResultFiles.Save(restored, null);
            Assert.Equal("下書き", TrialResultFiles.Read(restored.ResultPath).Project.Runs[item.Id][0].Result);
            Assert.Equal("最新の結果", TrialResultFiles.Read(project.ResultPath).Project.Runs[item.Id][0].Result);
            Assert.Throws<IOException>(() => TrialResultFiles.Save(restored, null));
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
            var first = TrialResultFiles.Save(project, null);
            var backup = File.ReadAllBytes(project.ResultPath + ".bak");
            using (var open = File.Open(project.ResultPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.ThrowsAny<IOException>(() => TrialResultFiles.Save(project, first));
            Assert.Equal(backup, File.ReadAllBytes(project.ResultPath + ".bak"));
            Assert.Equal(first, TrialResultFiles.Read(project.ResultPath).Revision);
        }
        finally { dir.Delete(recursive: true); }
    }
}
