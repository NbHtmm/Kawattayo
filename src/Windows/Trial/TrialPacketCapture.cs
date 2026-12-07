using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ShareFileWatch;

/// @brief 試験専用のPktmonセッションを開始し、全長のパケットをローカルへ分割保存する。
internal sealed class TrialPacketCapture : IMapCaptureSession
{
    private const string Stem = "packets";
    internal const int MaxFlowFilters = 32;
    private static readonly SemaphoreSlim SessionGate = new(1);
    private readonly PacketCaptureOptions _options;
    private readonly string[] _filterNames;
    private readonly ICommandRunner _commands;
    private readonly string _directory;
    private readonly TaskCompletionSource _finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task<(string? Limit, string StopOutput)> _capture;

    private TrialPacketCapture(ICommandRunner commands, string directory, PacketCaptureOptions options, string[] filterNames)
    {
        _commands = commands;
        _directory = directory;
        _options = options;
        _filterNames = filterNames;
        _capture = MonitorWithGate();
    }

    /// @brief 他のPktmonセッションやフィルターは変更しない。状態を識別できない場合も開始しない。
    internal static async Task<TrialPacketCapture> Start(ICommandRunner commands, string directory, CancellationToken stop,
        PacketCaptureOptions? settings = null, IReadOnlyList<PacketCaptureFlow>? flows = null, bool recordOwners = false)
    {
        // アプリ内の試験ワークスペースと通信マップが、同時にシステム共用設定を書かないようにする。
        if (!SessionGate.Wait(0, stop))
            throw new IOException("このアプリの別のパケット取得が動作中です。");
        try
        {
            return await StartExclusive(commands, directory, stop, settings, flows, recordOwners).ConfigureAwait(false);
        }
        catch
        {
            SessionGate.Release();
            throw;
        }
    }

    private async Task<(string? Limit, string StopOutput)> MonitorWithGate()
    {
        try { return await Monitor().ConfigureAwait(false); }
        finally { SessionGate.Release(); }
    }

