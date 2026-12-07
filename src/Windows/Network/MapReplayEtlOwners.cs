using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace ShareFileWatch;

/// @brief 保存済みETLの既知イベントだけを読み、PIDの生存期間を考慮して照合情報を作る。
internal static unsafe partial class MapReplayEtlOwners
{
    private const int MaxEvents = 250_000;
    private const long MaxEtlSize = 512L * 1024 * 1024;
    private static readonly Guid Network = new("7dd42a49-5329-4832-8dfd-43d979153a88");
    private static readonly Guid Process = new("22fb2cd6-0e7b-422b-a0c7-2fad1fd0e716");

    private static readonly Guid Pktmon = new("4d4f80d9-c8bd-4d73-bb5b-19c90402c5ac");
    private static readonly Guid Ndis = new("2ed6006e-4729-4609-b423-3ee7bcd678ef");
    private static readonly Guid Wan = new("d84521f7-2235-4237-a7c0-14e3a9676286");
    private static readonly Guid WfpTransportProvider = new("c22d1b14-c242-49de-9f17-1d76b8b9c458");

    [Flags]
    internal enum PacketKind { None = 0, Pktmon = 1, Ndis = 2 }

    internal sealed record Inspection(PacketKind Packets, MapTraffic[] Traffic, Lifetime[] Processes, bool Warning,
        bool HasWfpTransport = false);

    internal sealed record Lifetime(int Pid, long Started, long? Exited, string? Name, string? Path);

    private sealed class ReadState(CancellationToken token)
    {
        internal readonly CancellationToken Token = token;
        internal readonly List<MapTraffic> Traffic = [];
        internal readonly List<Lifetime> Processes = [];
        internal PacketKind Packets;
        internal bool HasWfpTransport;
        internal bool Limited;
        internal bool Malformed;
    }

