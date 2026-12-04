using System.Buffers.Binary;
using System.Net;
using System.Text;
using Xunit;

namespace ShareFileWatch;

public sealed class MapReplayEtlOwnersTests
{
    [Theory]
    [InlineData("4d4f80d9-c8bd-4d73-bb5b-19c90402c5ac", 160, 1)]
    [InlineData("4d4f80d9-c8bd-4d73-bb5b-19c90402c5ac", 20, 0)]
    [InlineData("2ed6006e-4729-4609-b423-3ee7bcd678ef", 1001, 2)]
    [InlineData("d84521f7-2235-4237-a7c0-14e3a9676286", 1001, 2)]
    [InlineData("2ed6006e-4729-4609-b423-3ee7bcd678ef", 1002, 0)]
    [InlineData("7dd42a49-5329-4832-8dfd-43d979153a88", 160, 0)]
    public void ClassifyPacket_UsesProviderAndPacketEventId(string provider, int id, int expected) =>
        Assert.Equal((MapReplayEtlOwners.PacketKind)expected, MapReplayEtlOwners.ClassifyPacket(Guid.Parse(provider), id));

    [Theory]
    [InlineData("c22d1b14-c242-49de-9f17-1d76b8b9c458", 60011, true)]
    [InlineData("c22d1b14-c242-49de-9f17-1d76b8b9c458", 60012, true)]
    [InlineData("c22d1b14-c242-49de-9f17-1d76b8b9c458", 60021, true)]
    [InlineData("c22d1b14-c242-49de-9f17-1d76b8b9c458", 60022, true)]
    [InlineData("c22d1b14-c242-49de-9f17-1d76b8b9c458", 60031, false)]
    [InlineData("7dd42a49-5329-4832-8dfd-43d979153a88", 60011, false)]
    public void IsWfpTransport_SeparatesTransportFromAuthAndOtherProviders(string provider, int id, bool expected)
    {
        var guid = Guid.Parse(provider);
        Assert.Equal(expected, MapReplayEtlOwners.IsWfpTransport(guid, id));
        Assert.Equal(MapReplayEtlOwners.PacketKind.None, MapReplayEtlOwners.ClassifyPacket(guid, id));
    }

    [Theory]
    [InlineData(10, "TCP", true)]
    [InlineData(43, "UDP", false)]
    public void DecodeNetwork_UsesPayloadPidAndDirectedAddresses(int id, string protocol, bool send)
    {
        byte[] data = new byte[20];
        BinaryPrimitives.WriteInt32LittleEndian(data, 42);
        new byte[] { 192, 0, 2, 2, 192, 0, 2, 1 }.CopyTo(data, 8);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(16), 8080);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(18), 40000);
        var result = MapReplayEtlOwners.DecodeNetwork(id, data, DateTimeOffset.UnixEpoch);
        Assert.NotNull(result);
        Assert.Equal(42, result.Pid);
        Assert.Equal(protocol, result.Protocol);
        Assert.Equal(send, result.Send);
        Assert.Equal("192.0.2.1:40000", result.Source.ToString());
        Assert.Equal("192.0.2.2:8080", result.Destination.ToString());
        Assert.Null(MapReplayEtlOwners.DecodeNetwork(id, data.AsSpan(0, 12), DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void DecodeProcess_ParsesKnownVersionAndRejectsUnknownOrUnterminatedImage()
    {
        DateTimeOffset time = DateTimeOffset.UnixEpoch;
        byte[] data = new byte[80];
        BinaryPrimitives.WriteInt32LittleEndian(data, 42);
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(12), time.ToFileTime());
        data[48] = 1;
        data[49] = 1;
        Encoding.Unicode.GetBytes("App.exe\0").CopyTo(data, 60);
        var p = MapReplayEtlOwners.DecodeProcess(1, 4, data);
        Assert.NotNull(p);
        Assert.Equal(time.UtcTicks, p.Started);
        Assert.Equal("App.exe", p.Name);
        Assert.Null(MapReplayEtlOwners.DecodeProcess(1, 5, data));
        Assert.Null(MapReplayEtlOwners.DecodeProcess(1, 4, data.AsSpan(0, 64)));
    }

    [Fact]
    public void MatchOwners_DoesNotUseRetiredPidInTheGapBeforeReuse()
    {
        var now = DateTimeOffset.UnixEpoch;
        var traffic = new MapTraffic(now, 42, "UDP", new(IPAddress.Loopback, 9100),
            new(IPAddress.Loopback, 9200), true, 50);
        MapReplayEtlOwners.Lifetime[] process = [
            new(42, now.AddSeconds(-2).UtcTicks, null, "Old.exe", null),
            new(42, now.AddSeconds(-2).UtcTicks, now.UtcTicks, null, null),
            new(42, now.AddSeconds(2).UtcTicks, null, "New.exe", null)];
        var matched = MapReplayEtlOwners.MatchOwners([traffic with { Time = now.AddSeconds(-1) },
            traffic, traffic with { Time = now.AddSeconds(3) }], process, CancellationToken.None);
        Assert.Equal(new[] { "Old.exe", "New.exe" }, matched.Select(x => x.Name));
    }
}
