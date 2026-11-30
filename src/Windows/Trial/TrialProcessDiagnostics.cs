using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace ShareFileWatch;

/// @brief 登録EXEのメモリとTCP接続を、プロセスを起動・停止せずに試験時間内だけ観測する。
internal sealed partial class TrialProcessDiagnostics
{
    private const int SampleLimit = 4320;
    private const int RowLimit = 128;
    private const int ReportRowLimit = 24_000;
    private const int ReportByteLimit = 12 * 1024 * 1024;
    private const int TableLimit = 8 * 1024 * 1024;
    internal const string FileName = "process-diagnostics.csv";
    internal DateTimeOffset Started { get; } = DateTimeOffset.UtcNow;
    internal const int TargetLimit = 16;
    internal IReadOnlyList<string> Targets => _targets;
    private readonly string[] _targets;
    private readonly ILookup<string, string> _byProcessName;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task<byte[]> _recording;

    internal TrialProcessDiagnostics(IEnumerable<string> targets)
    {
        _targets = CheckTargets(targets);
        _byProcessName = _targets.ToLookup(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase);
        _recording = Task.Run(Record);
    }

    /// @brief 完全パスで重複を取り除き、観測対象数と処理量を制限する。同名でも別のパスは保持する。
    internal static string[] CheckTargets(IEnumerable<string> paths)
    {
        var targets = paths.Select(CheckTarget).Distinct(StringComparer.OrdinalIgnoreCase).Take(TargetLimit + 1).ToArray();
        if (targets.Length > TargetLimit)
        {
            throw new ArgumentException($"試験対象のEXEは最大 {TargetLimit} 件です。");
        }
        return targets;
    }

