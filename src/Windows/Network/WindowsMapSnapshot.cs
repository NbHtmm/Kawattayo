using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace ShareFileWatch;

/// @brief 外部に通信せず、このPCのTCP/UDP所有者テーブルとローカル経路情報を読む。
internal static partial class WindowsMapSnapshot
{
    private const int BufferLimit = 8 * 1024 * 1024;
    private const uint NeedsBuffer = 122;

    internal static MapSnapshot Read() => Read([]);

    internal static MapSnapshot Read(IReadOnlyCollection<string> registeredPaths)
    {
        var sockets = new List<MapSocket>();
        bool incomplete = false;
        foreach (bool ipv6 in new[] { false, true })
        {
            incomplete |= !ReadFamily(sockets, ipv6, udp: false);
            incomplete |= !ReadFamily(sockets, ipv6, udp: true);
        }
        var processes = new Dictionary<int, MapProcess>();
        foreach (int pid in sockets.Select(s => s.Pid).Distinct().Where(p => p > 0))
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                string name = process.ProcessName;
                string? path = null;
                long started = 0;
                try
                {
                    started = process.StartTime.ToUniversalTime().Ticks;
                    path = process.MainModule?.FileName;
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // 保護されたプロセスには無理にアクセスせず、得られた名前だけを表示する。
                }
                processes[pid] = new(pid, path is null ? name : Path.GetFileName(path), path, started);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // 撮影時点と名前取得の間に終了したプロセスは特定済みとしない。
            }
        }
        ReadRegisteredProcesses(registeredPaths, processes);
        string[] gateways;
        var localAddresses = new HashSet<IPAddress>();
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .Select(n => (n.Name, Properties: n.GetIPProperties())).ToArray();
            gateways = interfaces.SelectMany(n => n.Properties.GatewayAddresses.Select(g => $"{n.Name}: {g.Address}"))
                .Distinct().ToArray();
            localAddresses.UnionWith(interfaces.SelectMany(n => n.Properties.UnicastAddresses)
                .Select(a => a.Address.IsIPv4MappedToIPv6 ? a.Address.MapToIPv4() : a.Address));
        }
        catch (NetworkInformationException)
        {
            gateways = [];
            incomplete = true;
        }
        return new(DateTimeOffset.Now, sockets.ToArray(), processes, gateways, incomplete) { LocalAddresses = localAddresses };
    }

    /// @brief 通信口がない登録済みEXEも、名前で候補を絞ってから完全パスを照合する。
    private static void ReadRegisteredProcesses(IReadOnlyCollection<string> paths, Dictionary<int, MapProcess> processes)
    {
        var registered = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (registered.Count == 0) return;
        var names = registered.Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Process[] candidates;
        try { candidates = Process.GetProcesses(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            // プロセス一覧が読めなくても、取得済みのソケット一覧は利用できる。
            return;
        }
        foreach (var process in candidates)
        {
            using (process)
            {
                if (processes.ContainsKey(process.Id)) continue;
                try
                {
                    if (names.Contains(process.ProcessName) && process.MainModule?.FileName is { } path && registered.Contains(path))
                        processes.Add(process.Id, new(process.Id, Path.GetFileName(path), path, process.StartTime.ToUniversalTime().Ticks));
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // 終了済みまたはアクセス不可の候補を別のEXEとみなさない。
                }
            }
        }
    }

    private static bool ReadFamily(List<MapSocket> output, bool ipv6, bool udp)
    {
        int size = 0;
        int family = ipv6 ? 23 : 2;
        uint status = Query(0, ref size, family, udp);
        for (int retry = 0; status == NeedsBuffer && size is >= 4 and <= BufferLimit && retry < 3; retry++)
        {
            int capacity = size;
            nint buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                status = Query(buffer, ref size, family, udp);
                if (status == 0 && size >= 4 && size <= capacity)
                {
                    var bytes = new byte[size];
                    Marshal.Copy(buffer, bytes, 0, size);
                    return Parse(output, bytes, ipv6, udp);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return false;
    }

    internal static bool Parse(List<MapSocket> output, ReadOnlySpan<byte> bytes, bool ipv6, bool udp)
    {
        int stride = udp ? (ipv6 ? 28 : 12) : (ipv6 ? 56 : 24);
        if (bytes.Length < 4)
        {
            return false;
        }
        int count = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        if (count < 0 || count > (bytes.Length - 4) / stride)
        {
            return false;
        }
        for (int i = 0; i < count; i++)
        {
            var row = bytes.Slice(4 + i * stride, stride);
            int pid = BinaryPrimitives.ReadInt32LittleEndian(row[^4..]);
            int state = udp ? 0 : BinaryPrimitives.ReadInt32LittleEndian(ipv6 ? row[48..] : row);
            var local = Endpoint(!ipv6 && !udp ? row[4..] : row, ipv6);
            var remote = udp || state == 2 ? null : Endpoint(ipv6 ? row[24..] : row[12..], ipv6);
            output.Add(new(pid, udp ? "UDP" : "TCP", local, remote, state));
        }
        return true;
    }

    private static IPEndPoint Endpoint(ReadOnlySpan<byte> row, bool ipv6) => ipv6
        ? new(new IPAddress(row[..16], BinaryPrimitives.ReadUInt32BigEndian(row[16..])), BinaryPrimitives.ReadUInt16BigEndian(row[20..]))
        : new(new IPAddress(row[..4]), BinaryPrimitives.ReadUInt16BigEndian(row[4..]));

    private static uint Query(nint buffer, ref int size, int family, bool udp) => udp
        ? GetExtendedUdpTable(buffer, ref size, 0, family, 1, 0)
        : GetExtendedTcpTable(buffer, ref size, 0, family, 5, 0);

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetExtendedTcpTable(nint table, ref int size, int sort, int family, int tableClass, uint reserved);
    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetExtendedUdpTable(nint table, ref int size, int sort, int family, int tableClass, uint reserved);
}
