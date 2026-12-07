using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ShareFileWatch;

/// @brief netsh trace の ETL に入った NDIS のパケット断片を、外部ツールなしで再生用の PCAPNG にする。
internal static unsafe partial class MapReplayEtlOwners
{
    private const int NdisFragmentEvent = 1001;
    private const uint Cancelled = 1223; // 上限で読み取りを打ち切ったときの ProcessTrace の戻り値。
    private const long UnixEpochFileTime = 116_444_736_000_000_000;

    private sealed class NdisState(CancellationToken token, NdisPacketWriter writer)
    {
        internal readonly CancellationToken Token = token;
        internal readonly NdisPacketWriter Writer = writer;
        internal readonly NdisPacketAssembler Frames = new(writer.Write);
        internal Exception? Error;
        internal bool Stopped => Error is not null || Writer.Full || Token.IsCancellationRequested;
    }

    /// @brief ETL 原本は読み取るだけで変更しない。書き出したフレーム数を返す。
    internal static int WriteNdisPackets(string etl, string output, CancellationToken token)
    {
        using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024);
        var state = new NdisState(token, new(file, MapReplayPcapReader.MaxPackets + 1));
        uint status = ReadNative(etl, state, &ReadNdisRecord, &ContinueNdisBuffer);
        token.ThrowIfCancellationRequested();
        // コールバック内の失敗はネイティブ境界を越えさせず、ここで呼び出し元へ返す。
        if (state.Error is { } error)
        {
            throw new IOException("ETL のパケットを書き出せませんでした。", error);
        }
        // 読み込み上限に達して自分で打ち切った場合は、そこまでのフレームを結果とする。
        if (status != 0 && !(status == Cancelled && state.Writer.Full))
        {
            throw new Win32Exception((int)status);
        }
        file.Flush();
        return state.Writer.Count;
    }

    [UnmanagedCallersOnly]
    private static int ContinueNdisBuffer(nint buffer, uint size, nint info, nint context)
    {
        var state = (NdisState?)GCHandle.FromIntPtr(context).Target;
        return state is not null && !state.Stopped ? 1 : 0;
    }

    [UnmanagedCallersOnly]
    private static void ReadNdisRecord(NativeRecord* record)
    {
        if (record->Context == 0 || record->Data == 0 || record->Provider != Ndis || record->Id != NdisFragmentEvent)
        {
            return;
        }
        var state = (NdisState)GCHandle.FromIntPtr(record->Context).Target!;
        if (state.Stopped)
        {
            return;
        }
        try
        {
            // アイドル中の割り込み処理はどのCPUでもスレッド番号が0になるため、CPU番号と組にして区別する。
            ulong context = ((ulong)record->Processor << 32) | record->Thread;
            state.Frames.Add(context, record->Keywords, record->Time, new ReadOnlySpan<byte>((void*)record->Data, record->Length));
        }
        catch (Exception error)
        {
            state.Error = error; // 例外をネイティブ境界に伝えない。
        }
    }

    /// @brief 断片を記録した実行コンテキストごとにつなぎ、最後の断片で1フレームとして渡す。
    // キーワードとイベント本文の並びの出典: Microsoft etl2pcapng（MIT License）の main.c。
    internal sealed class NdisPacketAssembler(NdisPacketAssembler.Emit emit)
    {
        internal delegate void Emit(long fileTime, uint interfaceIndex, ushort link, ReadOnlySpan<byte> frame);

        internal const ulong WirelessWan = 0x200, Native80211 = 0x1_0000, PacketStart = 0x4000_0000, PacketEnd = 0x8000_0000;
        internal const int MaxFrameBytes = 262_144;
        private const int MaxOpenFrames = 1024;
        private readonly Dictionary<ulong, Partial> _open = [];

        private sealed class Partial(long time, uint interfaceIndex)
        {
            internal readonly long Time = time;
            internal readonly uint Interface = interfaceIndex;
            internal readonly MemoryStream Bytes = new();
        }

        internal void Add(ulong context, ulong keywords, long fileTime, ReadOnlySpan<byte> data)
        {
            // 本文は MiniportIfIndex・LowerIfIndex・FragmentSize の3つの32ビット値と断片が続く。
            if (data.Length < 12)
            {
                return;
            }
            uint interfaceIndex = BinaryPrimitives.ReadUInt32LittleEndian(data);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
            if (size > data.Length - 12)
            {
                return;
            }
            var fragment = data.Slice(12, (int)size);
            bool start = (keywords & PacketStart) != 0;
            bool end = (keywords & PacketEnd) != 0;
            ushort link = (keywords & Native80211) != 0 ? (ushort)105 : (keywords & WirelessWan) != 0 ? (ushort)101 : (ushort)1;
            // 1イベントに収まったフレームは、写しを作らずにそのまま渡す。
            if (start && end)
            {
                _open.Remove(context);
                emit(fileTime, interfaceIndex, link, fragment);
                return;
            }
            if (start)
            {
                // 終わりの断片が欠けたフレームを溜め続けない。
                if (_open.Count >= MaxOpenFrames)
                {
                    _open.Clear();
                }
                _open[context] = new(fileTime, interfaceIndex);
            }
            // 先頭の断片を記録できなかったフレームは、途中からは組み立てない。
            if (!_open.TryGetValue(context, out var partial))
            {
                return;
            }
            // 上限を超えるものはフレームとして扱わず、続きの断片も捨てる。
            if (partial.Bytes.Length + fragment.Length > MaxFrameBytes)
            {
                _open.Remove(context);
                return;
            }
            partial.Bytes.Write(fragment);
            if (end)
            {
                _open.Remove(context);
                emit(partial.Time, partial.Interface, link, partial.Bytes.GetBuffer().AsSpan(0, (int)partial.Bytes.Length));
            }
        }
    }

    /// @brief インターフェイスとリンク形式の組ごとに定義を書き、時刻はマイクロ秒で保存する。
    internal sealed class NdisPacketWriter
    {
        private readonly Stream _output;
        private readonly int _limit;
        private readonly Dictionary<(uint Interface, ushort Link), uint> _interfaces = [];

        internal int Count { get; private set; }
        internal bool Full => Count >= _limit;

        internal NdisPacketWriter(Stream output, int limit)
        {
            _output = output;
            _limit = limit;
            Span<byte> section = stackalloc byte[28];
            BinaryPrimitives.WriteUInt32LittleEndian(section, 0x0A0D0D0A);
            BinaryPrimitives.WriteUInt32LittleEndian(section[4..], 28);
            BinaryPrimitives.WriteUInt32LittleEndian(section[8..], 0x1A2B3C4D);
            BinaryPrimitives.WriteUInt16LittleEndian(section[12..], 1);
            BinaryPrimitives.WriteInt64LittleEndian(section[16..], -1);
            BinaryPrimitives.WriteUInt32LittleEndian(section[24..], 28);
            _output.Write(section);
        }

        internal void Write(long fileTime, uint interfaceIndex, ushort link, ReadOnlySpan<byte> frame)
        {
            if (Full || frame.IsEmpty || fileTime < UnixEpochFileTime)
            {
                return;
            }
            if (!_interfaces.TryGetValue((interfaceIndex, link), out uint id))
            {
                id = (uint)_interfaces.Count;
                _interfaces.Add((interfaceIndex, link), id);
                Span<byte> description = stackalloc byte[20];
                BinaryPrimitives.WriteUInt32LittleEndian(description, 1);
                BinaryPrimitives.WriteUInt32LittleEndian(description[4..], 20);
                BinaryPrimitives.WriteUInt16LittleEndian(description[8..], link);
                BinaryPrimitives.WriteUInt32LittleEndian(description[12..], NdisPacketAssembler.MaxFrameBytes);
                BinaryPrimitives.WriteUInt32LittleEndian(description[16..], 20);
                _output.Write(description);
            }
            int padding = (4 - frame.Length % 4) % 4;
            uint total = (uint)(32 + frame.Length + padding);
            ulong micros = (ulong)(fileTime - UnixEpochFileTime) / 10;
            Span<byte> header = stackalloc byte[28];
            BinaryPrimitives.WriteUInt32LittleEndian(header, 6);
            BinaryPrimitives.WriteUInt32LittleEndian(header[4..], total);
            BinaryPrimitives.WriteUInt32LittleEndian(header[8..], id);
            BinaryPrimitives.WriteUInt32LittleEndian(header[12..], (uint)(micros >> 32));
            BinaryPrimitives.WriteUInt32LittleEndian(header[16..], (uint)micros);
            BinaryPrimitives.WriteUInt32LittleEndian(header[20..], (uint)frame.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(header[24..], (uint)frame.Length);
            _output.Write(header);
            _output.Write(frame);
            Span<byte> tail = stackalloc byte[8];
            tail.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(tail[padding..], total);
            _output.Write(tail[..(padding + 4)]);
            Count++;
        }
    }
}
