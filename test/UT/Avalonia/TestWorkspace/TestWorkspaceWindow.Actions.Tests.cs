using Xunit;

namespace ShareFileWatch;

public class TestWorkspaceWindowActionsTests
{
    [Fact]
    public void ValidSha_RequiresFullHexadecimalObjectId()
    {
        Assert.True(TestWorkspaceWindow.ValidSha(new string('a', 40)));
        Assert.True(TestWorkspaceWindow.ValidSha(new string('B', 64)));
        Assert.False(TestWorkspaceWindow.ValidSha("7e52ab4"));
        Assert.False(TestWorkspaceWindow.ValidSha(new string('z', 40)));
    }
}