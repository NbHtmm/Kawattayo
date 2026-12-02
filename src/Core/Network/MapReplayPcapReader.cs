using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;

namespace ShareFileWatch;

internal sealed record MapReplayPacket(int Number, DateTimeOffset? Time, string Protocol,
    IPEndPoint? Source, IPEndPoint? Destination, uint OriginalLength, int CapturedLength,
    byte[] PayloadPreview, int CapturedPayloadLength)
{
    internal string? FullPayloadSha256 { get; init; }
    internal bool IsTransportPayloadComplete { get; init; }
    internal byte[]? CompleteMessagePayload { get; init; }
    internal string FlowKey => Source is null || Destination is null ? "" :
        string.CompareOrdinal(Source.ToString(), Destination.ToString()) <= 0
            ? $"{Protocol}|{Source}|{Destination}"
            : $"{Protocol}|{Destination}|{Source}";
}

internal sealed record MapReplayCapture(MapReplayPacket[] Packets, bool Limited);

/// @brief PCAPNGとlibpcapを読み取り専用で走査し、未解析フレームもコマ送りに残す。
internal static class MapReplayPcapReader
{
    private const uint Section = 0x0A0D0D0A;
    private const int MaxBlockBytes = 16 * 1024 * 1024;
    private const long MaxScanBytes = 1024L * 1024 * 1024;
    internal const int MaxPackets = 100_000;
    internal const int PreviewBytes = 512;
    private const int MessageBytes = 1200;

    private sealed record Interface(ushort Link, uint SnapLength, double TicksPerUnit, long OffsetSeconds);

    internal static MapReplayCapture Read(Stream stream, CancellationToken token, int maxPackets = MaxPackets)
    {
        token.ThrowIfCancellationRequested();
        long start = stream.Position;
        Span<byte> magic = stackalloc byte[4];
        ReadExact(stream, magic);
        uint kind = BinaryPrimitives.ReadUInt32LittleEndian(magic);
        if (kind is 0xa1b2c3d4 or 0xd4c3b2a1 or 0xa1b23c4d or 0x4d3cb2a1)
        {
            return ReadClassic(stream, token, maxPackets, kind is 0xa1b2c3d4 or 0xa1b23c4d,
                kind is 0xa1b23c4d or 0x4d3cb2a1);
        }
        stream.Position = start;
        return ReadNextGeneration(stream, token, maxPackets);
    }