    internal static Inspection Inspect(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length > MaxEtlSize)
        {
            throw new InvalidDataException("ETL が読み込み上限を超えました。");
        }
        var state = new ReadState(token);
        uint status = ReadNative(path, state, &ReadRecord, &ContinueBuffer);
        token.ThrowIfCancellationRequested();
        if (status != 0)
        {
            throw new Win32Exception((int)status);
        }
        return new(state.Packets, state.Traffic.ToArray(), state.Processes.ToArray(), state.Malformed || state.Limited,
            state.HasWfpTransport);
    }

    /// @brief Transportイベントを識別するだけ。本文の形式が未検証なのでパケットには変換しない。
    // イベント識別子の出典: Wireshark packet-messageanalyzer.c の ETW WFP Capture。
    internal static bool IsWfpTransport(Guid provider, int id) =>
        provider == WfpTransportProvider && id is 60011 or 60012 or 60021 or 60022;

    internal static PacketKind ClassifyPacket(Guid provider, int id)
    {
        // Pktmon の構成・統計イベントだけでは、パケット付き ETL と見なさない。
        if (provider == Pktmon && id is 160 or 170 or 200 or 210 or 220 or 230 or 240)
        {
            return PacketKind.Pktmon;
        }
        // NDIS と WAN のパケット断片。イベント番号の意味はプロバイダーごとに異なる。
        return (provider == Ndis || provider == Wan) && id == 1001 ? PacketKind.Ndis : PacketKind.None;
    }

    /// @brief ETL を先頭から読み、各イベントを record へ渡す。読み取りの終了コードを返す。
    private static uint ReadNative(string path, object state, delegate* unmanaged<NativeRecord*, void> record,
        delegate* unmanaged<nint, uint, nint, nint, int> buffer)
    {
        var context = GCHandle.Alloc(state);
        try
        {
            var options = new NativeOptions { Record = record, Context = GCHandle.ToIntPtr(context),
                Buffer = buffer, BufferContext = GCHandle.ToIntPtr(context) };
            ulong handle = OpenTraceFromFile(path, &options, 0);
            if (handle == ulong.MaxValue)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            try
            {
                return ProcessTrace(&handle, 1, 0, 0);
            }
            finally { _ = CloseTrace(handle); }
        }
        finally { context.Free(); }
    }

    [UnmanagedCallersOnly]
    private static int ContinueBuffer(nint buffer, uint size, nint info, nint context)
    {
        var state = (ReadState?)GCHandle.FromIntPtr(context).Target;
        return state is not null && !state.Token.IsCancellationRequested ? 1 : 0;
    }

    [UnmanagedCallersOnly]
    private static void ReadRecord(NativeRecord* record)
    {
        if (record->Context == 0 || record->Data == 0)
        {
            return;
        }
        var state = (ReadState)GCHandle.FromIntPtr(record->Context).Target!;
        state.Packets |= ClassifyPacket(record->Provider, record->Id);
        state.HasWfpTransport |= IsWfpTransport(record->Provider, record->Id);
        if (state.Token.IsCancellationRequested || state.Limited)
        {
            return;
        }
        try
        {
            var data = new ReadOnlySpan<byte>((void*)record->Data, record->Length);
            if (record->Provider == Network && record->Version == 0)
            {
                var value = DecodeNetwork(record->Id, data, DateTimeOffset.FromFileTime(record->Time).ToUniversalTime());
                if (value is not null && value.Pid > 0) state.Traffic.Add(value);
            }
            else if (record->Provider == Process && record->Id is 1 or 2)
            {
                var value = DecodeProcess(record->Id, record->Version, data);
                if (value is not null) state.Processes.Add(value);
                else state.Malformed = true;
            }
            state.Limited = state.Traffic.Count + state.Processes.Count >= MaxEvents;
        }
        catch (Exception)
        {
            state.Malformed = true; // 例外をネイティブ境界に伝えない。
        }
    }

    internal static MapTraffic? DecodeNetwork(int id, ReadOnlySpan<byte> bytes, DateTimeOffset time)
    {
        // Manifest版はIPv6とUDPでイベントIDが異なる。本文先頭のPIDのみを使う。
        return id switch
        {
            10 => WindowsTrafficEvents.Decode(bytes, "TCP", 10, time),
            11 => WindowsTrafficEvents.Decode(bytes, "TCP", 11, time),
            26 => WindowsTrafficEvents.Decode(bytes, "TCP", 26, time),
            27 => WindowsTrafficEvents.Decode(bytes, "TCP", 27, time),
            42 => WindowsTrafficEvents.Decode(bytes, "UDP", 10, time),
            43 => WindowsTrafficEvents.Decode(bytes, "UDP", 11, time),
            58 => WindowsTrafficEvents.Decode(bytes, "UDP", 26, time),
            59 => WindowsTrafficEvents.Decode(bytes, "UDP", 27, time),
            _ => null
        };
    }

    internal static Lifetime? DecodeProcess(int id, byte version, ReadOnlySpan<byte> bytes)
    {
        int dateOffset = (id == 1 && version is 3 or 4) || (id == 2 && version == 2) ? 12 : 4;
        if (version > (id == 1 ? 4 : 2) || bytes.Length < dateOffset + (id == 2 ? 16 : 8))
        {
            return null;
        }
        int pid = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        long start = FileTimeTicks(bytes[dateOffset..]);
        if (pid <= 0 || start <= 0)
        {
            return null;
        }
        if (id == 2)
        {
            long end = FileTimeTicks(bytes[(dateOffset + 8)..]);
            return end >= start ? new(pid, start, end, null, null) : null;
        }
        int offset = version == 0 ? 20 : 24;
        if (version is 3 or 4)
        {
            if (bytes.Length < 56 || bytes[48] != 1 || bytes[49] > 15) return null;
            offset = 56 + 4 * bytes[49]; // SIDの可変長を越えた位置がImageName。
        }
        for (int i = offset; i + 1 < bytes.Length && i - offset <= 4096; i += 2)
        {
            if (bytes[i] != 0 || bytes[i + 1] != 0) continue;
            string image = Encoding.Unicode.GetString(bytes[offset..i]);
            if (image.Length == 0) return null;
            return new(pid, start, null, Path.GetFileName(image), image.Contains(':') ? image : null);
        }
        return null;
    }

    private static long FileTimeTicks(ReadOnlySpan<byte> value)
    {
        long raw = BinaryPrimitives.ReadInt64LittleEndian(value);
        try { return raw > 0 ? DateTimeOffset.FromFileTime(raw).UtcTicks : 0; }
        catch (ArgumentOutOfRangeException) { return 0; }
    }

    internal static Lifetime[] ReadSnapshot(string path)
    {
        if (!File.Exists(path)) return [];
        using var file = File.OpenRead(path);
        if (file.Length > 8 * 1024 * 1024) throw new InvalidDataException("起動済みプロセス一覧が大きすぎます。");
        // Windows PowerShell 5.1のUTF-8 BOMをStreamReaderで取り除く。
        using var reader = new StreamReader(file);
        using var json = JsonDocument.Parse(reader.ReadToEnd(), new JsonDocumentOptions { MaxDepth = 4 });
        if (json.RootElement.ValueKind != JsonValueKind.Array) return [];
        var result = new List<Lifetime>();
        foreach (var item in json.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("pid", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out int pid) || pid <= 0 ||
                !item.TryGetProperty("exe", out var name) || name.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("startedUtc", out var time) || time.ValueKind != JsonValueKind.String ||
                !time.TryGetDateTimeOffset(out var started) || name.GetString() is not { Length: > 0 and <= 1024 } exe) continue;
            result.Add(new(pid, started.UtcTicks, null, exe, null));
        }
        return result.ToArray();
    }

    internal static MapReplayOwnerEvent[] MatchOwners(IEnumerable<MapTraffic> traffic, IEnumerable<Lifetime> processes,
        CancellationToken token)
    {
        var index = processes.GroupBy(item => item.Pid).ToDictionary(group => group.Key,
            group => group.GroupBy(item => item.Started).Select(MergeLifetime)
                .OrderBy(item => item.Started).ToArray());
        var result = new List<MapReplayOwnerEvent>();
        foreach (var item in traffic)
        {
            token.ThrowIfCancellationRequested();
            if (!index.TryGetValue(item.Pid, out var candidates)) continue;
            long ticks = item.Time.UtcTicks;
            int lo = 0, hi = candidates.Length;
            while (lo < hi)
            {
                int middle = lo + (hi - lo) / 2;
                if (candidates[middle].Started <= ticks) lo = middle + 1;
                else hi = middle;
            }
            if (lo == 0 || candidates[lo - 1] is not { Name: { } name } owner || owner.Exited <= ticks) continue;
            result.Add(new(ticks, item.Protocol, item.Source.Address.ToString(), item.Source.Port,
                item.Destination.Address.ToString(), item.Destination.Port, item.Send, item.Pid, owner.Started, name, owner.Path));
        }
        return result.ToArray();
    }

    private static Lifetime MergeLifetime(IGrouping<long, Lifetime> items)
    {
        var best = items.FirstOrDefault(item => item.Path is not null) ??
            items.FirstOrDefault(item => item.Name is not null) ?? items.First();
        if (items.Where(item => item.Name is not null).Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
        {
            best = best with { Name = null, Path = null };
        }
        return best with { Exited = items.Min(item => item.Exited) };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeOptions
    {
        internal uint Mode;
        internal delegate* unmanaged<NativeRecord*, void> Record;
        internal nint Context;
        internal delegate* unmanaged<nint, uint, nint, nint, int> Buffer;
        internal nint BufferContext;
    }

    [StructLayout(LayoutKind.Explicit, Size = 112)]
    private struct NativeRecord
    {
        [FieldOffset(8)] internal uint Thread;
        [FieldOffset(16)] internal long Time;
        [FieldOffset(24)] internal Guid Provider;
        [FieldOffset(40)] internal ushort Id;
        [FieldOffset(42)] internal byte Version;
        [FieldOffset(48)] internal ulong Keywords;
        [FieldOffset(80)] internal ushort Processor;
        [FieldOffset(86)] internal ushort Length;
        [FieldOffset(96)] internal nint Data;
        [FieldOffset(104)] internal nint Context;
    }

    [LibraryImport("sechost.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial ulong OpenTraceFromFile(string path, NativeOptions* options, nint header);
    [LibraryImport("advapi32.dll")]
    private static partial uint ProcessTrace(ulong* handles, uint count, nint start, nint end);
    [LibraryImport("advapi32.dll")]
    private static partial uint CloseTrace(ulong handle);
}
