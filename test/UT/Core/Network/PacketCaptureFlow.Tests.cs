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

    [Fact]
    public void CreateEndpoint_MatchesIpAndPortOnTheSameSideAndAcceptsAnyPeer()
    {
        var endpoint = PacketCaptureFlow.CreateEndpoint(new(IPAddress.Parse("192.0.2.10"), 4000), "UDP")!;
        Assert.True(endpoint.IsEndpointOnly);
        Assert.Equal("ip and udp and ((src host 192.0.2.10 and src port 4000) or (dst host 192.0.2.10 and dst port 4000))",
            endpoint.CaptureFilter());
        Assert.Equal("(ip.src == 192.0.2.10 && udp.srcport == 4000) || (ip.dst == 192.0.2.10 && udp.dstport == 4000)",
            endpoint.DisplayFilter());
        Assert.Null(PacketCaptureFlow.CreateEndpoint(new(IPAddress.Any, 4000), "UDP"));
        Assert.Null(PacketCaptureFlow.CreateEndpoint(new(IPAddress.IPv6Loopback, 0), "TCP"));
        Assert.Null(PacketCaptureFlow.CreateEndpoint(new(IPAddress.Loopback, 4000), "ICMP"));
    }

    [Fact]
    public void ProcessEndpoints_UsesExePathAndExpandsWildcardButSkipsOtherOwners()
    {
        var loopback = IPAddress.Loopback;
        var eth = IPAddress.Parse("192.0.2.10");
        var owner = new MapProcess(1, "test", @"C:\Apps\test.exe", 1);
        var sameExe = new MapProcess(2, "test", @"C:\APPS\test.exe", 2);
        var other = new MapProcess(3, "test", @"C:\Other\test.exe", 3);
        var unknown = new MapProcess(4, "test", owner.Path, 0);
        var snapshot = new MapSnapshot(DateTimeOffset.UnixEpoch,
            [new(1, "TCP", new(IPAddress.Any, 9000), null, 2),
             new(2, "UDP", new(eth, 9001), null, 0),
             new(3, "TCP", new(eth, 9000), null, 2),
             new(3, "UDP", new(eth, 9999), null, 0),
             new(4, "UDP", new(eth, 9002), null, 0)],
            new Dictionary<int, MapProcess> { [1] = owner, [2] = sameExe, [3] = other, [4] = unknown }, [], false)
        {
            LocalAddresses = new HashSet<IPAddress> { loopback, eth, IPAddress.IPv6Loopback }
        };
        var targets = PacketCaptureFlow.ProcessEndpoints(snapshot, owner.Path!);
        Assert.Equal(new[] { "TCP|127.0.0.1:9000", "UDP|192.0.2.10:9001" }, targets.Select(flow => flow.Key));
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
