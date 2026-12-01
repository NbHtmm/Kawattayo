using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class PacketCaptureFlowTests
{
    [Fact]
    public void CaptureFilter_MatchesBothDirectionsWithoutMixingEndpointPorts()
    {
        var flow = PacketCaptureFlow.Create(new(IPAddress.Parse("192.0.2.10"), 50123),
            new(IPAddress.Parse("192.0.2.20"), 443), "TCP")!;
        Assert.Equal("ip and tcp and ((src host 192.0.2.10 and src port 50123 and dst host 192.0.2.20 and dst port 443) or " +
            "(src host 192.0.2.20 and src port 443 and dst host 192.0.2.10 and dst port 50123))", flow.CaptureFilter());
        Assert.Equal("(ip.src == 192.0.2.10 && ip.dst == 192.0.2.20 && tcp.srcport == 50123 && tcp.dstport == 443) || " +
            "(ip.src == 192.0.2.20 && ip.dst == 192.0.2.10 && tcp.srcport == 443 && tcp.dstport == 50123)", flow.DisplayFilter());
    }

    [Fact]
    public void Create_SupportsUdpIpv6WithoutScopeAndNormalizesMappedAddresses()
    {
        var flow = PacketCaptureFlow.Create(new(IPAddress.Parse("fe80::1234%12"), 4000), new(IPAddress.IPv6Loopback, 4001), "UDP")!;
        Assert.StartsWith("ip6 and udp and ((src host fe80::1234", flow.CaptureFilter());
        Assert.StartsWith("(ipv6.src == fe80::1234", flow.DisplayFilter());
        Assert.Equal("UDP  [fe80::1234]:4000 ↔ [::1]:4001", flow.ToString());
        var mapped = PacketCaptureFlow.Create(new(IPAddress.Loopback.MapToIPv6(), 1234), new(IPAddress.Loopback, 443), "TCP")!;
        Assert.Equal("127.0.0.1", mapped.LeftAddress);
    }

    [Fact]
    public void Combine_UnionsTcpAndUdpWithoutDuplicatesOrMixingEndpointPorts()
    {
        var a = new IPEndPoint(IPAddress.Loopback, 8080);
        var b = new IPEndPoint(IPAddress.Loopback, 50000);
        var tcp = PacketCaptureFlow.Create(a, b, "TCP")!;
        var reverse = PacketCaptureFlow.Create(b, a, "TCP")!;
        var udp = PacketCaptureFlow.Create(a, b, "UDP")!;
        Assert.Equal($"({tcp.CaptureFilter()}) or ({udp.CaptureFilter()})", PacketCaptureFlow.Combine([tcp, reverse, udp], live: true));
        Assert.Equal($"({tcp.DisplayFilter()}) || ({udp.DisplayFilter()})", PacketCaptureFlow.Combine([tcp, reverse, udp], live: false));
        Assert.Throws<ArgumentException>(() => PacketCaptureFlow.Combine([], live: true));
    }

    [Theory]
    [InlineData("0.0.0.0", "127.0.0.1", 4000, "UDP")]
    [InlineData("::", "::1", 4000, "UDP")]
    [InlineData("::1", "127.0.0.1", 4000, "UDP")]
    [InlineData("127.0.0.1", "127.0.0.1", 0, "TCP")]
    [InlineData("127.0.0.1", "127.0.0.1", 4000, "TCP other")]
    public void Create_DoesNotProduceAnUncertainFilter(string left, string right, int port, string protocol) =>
        Assert.Null(PacketCaptureFlow.Create(new(IPAddress.Parse(left), port), new(IPAddress.Parse(right), 4001), protocol));
}