    private static MapReplayCapture ReadClassic(Stream stream, CancellationToken token, int maxPackets, bool little, bool nanoseconds)
    {
        Span<byte> global = stackalloc byte[20];
        ReadExact(stream, global);
        uint snap = U32(global[12..], little);
        if (U16(global, little) != 2 || U16(global[2..], little) != 4 || snap == 0)
        {
            throw new InvalidDataException("未対応の PCAP ヘッダーです。");
        }
        // 上位ビットにはFCS関連の情報が入ることがあり、リンクタイプ本体は下位16ビット。
        ushort link = (ushort)(U32(global[16..], little) & 0xffff);
        Span<byte> header = stackalloc byte[16];
        var packets = new List<MapReplayPacket>();
        uint units = nanoseconds ? 1_000_000_000u : 1_000_000u;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int start = stream.ReadByte();
            if (start < 0) return new(packets.ToArray(), false);
            if (packets.Count >= maxPackets || stream.Position > MaxScanBytes) return new(packets.ToArray(), true);
            header[0] = (byte)start;
            ReadExact(stream, header[1..]);
            uint seconds = U32(header, little);
            uint fraction = U32(header[4..], little);
            uint captured = U32(header[8..], little);
            uint original = U32(header[12..], little);
            if (fraction >= units || captured > original || captured > snap || captured > MaxBlockBytes)
            {
                throw new InvalidDataException("PCAP パケットの長さまたは時刻が不正です。");
            }
            byte[] frame = new byte[captured];
            ReadExact(stream, frame);
            long ticks = (long)seconds * TimeSpan.TicksPerSecond + (nanoseconds ? fraction / 100L : fraction * 10L);
            packets.Add(Decode(packets.Count + 1, DateTimeOffset.UnixEpoch.AddTicks(ticks), original, link, frame));
        }
    }

    private static MapReplayCapture ReadNextGeneration(Stream stream, CancellationToken token, int maxPackets)
    {
        var packets = new List<MapReplayPacket>();
        var interfaces = new List<Interface>();
        byte[] header = new byte[12];
        bool haveSection = false;
        bool little = true;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (stream.Read(header, 0, 1) == 0)
            {
                if (!haveSection) throw new InvalidDataException("PCAPNG ファイルではありません。");
                return new(packets.ToArray(), false);
            }
            if (packets.Count == maxPackets || stream.Position > MaxScanBytes)
                return new(packets.ToArray(), true);

            ReadExact(stream, header.AsSpan(1, 7));
            uint kind = U32(header, little);
            bool section = kind == Section;
            if (section)
            {
                ReadExact(stream, header.AsSpan(8, 4));
                uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
                if (magic is not (0x1A2B3C4D or 0x4D3C2B1A))
                    throw new InvalidDataException("PCAPNG のバイト順マーカーが不正です。");
                little = magic == 0x1A2B3C4D;
            }
            else if (!haveSection)
                throw new InvalidDataException("先頭に PCAPNG セクションがありません。");

            uint size = U32(header.AsSpan(4), little);
            int consumed = section ? 12 : 8;
            if (size < consumed + 4 || size > MaxBlockBytes || size % 4 != 0)
                throw new InvalidDataException("PCAPNG ブロック長が不正です。");
            if (stream.Length - stream.Position < size - consumed)
                throw new InvalidDataException("PCAPNG ブロックが途中で切れています。");

            byte[] bytes = new byte[size - consumed];
            ReadExact(stream, bytes);
            if (U32(bytes.AsSpan(bytes.Length - 4), little) != size)
                throw new InvalidDataException("PCAPNG ブロック長が一致しません。");
            var body = bytes.AsSpan(0, bytes.Length - 4);
            if (section)
            {
                if (size < 28 || U16(body, little) != 1)
                    throw new InvalidDataException("PCAPNG セクションのバージョンに対応していません。");
                haveSection = true;
                interfaces.Clear();
            }
            else if (kind == 1)
            {
                if (interfaces.Count >= 4096) throw new InvalidDataException("インターフェイス数が上限を超えています。");
                interfaces.Add(ReadInterface(body, little));
            }
            else if (kind is 2 or 3 or 6)
                packets.Add(ReadPacket(body, little, kind, interfaces, packets.Count + 1));
        }
    }

    private static Interface ReadInterface(ReadOnlySpan<byte> body, bool little)
    {
        if (body.Length < 8) throw new InvalidDataException("PCAPNG インターフェイスが不正です。");
        double ticks = 10;
        long offset = 0;
        var options = body[8..];
        while (options.Length >= 4)
        {
            ushort kind = U16(options, little);
            ushort length = U16(options[2..], little);
            int padded = (length + 3) & ~3;
            if (kind == 0) break;
            if (options.Length - 4 < padded) throw new InvalidDataException("PCAPNG オプション長が不正です。");
            if (kind == 9 && length == 1)
            {
                byte resolution = options[4];
                ticks = TimeSpan.TicksPerSecond * Math.Pow((resolution & 128) == 0 ? 10 : 2, -(resolution & 127));
            }
            else if (kind == 14 && length == 8)
                offset = little ? BinaryPrimitives.ReadInt64LittleEndian(options[4..]) :
                    BinaryPrimitives.ReadInt64BigEndian(options[4..]);
            options = options[(4 + padded)..];
        }
        return new(U16(body, little), U32(body[4..], little), ticks, offset);
    }

    private static MapReplayPacket ReadPacket(ReadOnlySpan<byte> body, bool little, uint kind,
        List<Interface> interfaces, int number)
    {
        int head = kind == 3 ? 4 : 20;
        if (body.Length < head) throw new InvalidDataException("PCAPNG パケットが不正です。");
        uint id = kind switch { 3 => 0, 2 => U16(body, little), _ => U32(body, little) };
        if (id >= interfaces.Count) throw new InvalidDataException("パケットのインターフェイスが見つかりません。");
        var info = interfaces[(int)id];
        uint original = U32(body[(head - 4)..], little);
        uint captured = kind == 3 ? (info.SnapLength == 0 ? original : Math.Min(original, info.SnapLength)) : U32(body[12..], little);
        if (captured > body.Length - head || captured > original)
            throw new InvalidDataException("PCAPNG パケット長が不正です。");

        DateTimeOffset? time = null;
        if (kind != 3)
        {
            ulong stamp = ((ulong)U32(body[4..], little) << 32) | U32(body[8..], little);
            double ticks = stamp * info.TicksPerUnit + info.OffsetSeconds * (double)TimeSpan.TicksPerSecond;
            long lower = DateTimeOffset.MinValue.Ticks - DateTimeOffset.UnixEpoch.Ticks;
            long upper = DateTimeOffset.MaxValue.Ticks - DateTimeOffset.UnixEpoch.Ticks;
            if (ticks >= lower && ticks < upper)
                time = DateTimeOffset.UnixEpoch.AddTicks((long)ticks);
        }
        return Decode(number, time, original, info.Link, body.Slice(head, (int)captured));
    }

    private static MapReplayPacket Decode(int number, DateTimeOffset? time, uint original, ushort link, ReadOnlySpan<byte> frame)
    {
        int ipOffset = IpOffset(link, frame);
        if (ipOffset < 0 || !TryIp(frame[ipOffset..], out var source, out var destination, out int protocol, out var transport, out bool complete))
            return new(number, time, "未解析", null, null, original, frame.Length, Preview(frame), frame.Length);

        string name = protocol switch { 6 => "TCP", 17 => "UDP", 1 => "ICMP", 58 => "ICMPv6", _ => $"IP {protocol}" };
        int headerLength = 0;
        int sourcePort = 0;
        int destinationPort = 0;
        if (protocol == 6 && transport.Length >= 20)
            headerLength = (transport[12] >> 4) * 4;
        else if (protocol == 17 && transport.Length >= 8)
            headerLength = 8;
        if (protocol is 6 or 17)
        {
            if (headerLength < (protocol == 6 ? 20 : 8) || headerLength > transport.Length)
                return new(number, time, name, null, null, original, frame.Length, Preview(transport), transport.Length);

            sourcePort = BinaryPrimitives.ReadUInt16BigEndian(transport);
            destinationPort = BinaryPrimitives.ReadUInt16BigEndian(transport[2..]);
        }
        if (protocol == 17)
        {
            int udpLength = BinaryPrimitives.ReadUInt16BigEndian(transport[4..]);
            complete &= udpLength >= headerLength && udpLength <= transport.Length;
            if (udpLength >= headerLength && udpLength < transport.Length) transport = transport[..udpLength];
        }
        var payload = transport[headerLength..];
        byte[] preview = Preview(payload);
        byte[]? fullMessage = null;
        bool completePayload = complete && frame.Length == original && protocol is 6 or 17;
        if (completePayload && payload.Length is > 0 and <= MessageBytes)
        {
            fullMessage = payload.Length == preview.Length ? preview : payload.ToArray();
        }
        return new(number, time, name, new(source, sourcePort), new(destination, destinationPort), original,
            frame.Length, preview, payload.Length)
        {
            // 表示は最大512バイトのまま、別PC照合用の長いペイロードだけハッシュを保存する。
            CompleteMessagePayload = fullMessage,
            IsTransportPayloadComplete = completePayload,
            FullPayloadSha256 = completePayload && payload.Length > PreviewBytes
                ? Convert.ToHexString(SHA256.HashData(payload)) : null
        };
    }

    private static int IpOffset(ushort link, ReadOnlySpan<byte> frame)
    {
        if (link is 101 or 228 or 229) return frame.IsEmpty ? -1 : 0; // RAW、IPv4、IPv6
        if (link is 0 or 108) return frame.Length > 4 ? 4 : -1; // NULL、LOOP
        int etherTypeOffset = link switch { 1 => 12, 113 => 14, 276 => 0, _ => -1 };
        int start = link switch { 1 => 14, 113 => 16, 276 => 20, _ => -1 };
        if (start < 0 || frame.Length <= start) return -1;
        ushort etherType = BinaryPrimitives.ReadUInt16BigEndian(frame[etherTypeOffset..]);
        while (etherType is 0x8100 or 0x88a8 or 0x9100)
        {
            if (frame.Length <= start + 4) return -1;
            etherType = BinaryPrimitives.ReadUInt16BigEndian(frame[(start + 2)..]);
            start += 4;
        }
        return etherType is 0x0800 or 0x86dd ? start : -1;
    }

    private static bool TryIp(ReadOnlySpan<byte> ip, out IPAddress source, out IPAddress destination,
        out int protocol, out ReadOnlySpan<byte> transport, out bool complete)
    {
        source = destination = IPAddress.None;
        protocol = 0;
        transport = default;
        complete = false;
        if (ip.IsEmpty) return false;
        int version = ip[0] >> 4;
        if (version == 4 && ip.Length >= 20)
        {
            int start = (ip[0] & 15) * 4;
            int total = BinaryPrimitives.ReadUInt16BigEndian(ip[2..]);
            int end = Math.Min(ip.Length, total);
            int fragment = BinaryPrimitives.ReadUInt16BigEndian(ip[6..]);
            if (start < 20 || start > end || (fragment & 0x1fff) != 0) return false;
            source = new(ip.Slice(12, 4));
            destination = new(ip.Slice(16, 4));
            protocol = ip[9];
            transport = ip[start..end];
            complete = total <= ip.Length && (fragment & 0x2000) == 0;
            return true;
        }
        if (version != 6 || ip.Length < 40) return false;
        int offset = 40;
        int length = BinaryPrimitives.ReadUInt16BigEndian(ip[4..]);
        int limit = length == 0 ? ip.Length : Math.Min(ip.Length, offset + length);
        complete = length > 0 && offset + length <= ip.Length;
        protocol = ip[6];
        for (int count = 0; protocol is 0 or 43 or 44 or 51 or 60; count++)
        {
            if (count == 16 || limit - offset < 8) return false;
            if (protocol == 44)
            {
                int fragment = BinaryPrimitives.ReadUInt16BigEndian(ip[(offset + 2)..]);
                if ((fragment & 0xfff8) != 0) return false;
                complete &= (fragment & 1) == 0;
            }
            int extension = protocol switch { 44 => 8, 51 => (ip[offset + 1] + 2) * 4, _ => (ip[offset + 1] + 1) * 8 };
            protocol = ip[offset];
            offset += extension;
            if (offset > limit) return false;
        }
        source = new(ip.Slice(8, 16));
        destination = new(ip.Slice(24, 16));
        transport = ip[offset..limit];
        return true;
    }

    private static byte[] Preview(ReadOnlySpan<byte> b) => b[..Math.Min(b.Length, PreviewBytes)].ToArray();

    private static ushort U16(ReadOnlySpan<byte> b, bool le) =>
        le ? BinaryPrimitives.ReadUInt16LittleEndian(b) : BinaryPrimitives.ReadUInt16BigEndian(b);
    private static uint U32(ReadOnlySpan<byte> b, bool le) =>
        le ? BinaryPrimitives.ReadUInt32LittleEndian(b) : BinaryPrimitives.ReadUInt32BigEndian(b);

    private static void ReadExact(Stream stream, Span<byte> bytes)
    {
        try { stream.ReadExactly(bytes); }
        catch (EndOfStreamException e) { throw new InvalidDataException("パケット記録が途中で終わっています。", e); }
    }
}
