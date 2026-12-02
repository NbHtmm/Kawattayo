using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class MapPacketOwnershipTests
{
    private static readonly DateTimeOffset Observed = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CreateRecord_NormalizesMappedAddressAndKeepsKnownIdentity()
    {
        var result = Assert.IsType<MapReplayOwnerEvent>(MapPacketOwnership.CreateRecord(Event(),
            new MapProcess(55, "sample.exe", @"C:\demo\sample.exe", Observed.AddSeconds(-1).UtcTicks)));
        Assert.Equal(Observed.UtcTicks, result.UtcTicks);
        Assert.Equal("127.0.0.1", result.SourceAddress);
        Assert.Equal(1234, result.SourcePort);
        Assert.Equal(55, result.Pid);
        Assert.True(result.Send);
    }

    [Fact]
    public void CreateRecord_DoesNotAttributeAnOldEventToAReusedPid()
    {
        Assert.Null(MapPacketOwnership.CreateRecord(Event(), null));
        Assert.Null(MapPacketOwnership.CreateRecord(Event(), new(55, "next.exe", null, Observed.AddTicks(1).UtcTicks)));
        Assert.Null(MapPacketOwnership.CreateRecord(Event(), new(55, "unknown.exe", null, 0)));
        Assert.Null(MapPacketOwnership.CreateRecord(Event(), new(54, "other.exe", null, Observed.UtcTicks)));
    }

    private static MapTraffic Event() => new(Observed, 55, "UDP",
        new(IPAddress.Loopback.MapToIPv6(), 1234), new(IPAddress.Loopback, 5678), true, 4);
}