    private static async Task<TrialPacketCapture> StartExclusive(ICommandRunner commands, string directory, CancellationToken stop,
        PacketCaptureOptions? settings, IReadOnlyList<PacketCaptureFlow>? flows, bool recordOwners)
    {
        var options = (settings ?? new()).Validate();
        if (flows is not null && options.HasFilters)
            throw new ArgumentException("通信線と任意のフィルターを同時には指定できません。");
        var selected = flows?.DistinctBy(flow => flow.Key).ToArray();
        if (selected is { Length: 0 or > MaxFlowFilters })
            throw new ArgumentException($"取得対象は1～{MaxFlowFilters}件です。");
        string[] names = Enumerable.Range(0, selected?.Length ?? (options.HasFilters ? 1 : 0))
            .Select(_ => "kw" + Guid.NewGuid().ToString("N")[..10]).ToArray();
        string status;
        try
        {
            status = await Run(commands, directory, ["status"], stop).ConfigureAwait(false);
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 2 or 3)
        {
            throw new MapCaptureUnavailable("Pktmonが見つかりません。");
        }
        if (!IsIdle(status))
        {
            // 稼働中と形式不明を区別し、形式不明を停止中と見なさない。
            if (IsActive(status))
            {
                AppLog.Warning("pktmon.status.active");
                throw new MapCaptureUnavailable("Pktmonは別の監視で使用中です（カウンター計測を含む）。既存のセッションは変更しません。");
            }
            AppLog.Warning("pktmon.status.unrecognized");
            string reported = status.Length == 0 ? "出力なし" : status[..Math.Min(status.Length, 240)];
            throw new IOException($"Pktmonの状態を判定できません。既存のセッションは変更しません。状態照会の応答：{reported}");
        }
        var filters = await Run(commands, directory, ["filter", "list"], stop).ConfigureAwait(false);
        if (!HasNoFilters(filters))
        {
            AppLog.Warning("pktmon.filter_list.not_empty_or_unrecognized");
            throw new MapCaptureUnavailable("Pktmonフィルターが存在するか確認できません。既存のフィルターは変更しません。");
        }

        Directory.CreateDirectory(directory);
        try
        {
            for (int i = 0; i < names.Length; i++)
            {
                var filterArgs = selected is null ? FilterArguments(names[i], options) : FlowFilterArguments(names[i], selected[i]);
                await Run(commands, directory, filterArgs, stop).ConfigureAwait(false);
            }
            if (names.Length > 0 &&
                !OnlyOwnedFilters(await Run(commands, directory, ["filter", "list"], stop).ConfigureAwait(false), names))
                throw new IOException("取得対象のフィルターだけが有効であることを確認できません。取得は開始しません。");
            if (recordOwners) MapReplayProcessSnapshot.TrySave(directory);
            await Run(commands, directory, StartArguments(Path.Combine(directory, Stem + ".etl"), recordOwners), stop).ConfigureAwait(false);
            // 開始前の照会からの競合を減らし、稼働中のログとフィルターをもう一度確認する。
            var current = await Run(commands, directory, ["status"], stop).ConfigureAwait(false);
            var actualFilters = await Run(commands, directory, ["filter", "list"], stop).ConfigureAwait(false);
            if (!OwnsLog(current, directory) ||
                !OnlyOwnedFilters(actualFilters, names))
            {
                throw new IOException("開始したログまたは全体取得の状態を確認できません。");
            }
            AppLog.Info("trial.packet_capture.started");
            return new(commands, directory, options, names);
        }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or Win32Exception)
        {
            // タイムアウト後に実際は開始済みだった場合も、ファイルが一致した場合だけ後片付けする。
            try
            {
                await StopOwned(commands, directory).ConfigureAwait(false);
                if (names.Length > 0)
                    await RemoveOwnedFilter(commands, directory, names).ConfigureAwait(false);
            }
            catch (Exception cleanup)
            {
                AppLog.Failure("trial.packet_capture.start_cleanup_failed", cleanup);
                throw new IOException($"パケット取得の状態を確認できません。Pktmonを確認してください：{cleanup.Message} 一時保存先：{directory}", e);
            }
            throw;
        }
    }

    internal static string[] StartArguments(string file, bool recordOwners = false)
    {
        string[] capture = ["start", "--capture", "--comp", "all", "--pkt-size", "0", "--file-name", file,
            "--file-size", "64", "--log-mode", "multi-file"];
        if (!recordOwners) return capture;
        return [.. capture, "--trace",
            "--provider", "Microsoft-Windows-Kernel-Network", "--keywords", "0x30", "--level", "4",
            "--provider", "Microsoft-Windows-Kernel-Process", "--keywords", "0x10", "--level", "4"];
    }

    internal static bool IsIdle(string text) => text.Trim().TrimStart('\uFEFF').Trim().TrimEnd('.', '。') is
        "Packet Monitor is not running" or "パケット モニターが実行されていません";

    /// @brief パケットをファイルに保存しないカウンター計測も稼働中とする。
    internal static bool IsActive(string text)
    {
        string[] lines = Lines(text);
        for (int i = 0; i < lines.Length; i++)
        {
            // ログの有無だけではDefenderなどのカウンター計測を識別できない。
            if (LogFileSeparator(lines[i]) >= 0)
            {
                return true;
            }
            if (i + 1 < lines.Length && lines[i].TrimEnd(':', '：') is ("Collected Data" or "収集されたデータ") &&
                lines[i + 1].TrimEnd('.', '。') is ("Packet counters" or "Counters" or "カウンター" or "パケット カウンター"))
            {
                return true;
            }
        }
        return false;
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    private static bool FilterHeading(string line) => line.TrimEnd(':', '：') is "Packet Filters" or "パケット フィルター";

    internal static bool HasNoFilters(string text)
    {
        string[] lines = Lines(text);
        if (lines.Length == 2 && FilterHeading(lines[0]) && lines[1].TrimEnd('.', '。') is "None" or "なし" or "<なし>")
        {
            return true;
        }
        return lines.Length == 1 && lines[0].TrimEnd('.', '。') is
            "No packet filters" or "No packet filters specified" or "No packet filters are specified" or
            "No packet filters are configured" or "No packet filters have been specified" or "パケット フィルターが指定されていません";
    }

    /// @brief 既知の一覧形式に行が一件だけあり、生成した名前と完全一致する場合だけ自分の設定とみなす。
    internal static bool OnlyOwnedFilter(string text, string name) => OnlyOwnedFilters(text, [name]);

    internal static bool OnlyOwnedFilters(string text, IReadOnlyList<string> names, bool allowPartial = false)
    {
        if (HasNoFilters(text)) return allowPartial || names.Count == 0;
        string[] lines = Lines(text);
        if (lines.Length < 4 || !FilterHeading(lines[0]) || !lines[1].StartsWith('#') ||
            !lines[2].All(c => c == '-' || char.IsWhiteSpace(c)))
            return false;

        var remaining = names.ToHashSet(StringComparer.Ordinal);
        for (int i = 3; i < lines.Length; i++)
        {
            string[] row = Regex.Split(lines[i], @"\s+");
            if (row.Length < 3 || row[0] != (i - 2).ToString(CultureInfo.InvariantCulture) || !remaining.Remove(row[1]))
                return false;
        }
        return allowPartial || remaining.Count == 0;
    }

    internal static string[] FilterArguments(string name, PacketCaptureOptions options)
    {
        List<string> args = ["filter", "add", name];
        if (options.Address.Length != 0) { args.AddRange(["-i", options.Address]); }
        if (options.Port is { } port) { args.AddRange(["-p", port.ToString(CultureInfo.InvariantCulture)]); }
        if (options.Protocol.Length != 0) { args.AddRange(["-t", options.Protocol]); }
        return args.ToArray();
    }

    // Pktmonの両端フィルターは送受信を区別しない。同じ値は一度だけ指定する。
    internal static string[] FlowFilterArguments(string name, PacketCaptureFlow flow)
    {
        List<string> args = ["filter", "add", name, "-i", flow.LeftAddress];
        if (flow.LeftAddress != flow.RightAddress) args.Add(flow.RightAddress);
        args.AddRange(["-p", flow.LeftPort]);
        if (flow.LeftPort != flow.RightPort) args.Add(flow.RightPort);
        args.AddRange(["-t", flow.Protocol]);
        return args.ToArray();
    }

    private static async Task RemoveOwnedFilter(ICommandRunner commands, string directory, string[] names)
    {
        // Windowsのremoveは全件削除のみ。空・外部との併用・未知の形式では実行しない。
        var status = await Run(commands, directory, ["status"], CancellationToken.None).ConfigureAwait(false);
        if (!IsIdle(status))
        {
            throw new IOException("別のPktmon取得が稼働中のため、既存のフィルターを変更しません。");
        }
        var filters = await Run(commands, directory, ["filter", "list"], CancellationToken.None).ConfigureAwait(false);
        if (HasNoFilters(filters))
        {
            return;
        }
        if (!OnlyOwnedFilters(filters, names, allowPartial: true))
        {
            throw new IOException("別のフィルターまたは不明な設定があるため、自動削除しません。");
        }
        await Run(commands, directory, ["filter", "remove"], CancellationToken.None).ConfigureAwait(false);
    }

    /// @brief ステータスが明示したログの絶対パスでセッションを識別する。
    internal static bool OwnsLog(string text, string directory)
    {
        foreach (string line in text.Split('\n', StringSplitOptions.TrimEntries))
        {
            int sep = LogFileSeparator(line);
            if (sep < 0)
            {
                continue;
            }
            var file = line[(sep + 1)..].Trim().Trim('"');
            if (string.Equals(Path.GetDirectoryName(file), directory, StringComparison.OrdinalIgnoreCase) && IsCaptureFile(file))
            {
                return true;
            }
        }
        return false;
    }

    /// @brief 稼働中セッションのログ行を、英語と日本語の既知のラベルだけから見つける。
    private static int LogFileSeparator(string line)
    {
        int separator = line.IndexOf(':');
        if (separator >= 0 && line[..separator].Trim() is ("Log file" or "Log file name" or "ログ ファイル" or "ログ ファイル名"))
        {
            return separator;
        }
        return -1;
    }

    private static bool IsCaptureFile(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return Path.GetExtension(path).Equals(".etl", StringComparison.OrdinalIgnoreCase) &&
            name.StartsWith(Stem, StringComparison.OrdinalIgnoreCase) &&
            name[Stem.Length..].TrimStart('.', '-', '_').All(char.IsAsciiDigit);
    }

    private string[] Logs() => Directory.EnumerateFiles(_directory, "*.etl").Where(IsCaptureFile)
        .Order(StringComparer.OrdinalIgnoreCase).ToArray();

    private async Task<(string? Limit, string StopOutput)> Monitor()
    {
        string? reason = null;
        string stopOutput;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var disk = new DriveInfo(Path.GetPathRoot(_directory)!);
        try
        {
            while (await Task.WhenAny(_finish.Task, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false) != _finish.Task)
            {
                // 循環上書きはしない。区間または容量の目安に達したらここまでの記録を残す。
                long free = disk.AvailableFreeSpace;
                long used = _options.SizeBytes is not null && free >= PacketCaptureOptions.FreeSpaceReserve
                    ? Logs().Sum(path => new FileInfo(path).Length) : 0;
                reason = _options.StopReason(stopwatch.Elapsed, used, free);
                if (reason is not null)
                {
                    break;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            // 容量照会が失敗したら継続せず停止し、停止済みの原本と理由を回収する。
            AppLog.Failure("trial.packet_capture.storage_check_failed", e);
            reason = "容量を確認できないため停止しました：" + e.Message;
        }
        finally
        {
            stopOutput = await StopOwned(_commands, _directory).ConfigureAwait(false);
            if (_filterNames.Length > 0)
            {
                try { await RemoveOwnedFilter(_commands, _directory, _filterNames).ConfigureAwait(false); }
                catch (Exception e) when (e is IOException or TimeoutException or Win32Exception)
                {
                    // 後片付けだけ失敗しても、取得済みの原本は保存できるようにする。
                    AppLog.Failure("trial.packet_capture.filter_cleanup_failed", e);
                    stopOutput += Environment.NewLine + "フィルターを自動解除できません：" + e.Message;
                }
            }
        }
        AppLog.Info(reason is null ? "trial.packet_capture.stopped" : "trial.packet_capture.auto_stopped");
        return (reason, stopOutput);
    }

    /// @brief 開始を確認したセッションだけを停止する。別ツールが開始したセッションは触らない。
    private static async Task<string> StopOwned(ICommandRunner commands, string directory)
    {
        var status = await Run(commands, directory, ["status"], CancellationToken.None).ConfigureAwait(false);
        if (IsIdle(status))
        {
            return "Pktmonは停止済みでした。";
        }
        if (!OwnsLog(status, directory))
        {
            throw new IOException("Pktmonのログを特定できないため、自動停止しません。管理者端末で状態を確認してください。");
        }
        return await Run(commands, directory, ["stop"], CancellationToken.None).ConfigureAwait(false);
    }

    /// @brief 手動・自動のいずれでも、停止と後片付けが終わるまで待てる。
    internal Task Completion => _capture;
    string IMapCaptureSession.Method => "Pktmon（従来方式）";
    bool IMapCaptureSession.HasPackets => true;
    Task IMapCaptureSession.Completion => Completion;
    void IMapCaptureSession.RequestStop() => RequestStop();
    Task<TrialArtifact[]> IMapCaptureSession.Save(string directory) => Save(directory, convertToPcap: false);
    internal void RequestStop() => _finish.TrySetResult();
    internal string RecoveryDirectory => _directory;

    /// @brief 停止して生のETLを先に保全し、PCAPNG変換に失敗してもETLを残す。
    internal async Task<TrialArtifact[]> Save(string evidenceDirectory, bool convertToPcap = true)
    {
        RequestStop();
        var summary = await _capture.ConfigureAwait(false);
        var raw = Logs();
        if (raw.Length == 0)
        {
            throw new IOException("取得したパケットのETLが見つかりません。");
        }
        long capturedBytes = raw.Sum(log => new FileInfo(log).Length);
        Directory.CreateDirectory(evidenceDirectory);
        List<TrialArtifact> artifacts = [];
        foreach (string log in raw)
        {
            string name = Path.GetFileName(log);
            string output = Path.Combine(evidenceDirectory, name);
            try
            {
                File.Move(log, output, overwrite: false);
                artifacts.Add(new(name, name, "収集済み", null, Sha256: TrialEvidence.Digest(output)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // 別の分割ファイルは続け、移動できなかった原本の場所を表示する。
                AppLog.Failure("trial.packet_capture.archive_failed", e);
                artifacts.Add(new(name, "", "収集失敗", $"{e.Message} 一時ファイル：{log}"));
                continue;
            }
            if (!convertToPcap) continue;
            string pcap = Path.ChangeExtension(output, ".pcapng");
            try
            {
                await Run(_commands, evidenceDirectory, ["etl2pcap", output, "--out", pcap], CancellationToken.None,
                    TimeSpan.FromSeconds(40)).ConfigureAwait(false);
                artifacts.Add(new(Path.GetFileName(pcap), Path.GetFileName(pcap), "収集済み", null,
                    Sha256: TrialEvidence.Digest(pcap)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or TimeoutException)
            {
                AppLog.Failure("trial.packet_capture.convert_failed", e);
                artifacts.Add(new(Path.GetFileName(pcap), "", "収集失敗", e.Message));
            }
        }
        ArchiveProcessSnapshot(evidenceDirectory, artifacts);
        WriteSummary(evidenceDirectory, summary, capturedBytes, artifacts);
        try { Directory.Delete(_directory, recursive: false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return artifacts.ToArray();
    }

    private void ArchiveProcessSnapshot(string directory, List<TrialArtifact> artifacts)
    {
        const string name = MapReplayProcessSnapshot.FileName;
        string source = Path.Combine(_directory, name);
        if (!File.Exists(source)) return;
        string output = Path.Combine(directory, name);
        try
        {
            File.Move(source, output, overwrite: false);
            artifacts.Add(new(name, name, "収集済み", null, Sha256: TrialEvidence.Digest(output)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("map.capture.snapshot_archive_failed", e);
            artifacts.Add(new(name, "", "収集失敗", $"プロセス一覧を保存できません。一時ファイル：{source}"));
        }
    }

    /// @brief 取りこぼし等の情報を、停止コマンドが返した範囲のまま添付する。
    private static void WriteSummary(string directory, (string? Limit, string StopOutput) result, long capturedBytes,
        List<TrialArtifact> artifacts)
    {
        const string name = "capture-summary.txt";
        var path = Path.Combine(directory, name);
        try
        {
            File.WriteAllText(path, string.Join(Environment.NewLine, $"ETL実測サイズ：{capturedBytes} bytes", result.Limit ?? "", result.StopOutput).Trim());
            artifacts.Add(new(name, name, "収集済み", null, Sha256: TrialEvidence.Digest(path)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("trial.packet_capture.summary_failed", e);
            artifacts.Add(new(name, "", "収集失敗", e.Message));
        }
    }

    /// @brief ログに記録できる固定の処理名。IP、フィルター値、保存先などの引数を含めない。
    internal static string CommandStage(string[] args) => args switch
    {
        ["status"] => "status",
        ["filter", "list"] => "filter_list",
        ["filter", "add", ..] => "filter_add",
        ["filter", "remove"] => "filter_remove",
        ["start", ..] => "start",
        ["stop"] => "stop",
        ["etl2pcap", ..] => "convert",
        _ => "unknown"
    };

    private static async Task<string> Run(ICommandRunner commands, string directory, string[] args, CancellationToken stop, TimeSpan? timeout = null)
    {
        // 所有ディレクトリがまだない状態では Windows のシステムディレクトリから照会する。
        string cwd = Directory.Exists(directory) ? directory : Environment.SystemDirectory;
        // リダイレクトしたPktmon出力はUTF-8。親のコンソールのコードページで日本語判定を壊さない。
        var command = new ProcessCommand(Path.Combine(Environment.SystemDirectory, "pktmon.exe"), args, cwd,
            OutputEncoding: Encoding.UTF8, ErrorEncoding: Encoding.UTF8);
        string stage = CommandStage(args);
        string eventName = "pktmon.command." + stage;
        CommandResult result;
        try
        {
            result = await commands.RunAsync(command, timeout ?? TimeSpan.FromSeconds(10), stop,
                maxOutputCharacters: 32 * 1024).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or TimeoutException or Win32Exception or UnauthorizedAccessException)
        {
            AppLog.Warning(eventName + ".failed", error);
            throw;
        }
        if (result.ExitCode != 0)
        {
            AppLog.Warning(eventName + ".exit_" + result.ExitCode.ToString(CultureInfo.InvariantCulture));
            string detail = (result.StandardError + result.StandardOutput).Trim();
            // Windowsのアクセス拒否・昇格要求は、不明な出力ではなく権限エラーとして案内する。
            if (result.ExitCode is 5 or 740)
            {
                throw new IOException($"Pktmonの {stage} でアクセスが拒否されました（終了コード {result.ExitCode}）。権限と端末の制限を確認してください：{detail}");
            }
            throw new IOException($"Pktmonの {stage} が失敗しました（終了コード {result.ExitCode}）：{detail}");
        }
        return result.StandardOutput.Trim();
    }
}
