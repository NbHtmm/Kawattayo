using Xunit;

namespace ShareFileWatch;

public sealed class ChangeBatchTests
{
    [Fact]
    public void CombinesFlagsAndKeepsDeliveredNotificationsIndependent()
    {
        var batch = new ChangeBatch<string>();
        Assert.Null(batch.Drain());
        batch.Record(change: true, save: false);
        batch.Add("a");
        batch.Record(change: false, save: true);
        batch.Add("b");
        var first = batch.Drain()!.Value;
        Assert.True(first.Changed);
        Assert.True(first.NeedsSave);
        Assert.Equal(new[] { "a", "b" }, first.Notifications);
        batch.Record(change: false, save: false);
        batch.Add("c");
        var second = batch.Drain()!.Value;
        Assert.False(second.Changed);
        Assert.False(second.NeedsSave);
        Assert.Equal("c", Assert.Single(second.Notifications));
        Assert.Equal(2, first.Notifications.Length);
        Assert.Null(batch.Drain());
    }
}