    /// @brief パスは完全一致で評価する。同名でも異なる場所のプロセスには紐付けない。
    internal static string CheckTarget(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("試験対象はEXEの絶対パスで指定してください。");
        }
        return Path.GetFullPath(path);
    }

    internal async Task<byte[]> Stop()
    {
        _stop.Cancel();
        try { return await _recording.ConfigureAwait(false); }
        finally { _stop.Dispose(); }
    }

    internal void Cancel() => _stop.Cancel();

    private async Task<byte[]> Record()
    {
        List<string[]> rows = [["utc", "pid", "working_set_bytes", "private_bytes", "kind", "local", "remote", "tcp_state", "executable"]];
        int encodedBudget = 128;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            // 開始直後も観測し、短い試験に空のファイルを残さない。
            for (int i = 0; i < SampleLimit; i++)
            {
                int sampleStart = rows.Count;
                Sample(rows);
                encodedBudget += EstimateUtf8Bytes(rows, sampleStart);
                // 長いパスや大量の接続が続いてもテキストプレビュー上限を超えないよう打ち切る。
                if (i == SampleLimit - 1 || rows.Count >= ReportRowLimit || encodedBudget >= ReportByteLimit)
                {
                    // 最後の観測だけで一気に上限を超えた場合は、その観測を除いて明示する。
                    if (encodedBudget >= ReportByteLimit || rows.Count > ReportRowLimit)
                    {
                        rows.RemoveRange(sampleStart, rows.Count - sampleStart);
                    }
                    Add(rows, null, "sample_limit");
                    break;
                }
                if (!await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        return TrialCsv.EncodeRows(rows);
    }

    /// @brief CSVの引用符エスケープを含む大きさの上限を、今回追加した行だけから見積もる。
    private static int EstimateUtf8Bytes(List<string[]> rows, int start)
    {
        int bytes = 0;
        for (int j = start; j < rows.Count; j++)
        {
            bytes += 2;
            foreach (string value in rows[j])
            {
                bytes += 3 + Encoding.UTF8.GetByteCount(value) + value.Count(c => c == '"');
            }
        }
        return bytes;
    }

    private void Sample(List<string[]> rows)
    {
        var owners = new Dictionary<int, string>();
        var observed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var opened = new List<Process>();
        try
        {
            // 同じ名前のEXEは一度だけ列挙し、実際に起動しているフルパスで区別する。
            foreach (var group in _byProcessName)
            {
                var processes = Process.GetProcessesByName(group.Key);
                opened.AddRange(processes);
                var targets = group.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var process in processes)
                {
                    SampleProcess(rows, process, targets, owners, observed);
                }
            }
            foreach (string missing in _targets.Where(target => !observed.Contains(target)))
            {
                Add(rows, null, "target_not_observed", executable: missing);
            }
            if (owners.Count == 0)
            {
                return;
            }

            // 対象が増えてもOSのTCPテーブルは各アドレスファミリにつき一度だけ取得する。
            var pids = owners.Keys.ToHashSet();
            RecordTcp(rows, pids, 2, owners);
            RecordTcp(rows, pids, 23, owners);
        }
        finally
        {
            foreach (var process in opened)
            {
                process.Dispose();
            }
        }
    }

    /// @brief 読み出せた完全パスの実行だけを対象とし、PIDの所有者を収集終了まで保持する。
    private static void SampleProcess(List<string[]> rows, Process process, HashSet<string> targets,
        Dictionary<int, string> owners, HashSet<string> observed)
    {
        try
        {
            if (process.MainModule?.FileName is not { } path || !targets.Contains(path))
            {
                return;
            }
            // TCPテーブルを取得する間にPIDが別プロセスへ使い回されないようハンドルを保持する。
            _ = process.SafeHandle;
            Add(rows, process.Id, "memory", process.WorkingSet64, process.PrivateMemorySize64, executable: path);
            owners[process.Id] = path;
            observed.Add(path);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // 同名の別プロセスか確認できなければ、PIDやパスは記録しない。
            if (e is Win32Exception { NativeErrorCode: 5 })
            {
                Add(rows, null, "process_access_denied");
            }
        }
    }

    internal static void RecordTcp(List<string[]> rows, HashSet<int> pids, int family, IReadOnlyDictionary<int, string>? owners = null)
    {
        // TCP_TABLE_OWNER_PID_ALL。読み取り専用で、パケット本文やUDPは取得しない。
        const uint NeedsBuffer = 122;
        int size = 0;
        var result = GetExtendedTcpTable(0, ref size, 0, family, 5, 0);
        for (int retry = 0; result == NeedsBuffer && size is >= 4 and <= TableLimit && retry < 3; retry++)
        {
            int capacity = size;
            nint buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                result = GetExtendedTcpTable(buffer, ref size, 0, family, 5, 0);
                if (result == 0 && size >= 4 && size <= capacity)
                {
                    var bytes = new byte[size];
                    Marshal.Copy(buffer, bytes, 0, size);
                    ReadRows(rows, bytes, pids, family == 23, owners);
                    return;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        Add(rows, null, family == 23 ? "ipv6_unavailable" : "ipv4_unavailable");
    }

    /// @brief Windows ABI の行サイズと実バッファ境界を確認し、対象PIDだけを書き出す。
    internal static void ReadRows(List<string[]> rows, ReadOnlySpan<byte> table, HashSet<int> pids, bool ipv6,
        IReadOnlyDictionary<int, string>? owners = null)
    {
        int stride = ipv6 ? 56 : 24;
        if (table.Length < 4)
        {
            return;
        }
        int count = BinaryPrimitives.ReadInt32LittleEndian(table);
        if (count < 0 || count > (table.Length - 4) / stride)
        {
            Add(rows, null, "invalid_tcp_table");
            return;
        }
        int matched = 0;
        for (int index = 0; index < count; index++)
        {
            var row = table.Slice(4 + index * stride, stride);
            int pid = BinaryPrimitives.ReadInt32LittleEndian(row[^4..]);
            if (!pids.Contains(pid))
            {
                continue;
            }
            if (matched++ == RowLimit)
            {
                Add(rows, null, "tcp_row_limit");
                return;
            }
            string local = ipv6 ? Endpoint6(row) : Endpoint4(row[4..]);
            string remote = ipv6 ? Endpoint6(row[24..]) : Endpoint4(row[12..]);
            int state = BinaryPrimitives.ReadInt32LittleEndian(ipv6 ? row[48..] : row);
            Add(rows, pid, ipv6 ? "tcp6" : "tcp4", local: local, remote: state == 2 ? "" : remote,
                state: state, executable: owners?.GetValueOrDefault(pid) ?? "");
        }
    }

    private static string Endpoint4(ReadOnlySpan<byte> row) =>
        new IPEndPoint(new IPAddress(row[..4]), BinaryPrimitives.ReadUInt16BigEndian(row[4..])).ToString();

    private static string Endpoint6(ReadOnlySpan<byte> row) =>
        new IPEndPoint(new IPAddress(row[..16], BinaryPrimitives.ReadUInt32BigEndian(row[16..])),
            BinaryPrimitives.ReadUInt16BigEndian(row[20..])).ToString();

    private static void Add(List<string[]> rows, int? pid, string kind, long? working = null, long? privateBytes = null,
        string local = "", string remote = "", int? state = null, string executable = "") =>
        rows.Add([DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            pid?.ToString(CultureInfo.InvariantCulture) ?? "", working?.ToString(CultureInfo.InvariantCulture) ?? "",
            privateBytes?.ToString(CultureInfo.InvariantCulture) ?? "", kind, local, remote,
            state?.ToString(CultureInfo.InvariantCulture) ?? "", TrialResultCsv.Protect(executable)]);

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetExtendedTcpTable(nint table, ref int size, int order, int family, int tableClass, uint reserved);
}
