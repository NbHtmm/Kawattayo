using System.Runtime.InteropServices;

namespace ShareFileWatch;

/// @brief インストール済みの Npcap からローカルのループバックだけを PCAP に保存する。
internal static partial class MapNpcapCapture
{
    private const string LoopbackDevice = @"\Device\NPF_Loopback";
    private const int SnapshotLength = 262144;
    private const uint SafeDllSearch = 0x100 | 0x800; // DLL自身とSystem32だけから依存DLLを探す。

    internal static async Task<IMapCaptureSession> Start(ICommandRunner runner, string directory,
        PacketCaptureOptions options, bool owners)
    {
        Directory.CreateDirectory(directory);
        string file = Path.GetFullPath(Path.Combine(directory, "packets-npcap.pcap"));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // ウィンドウとは別のスレッドに、ネイティブハンドルの寿命を閉じ込める。
        var lifetime = new CancellationTokenSource();
        var worker = Task.Run(() => Capture(file, ready, lifetime.Token));
        try
        {
            await ready.Task.ConfigureAwait(false);
        }
        catch
        {
            try { await worker.ConfigureAwait(false); }
            finally { lifetime.Dispose(); }
            throw;
        }
        var packet = new MapCommandCapture(MapCaptureSelection.Label(MapCaptureMethod.Npcap), true, file, options,
            async () =>
            {
                try
                {
                    lifetime.Cancel();
                    await worker.ConfigureAwait(false);
                }
                finally { lifetime.Dispose(); }
            }, worker: worker);
        if (!owners)
        {
            return packet;
        }
        try
        {
            var events = await MapCommandCapture.StartLogman(runner, Path.Combine(directory, "owner"), options).ConfigureAwait(false);
            return new WithOwners(packet, events);
        }
        catch
        {
            packet.RequestStop();
            await packet.Completion.ConfigureAwait(false);
            throw;
        }
    }

