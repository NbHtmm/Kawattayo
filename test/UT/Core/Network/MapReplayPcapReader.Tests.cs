using System.Buffers.Binary;
using Xunit;

namespace ShareFileWatch;

public sealed class MapReplayPcapReaderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Read_DecodesEthernetUdpAndPreservesUnparsedPackets(bool little)
    {
        using var stream = MakeCapture(little, (1_000_000, Udp()), (2_000_000, new byte[32]));
        var capture = MapReplayPcapReader.Read(stream, CancellationToken.None);
        Assert.False(capture.Limited);
        Assert.Equal(2, capture.Packets.Length);
        var udp = capture.Packets[0];
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(1), udp.Time);
        Assert.Equal("UDP", udp.Protocol);
        Assert.Equal("192.0.2.1:40100", udp.Source!.ToString());
        Assert.Equal("198.51.100.2:8080", udp.Destination!.ToString());
        Assert.Equal(new byte[] { 0x4F, 0x4B }, udp.PayloadPreview);
        Assert.Equal(2, capture.Packets[1].Number);
        Assert.Equal("未解析", capture.Packets[1].Protocol);
        Assert.Null(capture.Packets[1].Source);
    }

    [Fact]
    public void Read_AppliesPacketLimitAndRejectsPartialBlocks()
    {
        using var stream = MakeCapture(true, (0, Udp()), (1, Udp()));
        var capture = MapReplayPcapReader.Read(stream, CancellationToken.None, 1);
        Assert.True(capture.Limited);
        Assert.Single(capture.Packets);

        using var truncated = new MemoryStream(stream.ToArray()[..^1]);
        Assert.Throws<InvalidDataException>(() => MapReplayPcapReader.Read(truncated, CancellationToken.None));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => MapReplayPcapReader.Read(stream, cancelled.Token));
    }

    [Fact]
    public void Read_SupportsIpv6AndDropsTrailingEthernetPadding()
    {
        byte[] frame = new byte[14 + 40 + 8 + 10];
        frame[12] = 0x86;
        frame[13] = 0xdd;
        frame[14] = 0x60;
        frame[19] = 10;
        frame[20] = 17;
        frame[22] = 0x20;
        frame[38] = 0x20;
        frame[53] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(54), 1000);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(56), 2000);
        frame[59] = 10;
        frame[62] = 41;
        frame[63] = 42;
        using var stream = MakeCapture(true, (0, frame));
        var p = Assert.Single(MapReplayPcapReader.Read(stream, CancellationToken.None).Packets);
        Assert.Equal("[2000::]:1000", p.Source!.ToString());
        Assert.Equal("[2000::1]:2000", p.Destination!.ToString());
        Assert.Equal(new byte[] { 41, 42 }, p.PayloadPreview);
    }

    [Fact]
    public void Load_OrdersSplitFilesAndDoesNotAttributeAmbiguousOrDistantOwner()
    {
        var folder = Directory.CreateTempSubdirectory("kw-map-replay-test-");
        try
        {
            using var earlier = MakeCapture(true, (2_000_000, Udp()), (10_000_000, Udp()));
            using var later = MakeCapture(true, (8_000_000, Udp()));
            File.WriteAllBytes(Path.Combine(folder.FullName, "002.pcapng"), earlier.ToArray());
            File.WriteAllBytes(Path.Combine(folder.FullName, "001.pcapng"), later.ToArray());
            long epoch = DateTimeOffset.UnixEpoch.Ticks;
            var owner = new MapReplayOwnerEvent(epoch + 2 * TimeSpan.TicksPerSecond, "UDP",
                "192.0.2.1", 40100, "198.51.100.2", 8080, true, 42, epoch - 1, "Example.exe", @"C:\Demo\Example.exe");
            var reuse1 = owner with { UtcTicks = epoch + 10 * TimeSpan.TicksPerSecond };
            var reuse2 = reuse1 with { Pid = 43, Name = "Other.exe" };
            string Event(MapReplayOwnerEvent ev) =>
                $"{{\"UtcTicks\":{ev.UtcTicks},\"Protocol\":\"UDP\",\"SourceAddress\":\"192.0.2.1\",\"SourcePort\":40100," +
                $"\"DestinationAddress\":\"198.51.100.2\",\"DestinationPort\":8080,\"Send\":true,\"Pid\":{ev.Pid}," +
                $"\"ProcessStarted\":{ev.ProcessStarted},\"Name\":\"{ev.Name}\",\"Path\":\"C:\\\\Demo\\\\Example.exe\"}}";
            File.WriteAllLines(Path.Combine(folder.FullName, "packet-owners.jsonl"), [Event(owner), Event(reuse1), Event(reuse2)]);

            var recording = MapReplaySession.Load(MapReplaySession.ExpandPath(folder.FullName), CancellationToken.None);
            Assert.False(recording.Limited);
            Assert.False(recording.OwnershipWarning);
            Assert.Equal(new[] { "002.pcapng", "001.pcapng", "002.pcapng" }, recording.Rows.Select(row => row.File));
            Assert.Equal(42, recording.Rows[0].SourceOwner!.Pid);
            Assert.Null(recording.Rows[0].DestinationOwner);
            Assert.Null(recording.Rows[1].SourceOwner);
            Assert.Null(recording.Rows[2].SourceOwner);
            Assert.True(recording.Rows[0].Matches(new("Demo", [@"c:\demo\example.exe"], [])));
            Assert.True(recording.Rows[0].Matches(new("Remote", [], ["remote:198.51.100.2"])));

            var path = Path.Combine(folder.FullName, "002.pcapng");
            File.WriteAllText(path + ".owners.jsonl", "{broken");
            var malformed = MapReplaySession.Load([path], CancellationToken.None);
            Assert.True(malformed.OwnershipWarning);
            Assert.All(malformed.Rows, row => Assert.Null(row.SourceOwner));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static MemoryStream MakeCapture(bool little, params (ulong Time, byte[] Frame)[] packets)
    {
        var stream = new MemoryStream();
        WriteU32(stream, 0x0A0D0D0A, little);
        WriteU32(stream, 28, little);
        WriteU32(stream, 0x1A2B3C4D, little);
        WriteU32(stream, little ? 1u : 0x00010000u, little);
        WriteU32(stream, uint.MaxValue, little);
        WriteU32(stream, uint.MaxValue, little);
        WriteU32(stream, 28, little);

        WriteU32(stream, 1, little);
        WriteU32(stream, 20, little);
        WriteU32(stream, little ? 1u : 0x00010000u, little);
        WriteU32(stream, 65535, little);
        WriteU32(stream, 20, little);
        foreach (var p in packets)
        {
            int padding = (4 - p.Frame.Length % 4) % 4;
            uint block = (uint)(32 + p.Frame.Length + padding);
            WriteU32(stream, 6, little);
            WriteU32(stream, block, little);
            WriteU32(stream, 0, little);
            WriteU32(stream, (uint)(p.Time >> 32), little);
            WriteU32(stream, (uint)p.Time, little);
            WriteU32(stream, (uint)p.Frame.Length, little);
            WriteU32(stream, (uint)p.Frame.Length, little);
            stream.Write(p.Frame);
            stream.Write(new byte[padding]);
            WriteU32(stream, block, little);
        }
        stream.Position = 0;
        return stream;
    }

    private static void WriteU32(Stream target, uint value, bool little)
    {
        Span<byte> b = stackalloc byte[4];
        if (little) BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        else BinaryPrimitives.WriteUInt32BigEndian(b, value);
        target.Write(b);
    }

    private static byte[] Udp()
    {
        byte[] frame = new byte[44];
        frame[12] = 8;
        frame[14] = 0x45;
        frame[17] = 30;
        frame[23] = 17;
        new byte[] { 192, 0, 2, 1, 198, 51, 100, 2 }.CopyTo(frame, 26);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(34), 40100);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(36), 8080);
        frame[39] = 10;
        frame[42] = 0x4F;
        frame[43] = 0x4B;
        return frame;
    }
}
