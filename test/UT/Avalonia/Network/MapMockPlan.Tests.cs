using System.Net;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapMockPlanTests
{
    [Fact]
    public void Match_UsesPeerAndPortBeforeCommonAndKeepsStatesSeparate()
    {
        var rules = new MapMockRules(new("fixture",
            [new("UDP", "127.0.0.1", 19001, 0), new("TCP", "::1", 19002, 2)],
            [new(null, null, null, "初期", "01 ??", "AB", "2"),
             new(0, "127.0.0.1", 19003, "初期", "01 ??", "CD", "2"),
             new(null, null, null, "2", "01 ??", "EF", "初期")]));
        var a = new IPEndPoint(IPAddress.Loopback, 19003);
        var b = new IPEndPoint(IPAddress.Loopback, 19004);
        Assert.Equal((byte)0xCD, Assert.Single(rules.Match(0, a, "初期", [1, 70])!.Reply));
        Assert.Equal((byte)0xAB, Assert.Single(rules.Match(0, b, "初期", [1, 70])!.Reply));
        Assert.Equal((byte)0xAB, Assert.Single(rules.Match(1, a, "初期", [1, 70])!.Reply));
        Assert.Equal((byte)0xEF, Assert.Single(rules.Match(0, a, "2", [1, 68])!.Reply));
        Assert.Null(rules.Match(0, a, "初期", [2, 70]));
        Assert.Null(rules.Match(0, a, "初期", [1]));
    }

    [Theory]
    [InlineData("0.0.0.0", "01", "AB")]
    [InlineData("192.0.2.1", "01", "AB")]
    [InlineData("127.0.0.1", "??", "AB")]
    [InlineData("127.0.0.1", "01", "??")]
    [InlineData("127.0.0.1", "0", "AB")]
    public void Compile_RejectsUnsafeOrInvalidInput(string address, string request, string reply)
    {
        Assert.Throws<InvalidDataException>(() => new MapMockRules(new("fixture",
            [new("UDP", address, 19001, 0)], [new(null, null, null, "初期", request, reply, "初期")])));
    }

    [Fact]
    public void Compile_RejectsOverlappingRulesAtSamePriority()
    {
        Assert.Throws<InvalidDataException>(() => new MapMockRules(new("fixture", [new("UDP", "::1", 19001, 0)],
            [new(null, "::1", null, "初期", "01 ??", "AB", "初期"),
             new(null, "0:0:0:0:0:0:0:1", null, "初期", "01 02", "AC", "初期")])));
    }
}
