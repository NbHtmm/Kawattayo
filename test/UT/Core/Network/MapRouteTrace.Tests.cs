using System.Net;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapRouteTraceTests
{
    [Theory]
    [InlineData("192.168.1.50", true)]
    [InlineData("203.0.113.18", true)]
    [InlineData("2001:db8::8", true)]
    [InlineData("fe80::1%3", true)]
    [InlineData("fe80::1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("ff02::1", false)]
    public void CanProbe_AllowsObservedUnicastWithoutAnAllowList(string address, bool expected) =>
        Assert.Equal(expected, MapRouteTrace.CanProbe(IPAddress.Parse(address)));

    [Fact]
    public void NextTarget_PrefersUnvisitedThenOldestAndRespectsTheInterval()
    {
        var older = IPAddress.Parse("192.0.2.1");
        var recent = IPAddress.Parse("192.0.2.2");
        var fresh = IPAddress.Parse("192.0.2.3");
        var completed = new Dictionary<IPAddress, long> { [older] = 10_000, [recent] = 40_000 };
        long? Last(IPAddress ip) => completed.TryGetValue(ip, out long tick) ? tick : null;
        Assert.Equal(fresh, MapRouteTrace.NextTarget([IPAddress.Loopback, older, fresh, recent], Last, 70_000, 30));
        Assert.Equal(older, MapRouteTrace.NextTarget([recent, older], Last, 70_000, 30));
        Assert.Null(MapRouteTrace.NextTarget([recent, older], Last, 39_999, 30));
        Assert.Equal(older, MapRouteTrace.NextTarget([recent, older], Last, 40_000, 30));
    }

    [Fact]
    public void Parse_IdentifiesIntermediateRouterTimeoutAndDestination()
    {
        string output = """
            203.0.113.18 へのルートをトレースしています
              1     1 ms     1 ms     1 ms   192.0.2.1
              2      *        *        *     要求がタイムアウトしました。
              3    10 ms      *       11 ms  203.0.113.18
            トレースを完了しました。
            """;
        var result = MapRouteTrace.Parse(output, IPAddress.Parse("203.0.113.18"), DateTimeOffset.UnixEpoch, 0);
        Assert.Equal(3, result.Hops.Length);
        Assert.Equal(IPAddress.Parse("192.0.2.1"), result.Hops[0].Address);
        Assert.Null(result.Hops[1].Address);
        Assert.True(result.Reached);
        Assert.False(result.Failed);
    }

    [Fact]
    public void Parse_RetainsPartialRouteWithoutClaimingDestinationReached()
    {
        string output = " 1  1 ms * 1 ms 2001:db8::1\n 2  * * * Request timed out.";
        var result = MapRouteTrace.Parse(output, IPAddress.Parse("2001:db8::3"), DateTimeOffset.UnixEpoch, 0);
        Assert.Equal(2, result.Hops.Length);
        Assert.False(result.Reached);
        Assert.False(result.Failed);
    }
}
