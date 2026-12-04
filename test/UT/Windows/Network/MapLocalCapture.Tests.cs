using Xunit;

namespace ShareFileWatch;

public sealed class MapLocalCaptureTests
{
    [Fact]
    public void Npcap_LoopbackPcapPreservesEndpointsTimeAndPayload()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        byte[] frame = Convert.FromHexString("020000004500001D00000000401100007F0000017F0000019C401F900009000041");
        MapNpcapCapture.WriteHeader(writer, 0);
        MapNpcapCapture.WritePacket(writer, 1, 2, (uint)frame.Length, frame);
        stream.Position = 0;
        var packet = Assert.Single(MapReplayPcapReader.Read(stream, CancellationToken.None).Packets);
        Assert.Equal("UDP", packet.Protocol);
        Assert.Equal("127.0.0.1:40000", packet.Source?.ToString());
        Assert.Equal("127.0.0.1:8080", packet.Destination?.ToString());
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(1).AddTicks(20), packet.Time);
        Assert.Equal(new byte[] { 0x41 }, packet.PayloadPreview);
    }
}
