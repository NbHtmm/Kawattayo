using System.Net;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapRouteTraceTests
{
    [Theory]
    [InlineData("192.0.2.8; 2001:db8::8", true, 2)]
    [InlineData("::ffff:192.0.2.8, 192.0.2.8", true, 1)]
    [InlineData("127.0.0.1", false, 0)]
    [InlineData("224.0.0.1", false, 0)]
    [InlineData("192.0.2.0/24", false, 0)]
    [InlineData("example.invalid", false, 0)]
    public void TryParseTargets_AcceptsOnlyExplicitUnicastAddresses(string text, bool expected, int count)
    {
        Assert.Equal(expected, MapRouteTrace.TryParseTargets(text, out var targets));
        Assert.Equal(count, targets.Count);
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
