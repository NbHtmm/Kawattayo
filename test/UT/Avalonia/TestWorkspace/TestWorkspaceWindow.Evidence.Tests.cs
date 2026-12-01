using Xunit;

namespace ShareFileWatch;

public class TestWorkspaceWindowEvidenceTests
{
    [Fact]
    public void LogContext_SelectsTheLiteralMatchInTheRequestedLine()
    {
        var section = TestWorkspaceWindow.LogContext("start\n[WARN] x(ms)\nend", 2, "[warn] x(ms)");
        Assert.Equal("[WARN] x(ms)", section.Text.Substring(section.Start, 12));
        Assert.Contains("3  end", section.Text);
    }
}