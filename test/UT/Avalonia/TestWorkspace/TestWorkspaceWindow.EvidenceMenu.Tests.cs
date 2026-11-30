using Xunit;

namespace ShareFileWatch;

public class EvidenceMenuTests
{
    [Theory]
    [InlineData("trace.pcapng", true)]
    [InlineData("trace.LOG", true)]
    [InlineData("program.exe", false)]
    [InlineData("file.lnk", false)]
    [InlineData("script.ps1", false)]
    public void DefaultViewerAcceptsDataNotExecutables(string file, bool expected) =>
        Assert.Equal(expected, TestWorkspaceWindow.CanOpenWithWindows(file));

    [Fact]
    public void PreviousVersion_IgnoresDifferentFoldersFailuresAndLaterCaptures()
    {
        var currentFile = new TrialArtifact("startup.log", "01-logs/startup.log", "収集済み", null);
        var otherFolder = currentFile with { Relative = "02-logs/startup.log" };
        var old = new TrialCapture("earlier", DateTimeOffset.UtcNow, [currentFile]);
        var missing = new TrialCapture("missing", DateTimeOffset.UtcNow, [currentFile with { Status = "収集失敗" }, otherFolder]);
        var current = new TrialCapture("current", DateTimeOffset.UtcNow, [currentFile]);
        var later = new TrialCapture("later", DateTimeOffset.UtcNow, [currentFile]);
        Assert.Equal(old, TestWorkspaceWindow.PreviousEvidenceVersion([old, missing, current, later], current, currentFile)?.Capture);
        Assert.Null(TestWorkspaceWindow.PreviousEvidenceVersion([missing, current, later], current, currentFile));
    }
}
