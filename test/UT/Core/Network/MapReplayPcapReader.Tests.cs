using System.Buffers.Binary;
using Xunit;

namespace ShareFileWatch;

public sealed class MapReplayPcapReaderTests
{
    [Fact]
    public void Load_PrefersRecordedOwnersEvenIfLegacySidecarIsUnreadable()
    {
        var root = Directory.CreateTempSubdirectory("kw-packet-priority-");
        try
        {
            using var record = MakeCapture(true, (0, Udp()));
            string path = Path.Combine(root.FullName, "new-first.pcapng");
            File.WriteAllBytes(path, record.ToArray());
            File.WriteAllText(path + ".owners.jsonl", "{invalid");
            long now = DateTimeOffset.UnixEpoch.UtcTicks;
            MapReplayOwnerEvent ev = new(now, "UDP", "192.0.2.1", 40100, "198.51.100.2", 8080,
                true, 42, now - 1, "Owner.exe", null);
            var replay = MapReplaySession.LoadInputs([new(path, Events: [ev])], TestContext.Current.CancellationToken);
            Assert.Equal("Owner.exe", Assert.Single(replay.Rows).SourceOwner?.Name);
            Assert.False(replay.OwnershipWarning);
        }
        finally { root.Delete(recursive: true); }
    }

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
    public void Read_OnlyOffersCompletePayloadForDecoding()
    {
        byte[] fragmented = Udp();
        fragmented[20] = 0x20;
        byte[] truncated = Udp();
        truncated[39] += 1; // UDP長が実際の記録より長い。
        using var stream = MakeCapture(true, (0, Udp()), (1, fragmented), (2, truncated));
        var packets = MapReplayPcapReader.Read(stream, TestContext.Current.CancellationToken).Packets;
        Assert.Equal(new byte[] { 0x4F, 0x4B }, packets[0].CompleteMessagePayload);
        Assert.Null(packets[1].CompleteMessagePayload);
        Assert.Null(packets[2].CompleteMessagePayload);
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

    [Fact]
    public void LoadInputs_SeparatesTheSameLoopbackAddressAndPidAcrossMachines()
    {
        using var stream = MakeCapture(true, (2_000_000, Udp()));
        var root = Directory.CreateTempSubdirectory("kw-map-multiple-test-");
        try
        {
            string a = Path.Combine(root.FullName, "A.pcapng");
            string b = Path.Combine(root.FullName, "B.pcapng");
            byte[] packet = stream.ToArray();
            int frame = packet.AsSpan().IndexOf(Udp());
            new byte[] { 127, 0, 0, 1, 127, 0, 0, 1 }.CopyTo(packet, frame + 26);
            File.WriteAllBytes(a, packet);
            File.WriteAllBytes(b, packet);
            long ticks = DateTimeOffset.UnixEpoch.AddSeconds(2).UtcTicks;
            var owner = new MapReplayOwnerEvent(ticks, "UDP", "127.0.0.1", 40100,
                "127.0.0.1", 8080, true, 42, ticks - 10, "Example.exe", null);
            var recording = MapReplaySession.LoadInputs(
                [new(a, Machine: "1", MachineLabel: "PC A", Events: [owner]),
                 new(b, Machine: "2", MachineLabel: "PC B", Events: [owner])], CancellationToken.None);
            Assert.Equal(2, recording.Rows.Length);
            Assert.NotEqual(recording.Rows[0].SourceKey, recording.Rows[1].SourceKey);
            Assert.NotEqual(recording.Rows[0].DestinationKey, recording.Rows[1].DestinationKey);
            Assert.NotEqual(recording.Rows[0].FlowKey, recording.Rows[1].FlowKey);
            Assert.StartsWith("PC A", recording.Rows[0].SourceLabel);
            Assert.StartsWith("PC B", recording.Rows[1].SourceLabel);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, false, 1)]
    [InlineData(true, true, 113)]
    [InlineData(false, true, 276)]
    public void Read_ClassicPcapSupportsTcpdumpLinkTypes(bool little, bool nano, int link)
    {
        byte[] ethernet = Udp();
        byte[] frame = ethernet;
        if (link != 1)
        {
            int headerSize = link == 113 ? 16 : 20;
            frame = new byte[headerSize + ethernet.Length - 14];
            int protocol = link == 113 ? 14 : 0;
            frame[protocol] = 0x08;
            ethernet.AsSpan(14).CopyTo(frame.AsSpan(headerSize));
        }
        using var stream = new MemoryStream();
        WriteU32(stream, nano ? 0xa1b23c4dU : 0xa1b2c3d4U, little);
        WriteU32(stream, little ? 0x00040002U : 0x00020004U, little);
        WriteU32(stream, 0, little);
        WriteU32(stream, 0, little);
        WriteU32(stream, 65535, little);
        WriteU32(stream, (uint)link, little);
        WriteU32(stream, 1, little);
        WriteU32(stream, nano ? 123400000U : 123400U, little);
        WriteU32(stream, (uint)frame.Length, little);
        WriteU32(stream, (uint)frame.Length, little);
        stream.Write(frame);
        stream.Position = 0;

        var packet = Assert.Single(MapReplayPcapReader.Read(stream, CancellationToken.None).Packets);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddTicks(11_234_000), packet.Time);
        Assert.Equal("192.0.2.1:40100", packet.Source?.ToString());
        Assert.Equal("198.51.100.2:8080", packet.Destination?.ToString());
        Assert.Equal(new byte[] { 0x4f, 0x4b }, packet.PayloadPreview);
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