    private static void Capture(string file, TaskCompletionSource ready, CancellationToken stop)
    {
        try
        {
            using var api = new PcapApi();
            using var output = new BinaryWriter(new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536));
            byte[] error = new byte[256];
            IntPtr handle = api.Open(LoopbackDevice, SnapshotLength, 0, 100, error);
            if (handle == IntPtr.Zero)
            {
                throw new IOException("Npcap のループバックを開けません。Npcap の設定と権限を確認してください。 " + ErrorText(error));
            }
            try
            {
                if (api.SetNonBlock(handle, 1, error) != 0)
                {
                    throw new IOException("Npcap の読み取りを開始できません。 " + ErrorText(error));
                }
                int link = api.LinkType(handle);
                if (link is not (0 or 1 or 108))
                {
                    throw new IOException($"Npcap のループバックで未対応のリンク形式が返りました（{link}）。");
                }
                WriteHeader(output, link);
                output.Flush();
                ready.TrySetResult();
                Pump(api, handle, output, stop);
            }
            finally { api.Close(handle); }
        }
        catch (Exception error)
        {
            ready.TrySetException(error);
            throw;
        }
    }

    private static string ErrorText(byte[] bytes) =>
        System.Text.Encoding.UTF8.GetString(bytes).TrimEnd('\0');

    private static unsafe void Pump(PcapApi api, IntPtr handle, BinaryWriter output, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            int result = api.Next(handle, out IntPtr header, out IntPtr data);
            if (result == 0)
            {
                stop.WaitHandle.WaitOne(15);
                continue;
            }
            if (result != 1 || header == IntPtr.Zero || data == IntPtr.Zero)
            {
                throw new IOException("Npcap からのパケット読み取りに失敗しました（" + result + "）。");
            }
            // Windows の timeval は x64 でも 32 ビット長×2。pcap_pkthdr の後半は長さ×2。
            int length = Marshal.ReadInt32(header, 8);
            uint original = unchecked((uint)Marshal.ReadInt32(header, 12));
            int micros = Marshal.ReadInt32(header, 4);
            if (length is < 0 or > SnapshotLength || original < (uint)length || micros is < 0 or >= 1_000_000)
            {
                throw new IOException("Npcap が不正なパケット長または時刻を返しました。");
            }
            WritePacket(output, unchecked((uint)Marshal.ReadInt32(header)), micros,
                original, new ReadOnlySpan<byte>((void*)data, length));
        }
    }

    internal static void WriteHeader(BinaryWriter output, int link)
    {
        output.Write(0xa1b2c3d4u);
        output.Write((ushort)2);
        output.Write((ushort)4);
        output.Write(0u);
        output.Write(0u);
        output.Write((uint)SnapshotLength);
        output.Write((uint)link);
    }

    internal static void WritePacket(BinaryWriter output, uint seconds, int micros, uint original, ReadOnlySpan<byte> packet)
    {
        output.Write(seconds);
        output.Write(micros);
        output.Write((uint)packet.Length);
        output.Write(original);
        output.Write(packet);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr OpenLive([MarshalAs(UnmanagedType.LPStr)] string name, int snap, int promiscuous, int timeout, [Out] byte[] error);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetNonBlocking(IntPtr handle, int enabled, [Out] byte[] error);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DataLink(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NextPacket(IntPtr handle, out IntPtr header, out IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void CloseHandle(IntPtr handle);

    private sealed class PcapApi : IDisposable
    {
        private readonly IntPtr _library;
        internal readonly OpenLive Open;
        internal readonly SetNonBlocking SetNonBlock;
        internal readonly DataLink LinkType;
        internal readonly NextPacket Next;
        internal readonly CloseHandle Close;

        internal PcapApi()
        {
            string path = Path.Combine(Environment.SystemDirectory, "Npcap", "wpcap.dll");
            _library = LoadLibraryEx(path, IntPtr.Zero, SafeDllSearch);
            if (_library == IntPtr.Zero)
            {
                throw new MapCaptureUnavailable("Npcap を読み込めません。対応する Npcap がこの PC にインストールされているか確認してください。");
            }
            try
            {
                Open = Read<OpenLive>("pcap_open_live");
                SetNonBlock = Read<SetNonBlocking>("pcap_setnonblock");
                LinkType = Read<DataLink>("pcap_datalink");
                Next = Read<NextPacket>("pcap_next_ex");
                Close = Read<CloseHandle>("pcap_close");
            }
            catch (EntryPointNotFoundException error)
            {
                Dispose();
                throw new IOException("インストール済みの Npcap に必要な機能がありません。", error);
            }
        }

        private T Read<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));

        public void Dispose() => NativeLibrary.Free(_library);
    }

    /// @brief PCAP と任意の所有者 ETL を独立して記録し、同じ保存先で突き合わせられるようにする。
    private sealed class WithOwners(IMapCaptureSession packet, IMapCaptureSession owners) : IMapCaptureSession
    {
        public string Method => packet.Method;
        public bool HasPackets => true;
        public Task Completion => Observe(packet, owners);

        private static async Task Observe(IMapCaptureSession packet, IMapCaptureSession owners)
        {
            await Task.WhenAny(packet.Completion, owners.Completion).ConfigureAwait(false);
            packet.RequestStop();
            owners.RequestStop();
            await packet.Completion.ConfigureAwait(false);
        }

        public void RequestStop()
        {
            packet.RequestStop();
            owners.RequestStop();
        }

        public async Task<TrialArtifact[]> Save(string directory)
        {
            RequestStop();
            TrialArtifact[] diagnostics;
            try
            {
                diagnostics = await owners.Save(directory).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                AppLog.Warning("map.capture.npcap.owner_save_failed", error);
                diagnostics = [new("process-trace.etl", "", "収集失敗", error.Message)];
            }
            return [.. await packet.Save(directory).ConfigureAwait(false), .. diagnostics];
        }
    }
}
