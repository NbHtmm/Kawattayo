using System.Buffers.Binary;
using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class MapReplayEtlOwnersPacketsTests
{
    private const ulong Start = MapReplayEtlOwners.NdisPacketAssembler.PacketStart;
    private const ulong End = MapReplayEtlOwners.NdisPacketAssembler.PacketEnd;
    private static readonly long Time = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).ToFileTime();

    // Ethernet / IPv4 / UDP 192.0.2.1:1234 → 192.0.2.2:5678、本文は "A"。
    private static readonly byte[] Frame = Convert.FromHexString(
        "000000000002" + "000000000001" + "0800" +
        "4500001D" + "00000000" + "40110000" + "C0000201" + "C0000202" +
        "04D2162E" + "00090000" + "41");

    [Fact]
    public void Assembler_EmitsSingleEventFrameWithEthernetLink()
    {
        var frames = new List<(long Time, uint Interface, ushort Link, byte[] Bytes)>();
        var assembler = new MapReplayEtlOwners.NdisPacketAssembler((time, index, link, frame) =>
            frames.Add((time, index, link, frame.ToArray())));

        assembler.Add(1, Start | End, Time, Event(7, Frame));

        var frame = Assert.Single(frames);
        Assert.Equal((Time, 7u, (ushort)1), (frame.Time, frame.Interface, frame.Link));
        Assert.Equal(Frame, frame.Bytes);
    }

    [Fact]
    public void Assembler_JoinsFragmentsPerContextWhenTwoFramesInterleave()
    {
        var frames = new List<(long Time, byte[] Bytes)>();
        var assembler = new MapReplayEtlOwners.NdisPacketAssembler((time, _, _, frame) => frames.Add((time, frame.ToArray())));
        byte[] other = [9, 8, 7, 6, 5, 4];

        assembler.Add(1, Start, Time, Event(7, Frame.AsSpan(0, 14)));
        assembler.Add(2, Start, Time + 1, Event(7, other.AsSpan(0, 2)));
        assembler.Add(1, 0, Time + 2, Event(7, Frame.AsSpan(14, 20)));
        assembler.Add(2, End, Time + 3, Event(7, other.AsSpan(2)));
        assembler.Add(1, End, Time + 4, Event(7, Frame.AsSpan(34)));

        Assert.Equal(2, frames.Count);
        Assert.Equal(Time + 1, frames[0].Time);
        Assert.Equal(other, frames[0].Bytes);
        // 時刻は先頭の断片のものを使う。
        Assert.Equal(Time, frames[1].Time);
        Assert.Equal(Frame, frames[1].Bytes);
    }

    [Fact]
    public void Assembler_DropsFragmentsWithoutStartAndMalformedEvents()
    {
        int count = 0;
        var assembler = new MapReplayEtlOwners.NdisPacketAssembler((_, _, _, _) => count++);
        byte[] oversized = Event(7, Frame);
        BinaryPrimitives.WriteUInt32LittleEndian(oversized.AsSpan(8), (uint)Frame.Length + 1);

        assembler.Add(1, 0, Time, Event(7, Frame));
        assembler.Add(1, End, Time, Event(7, Frame));
        assembler.Add(1, Start | End, Time, oversized);
        assembler.Add(1, Start | End, Time, new byte[11]);

        Assert.Equal(0, count);
    }

    [Fact]
    public void Assembler_DiscardsFrameThatExceedsLimitAndRecoversOnNextStart()
    {
        var frames = new List<byte[]>();
        var assembler = new MapReplayEtlOwners.NdisPacketAssembler((_, _, _, frame) => frames.Add(frame.ToArray()));
        byte[] half = new byte[MapReplayEtlOwners.NdisPacketAssembler.MaxFrameBytes / 2 + 1];

        assembler.Add(1, Start, Time, Event(7, half));
        assembler.Add(1, 0, Time, Event(7, half));
        assembler.Add(1, End, Time, Event(7, Frame));
        assembler.Add(1, Start | End, Time, Event(7, Frame));

        Assert.Equal(Frame, Assert.Single(frames));
    }

    [Theory]
    [InlineData(0UL, 1)]
    [InlineData(MapReplayEtlOwners.NdisPacketAssembler.WirelessWan, 101)]
    [InlineData(MapReplayEtlOwners.NdisPacketAssembler.Native80211, 105)]
    public void Assembler_SelectsLinkTypeFromMediaKeyword(ulong media, int expected)
    {
        int link = 0;
        var assembler = new MapReplayEtlOwners.NdisPacketAssembler((_, _, value, _) => link = value);

        assembler.Add(1, Start | End | media, Time, Event(7, Frame));

        Assert.Equal(expected, link);
    }

    [Fact]
    public void Writer_ProducesPcapngThatReplayReaderDecodesWithTimeAndEndpoints()
    {
        using var stream = new MemoryStream();
        var writer = new MapReplayEtlOwners.NdisPacketWriter(stream, limit: 2);

        writer.Write(Time, 7, 1, Frame);
        // 2つ目は別インターフェイスの生IP。3つ目は上限のため書かない。
        writer.Write(Time + 15, 9, 101, Frame.AsSpan(14));
        writer.Write(Time + 30, 9, 101, Frame.AsSpan(14));

        Assert.Equal(2, writer.Count);
        Assert.True(writer.Full);
        stream.Position = 0;
        var capture = MapReplayPcapReader.Read(stream, TestContext.Current.CancellationToken);
        Assert.Equal(2, capture.Packets.Length);
        Assert.All(capture.Packets, packet =>
        {
            Assert.Equal("UDP", packet.Protocol);
            Assert.Equal(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 1234), packet.Source);
            Assert.Equal(new IPEndPoint(IPAddress.Parse("192.0.2.2"), 5678), packet.Destination);
            Assert.Equal(new byte[] { 0x41 }, packet.CompleteMessagePayload);
        });
        Assert.Equal(DateTimeOffset.FromFileTime(Time).ToUniversalTime(), capture.Packets[0].Time);
        // 100ナノ秒単位の時刻は、マイクロ秒へ切り捨てて保存する。
        Assert.Equal(DateTimeOffset.FromFileTime(Time + 10).ToUniversalTime(), capture.Packets[1].Time);
    }

    [Fact]
    public void Writer_SkipsEmptyFramesAndTimesBeforeUnixEpoch()
    {
        using var stream = new MemoryStream();
        var writer = new MapReplayEtlOwners.NdisPacketWriter(stream, limit: 10);

        writer.Write(Time, 7, 1, []);
        writer.Write(0, 7, 1, Frame);

        Assert.Equal(0, writer.Count);
        Assert.Equal(28, stream.Length);
    }

    private static byte[] Event(uint interfaceIndex, ReadOnlySpan<byte> fragment)
    {
        byte[] data = new byte[12 + fragment.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(data, interfaceIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), interfaceIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), (uint)fragment.Length);
        fragment.CopyTo(data.AsSpan(12));
        return data;
    }
}
