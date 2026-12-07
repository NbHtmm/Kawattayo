using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;

namespace ShareFileWatch;

/// @brief 手動操作または利用者が保存した設定に従い専用ETWセッションを起動し、登録PIDの送受信メタデータだけをメモリに保持する。
internal sealed unsafe partial class WindowsTrafficEvents : IDisposable
{
    private static readonly Guid Tcp = new("9a280ac0-c8e0-11d1-84e2-00c04fb998a2");
    private static readonly Guid Udp = new("bf3a50c5-a9c9-4988-a005-2df0b7c80f80");
    private readonly string _name = "KawattayoMap-" + Guid.NewGuid().ToString("N");
    private HashSet<int> _scope;
    private readonly bool _captureAll;
    // 同じ流れのイベントは画面が受け取るまで1件にまとめ、パケット数ではなく流れの数で上限をかける。
    private readonly TrafficBatch _events = new(TrafficBatch.MaxFlows);
    private ulong _session;
    private ulong _consumer = ulong.MaxValue;
    private long _dropped;
    private long _received;
    private readonly GCHandle _context;
    private readonly Task _worker;

    internal long Dropped => Interlocked.Read(ref _dropped);
    internal Task Completion => _worker;

    internal WindowsTrafficEvents(IEnumerable<int> pids, bool allowEmptyScope = false, bool captureAll = false)
    {
        _captureAll = captureAll;
        _scope = pids.Where(p => p > 0).ToHashSet();
        if (_scope.Count == 0 && !allowEmptyScope && !captureAll)
        {
            throw new ArgumentException("観測するプロセスを選択してください。");
        }
        _context = GCHandle.Alloc(this);
        try
        {
            Span<byte> storage = stackalloc byte[1024];
            storage.Clear();
            fixed (byte* address = storage)
            {
                var properties = Properties(address, storage.Length, true);
                var status = StartTrace(out _session, _name, properties);
                if (status != 0)
                {
                    _session = 0;
                    throw new Win32Exception((int)status);
                }
                var options = new NativeOptions { Event = &Receive, Context = GCHandle.ToIntPtr(_context) };
                _consumer = OpenTrace(_name, &options, 0);
                if (_consumer == ulong.MaxValue)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
            }
            _worker = Task.Factory.StartNew(Consume, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch
        {
            StopNative();
            _context.Free();
            throw;
        }
    }

    /// @brief コールバックが参照する集合を変更せず、対象の一覧を一括で差し替える。
    internal void UpdateScope(IEnumerable<int> pids) =>
        Volatile.Write(ref _scope, pids.Where(p => p > 0).ToHashSet());

    internal MapTraffic[] Drain()
    {
        lock (_events)
        {
            return _events.Drain();
        }
    }

    public void Dispose()
    {
        // ワーカーがコールバックを抜ける前に、関連付けたGCHandleを解放しない。
        if (_session == 0)
        {
            return;
        }
        StopNative();
        _ = _worker.ContinueWith(_ => _context.Free(), TaskScheduler.Default);
    }

    private void Consume()
    {
        ulong handle = _consumer;
        uint status = ProcessTrace(&handle, 1, 0, 0);
        if (status != 0 && status != 1223 && status != 6)
        {
            throw new Win32Exception((int)status);
        }
    }

    private void StopNative()
    {
        Span<byte> storage = stackalloc byte[1024];
        storage.Clear();
        if (_session != 0)
        {
            fixed (byte* address = storage)
            {
                uint result = ControlTrace(_session, _name, Properties(address, storage.Length, false), 1);
                if (result != 0)
                {
                    AppLog.Warning("map.etw.stop_failed", new Win32Exception((int)result));
                }
                else
                {
                    // 停止時に返る統計で、OS側の取りこぼしと画面側の欠落を区別できるようにする。
                    var stats = (TraceProperties*)address;
                    AppLog.Debug("map.etw.session_stats", $"received={Interlocked.Read(ref _received)} dropped={Dropped} " +
                        $"os_lost={stats->Lost} realtime_lost={stats->RealTimeLost} capture_all={_captureAll}");
                }
            }
            _session = 0;
        }
        if (_consumer != ulong.MaxValue)
        {
            _ = CloseTrace(_consumer);
        }
    }

    private static TraceProperties* Properties(byte* storage, int size, bool start)
    {
        var p = (TraceProperties*)storage;
        p->Size = (uint)size;
        p->Flags = 0x00020000; // WNODE_FLAG_TRACED_GUID
        p->NameOffset = (uint)sizeof(TraceProperties);
        if (start)
        {
            p->Guid = Guid.NewGuid();
            p->ClientContext = 2; // システム時刻をFILETIMEで受け取る。
            p->Mode = 0x02000100; // SYSTEM_LOGGER_MODE | REAL_TIME_MODE
            p->Enable = 0x00010000; // EVENT_TRACE_FLAG_NETWORK_TCPIP
            p->BufferKb = 32;
            p->Min = 4;
            p->Max = 32;
            p->Flush = 1;
        }
        return p;
    }

    [UnmanagedCallersOnly]
    private static void Receive(NativeRecord* record)
    {
        // ヘッダーのPIDではなく、TCP/IPイベント固有データのPIDを使う。
        if (record->Context == 0 || record->Data == 0 || record->Version != 2 || record->Length < 20)
        {
            return;
        }
        var protocol = record->Provider == Udp ? "UDP" : record->Provider == Tcp ? "TCP" : null;
        if (protocol is null || record->Opcode is not (10 or 11 or 26 or 27))
        {
            return;
        }
        try
        {
            var owner = (WindowsTrafficEvents)GCHandle.FromIntPtr(record->Context).Target!;
            var payload = new ReadOnlySpan<byte>((void*)record->Data, record->Length);
            if (!owner._captureAll && !Volatile.Read(ref owner._scope).Contains(BinaryPrimitives.ReadInt32LittleEndian(payload)))
            {
                return;
            }
            var hit = Decode(payload, protocol, record->Opcode, DateTimeOffset.FromFileTime(record->Time).ToUniversalTime());
            if (hit is null)
            {
                return;
            }
            Interlocked.Increment(ref owner._received);
            bool kept;
            lock (owner._events)
            {
                kept = owner._events.Add(hit);
            }
            // 新しい流れを入れる余地がないときだけ欠落として数える。
            if (!kept)
            {
                Interlocked.Increment(ref owner._dropped);
            }
        }
        catch (Exception)
        {
            // 例外をネイティブのコールバック境界に返さない。
        }
    }

    internal static MapTraffic? Decode(ReadOnlySpan<byte> data, string protocol, int opcode, DateTimeOffset time)
    {
        if (opcode is not (10 or 11 or 26 or 27))
        {
            return null;
        }
        int width = opcode is 26 or 27 ? 16 : 4;
        int ports = 8 + 2 * width;
        if (data.Length < ports + 4)
        {
            return null;
        }
        var daddr = new IPEndPoint(new IPAddress(data.Slice(8, width)), BinaryPrimitives.ReadUInt16BigEndian(data[ports..]));
        var saddr = new IPEndPoint(new IPAddress(data.Slice(8 + width, width)), BinaryPrimitives.ReadUInt16BigEndian(data[(ports + 2)..]));
        bool send = opcode is 10 or 26;
        // TCPの受信は接続の組（daddr=相手・saddr=自分）で記録されるため、パケットの向きに直す。
        // UDPの受信はパケットの向き（saddr=相手）で記録されるため、そのまま使う。
        bool connectionTuple = protocol == "TCP" && !send;
        var source = connectionTuple ? daddr : saddr;
        var destination = connectionTuple ? saddr : daddr;
        return new(time, BinaryPrimitives.ReadInt32LittleEndian(data), protocol, source, destination, send,
            BinaryPrimitives.ReadUInt32LittleEndian(data[4..]));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceProperties
    {
        internal uint Size, Provider;
        internal ulong Context, Timestamp;
        internal Guid Guid;
        internal uint ClientContext, Flags, BufferKb, Min, Max, FileSize, Mode, Flush, Enable, Age;
        internal uint Buffers, Free, Lost, Written, LogLost, RealTimeLost;
        internal nint Thread;
        internal uint FileOffset, NameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeOptions
    {
        internal uint Mode;
        internal delegate* unmanaged<NativeRecord*, void> Event;
        internal nint Context, BufferCallback, BufferContext;
    }

    // Windows x64/ARM64 EVENT_RECORD のうち参照するフィールドだけを定義。
    [StructLayout(LayoutKind.Explicit, Size = 112)]
    private struct NativeRecord
    {
        [FieldOffset(16)] internal long Time;
        [FieldOffset(24)] internal Guid Provider;
        [FieldOffset(42)] internal byte Version;
        [FieldOffset(45)] internal byte Opcode;
        [FieldOffset(86)] internal ushort Length;
        [FieldOffset(96)] internal nint Data;
        [FieldOffset(104)] internal nint Context;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "StartTraceW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint StartTrace(out ulong handle, string name, TraceProperties* properties);
    [LibraryImport("advapi32.dll", EntryPoint = "ControlTraceW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint ControlTrace(ulong handle, string name, TraceProperties* properties, uint action);
    [LibraryImport("sechost.dll", EntryPoint = "OpenTraceFromRealTimeLogger", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial ulong OpenTrace(string name, NativeOptions* options, nint header);
    [LibraryImport("advapi32.dll")]
    private static partial uint ProcessTrace(ulong* handles, uint count, nint start, nint end);
    [LibraryImport("advapi32.dll")]
    private static partial uint CloseTrace(ulong handle);
}
