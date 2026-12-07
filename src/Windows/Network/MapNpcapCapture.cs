using System.Runtime.InteropServices;

namespace ShareFileWatch;

/// @brief インストール済みの Npcap からローカルのループバックだけを PCAP に保存する。
internal static partial class MapNpcapCapture
{
    private const string LoopbackDevice = @"\Device\NPF_Loopback";
    internal const string FileName = "packets-npcap.pcap";
    internal const string SummaryFileName = "capture-summary-npcap.txt";
    private const int SnapshotLength = 262144;
    private const uint SafeDllSearch = 0x100 | 0x800; // DLL自身とSystem32だけから依存DLLを探す。

    /// @brief Npcap の DLL の有無を案内の表示に使う。キャプチャできるかは開始時に確認する。
    internal static bool IsInstalled() => File.Exists(Path.Combine(Environment.SystemDirectory, "Npcap", "wpcap.dll"));

    internal static async Task<IMapCaptureSession> Start(string directory, PacketCaptureOptions options)
    {
        Directory.CreateDirectory(directory);
        string file = Path.GetFullPath(Path.Combine(directory, FileName));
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
        return CreateSession(file, options,
            async () =>
            {
                try
                {
                    lifetime.Cancel();
                    await worker.ConfigureAwait(false);
                }
                finally { lifetime.Dispose(); }
            }, worker);

    }

    /// @brief ループバック原本と Npcap 専用の診断ログを保存するセッションを組み立てる。
    internal static MapCommandCapture CreateSession(string file, PacketCaptureOptions options, Func<Task> stop, Task worker) =>
        new(MapCaptureSelection.Label(MapCaptureMethod.Npcap), true, file, options, stop,
            worker: worker, summaryName: SummaryFileName);

    private static void Capture(string file, TaskCompletionSource ready, CancellationToken stop)
    {
        try
        {
            using var api = new PcapApi();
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
                // 取得を始められると分かってから出力先を作り、開始に失敗した試行で空のPCAPを残さない。
                using var output = new BinaryWriter(new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536));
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

}
