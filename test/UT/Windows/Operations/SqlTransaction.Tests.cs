using Xunit;

namespace ShareFileWatch;

public sealed class SqlTransactionTests
{
    [Fact]
    public void CommitsAfterWorkAndReturnsValue()
    {
        List<string> actions = [];
        Assert.Equal(9, SqlTransaction.Run(actions.Add, write: false, () => { actions.Add("work"); return 9; }));
        Assert.Equal(new[] { "BEGIN", "work", "COMMIT" }, actions);
    }

    [Fact]
    public void KeepsTheOriginalErrorWhenRollbackFails()
    {
        List<string> actions = [];
        var original = new IOException("commit error");
        var error = Assert.Throws<IOException>(() => SqlTransaction.Run(sql =>
        {
            actions.Add(sql);
            if (sql == "COMMIT") throw original;
            if (sql == "ROLLBACK") throw new IOException("already rolled back");
        }, write: true, () => actions.Add("work")));
        Assert.Same(original, error);
        Assert.Equal(new[] { "BEGIN IMMEDIATE", "work", "COMMIT", "ROLLBACK" }, actions);
    }
}
