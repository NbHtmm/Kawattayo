using System.Net;
using System.Text;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapReplaySearchQueryTests
{
    [Fact]
    public void Find_UsesExactPortAndSameEndpoint_WhenAddressAndPortAreSet()
    {
        var address = IPAddress.Parse("192.0.2.1");
        MapReplayRow[] rows = [
            Row("192.0.2.1", 443, "UDP", "alpha"),
            Row("192.0.2.1", 1443, "UDP", "alpha"),
            Row("192.0.2.9", 443, "UDP", "alpha", "192.0.2.1"),
            Row("192.0.2.1", 443, "TCP", "alpha"),
            Row("192.0.2.1", 443, "UDP", "beta"),
            Row("192.0.2.9", 5599, "UDP", "alpha", "192.0.2.1", 443)
        ];

        Assert.Equal([0, 5], MapReplaySearchQuery.Find(rows,
            new(address, 443, "UDP", "alpha"), null, TestContext.Current.CancellationToken));
        Assert.Equal([0, 2, 3, 4, 5], MapReplaySearchQuery.Find(rows,
            new(Port: 443), null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Find_MatchesIpv6AndUtf8_WithoutTreatingAnUnknownFrameAsPayload()
    {
        var row = Row("2001:db8::1", 443, "UDP", "前:温度:後");
        var unknown = row with { Packet = row.Packet with { Source = null, Destination = null, Protocol = "不明" } };
        Assert.Equal([0], MapReplaySearchQuery.Find([row, unknown],
            new(IPAddress.Parse("2001:0db8:0:0:0:0:0:1"), Data: "温度"), null, TestContext.Current.CancellationToken));
        Assert.Equal([0], MapReplaySearchQuery.Find([row, unknown], new(Data: "温度"), null, TestContext.Current.CancellationToken));
        Assert.Empty(MapReplaySearchQuery.Find([row], new(Message: "温度"), null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Find_HonorsCancellationBeforeReadingPackets()
    {
        MapReplayRow[] rows = [Row("192.0.2.1", 443, "TCP", "")];
        Assert.Throws<OperationCanceledException>(() =>
            MapReplaySearchQuery.Find(rows, new(Port: 443), null, new CancellationToken(true)));
    }

    private static MapReplayRow Row(string source, int port, string protocol, string payload,
        string destination = "192.0.2.2", int destinationPort = 5678)
    {
        byte[] data = Encoding.UTF8.GetBytes(payload);
        return new("synthetic.pcap", new(1, null, protocol,
            new(IPAddress.Parse(source), port), new(IPAddress.Parse(destination), destinationPort),
            (uint)data.Length, data.Length, data, data.Length), null, null);
    }
}
