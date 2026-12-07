using Xunit;

namespace ShareFileWatch.Tests;

public sealed class TrafficBatchTests
{
    [Fact]
    public void Add_MergesSameFlowAndDropsOnlyNewFlowsAtLimit()
    {
        var local = System.Net.IPEndPoint.Parse("192.168.0.10:50000");
        var remote = System.Net.IPEndPoint.Parse("203.0.113.5:443");
        var other = System.Net.IPEndPoint.Parse("203.0.113.6:443");
        var start = DateTimeOffset.UnixEpoch;
        var batch = new TrafficBatch(limit: 2);
        // 同じ流れを何度受けても1件のまま、時刻・容量・件数を合算する。
        for (int i = 0; i < 10000; i++)
        {
            Assert.True(batch.Add(new(start.AddMilliseconds(i), 42, "TCP", local, remote, true, 100)));
        }
        Assert.True(batch.Add(new(start, 42, "TCP", remote, local, false, 7)));
        Assert.False(batch.Add(new(start, 42, "TCP", local, other, true, 1)));
        var drained = batch.Drain();
        Assert.Equal(2, drained.Length);
        var sent = Assert.Single(drained, m => m.Send);
        Assert.Equal(10000, sent.Count);
        Assert.Equal(1_000_000u, sent.Bytes);
        Assert.Equal(start.AddMilliseconds(9999), sent.Time);
        Assert.Equal(0, batch.Count);
        // 取り出した後は新しい流れを再び受け付ける。
        Assert.True(batch.Add(new(start, 42, "TCP", local, other, true, 1)));
    }
}
