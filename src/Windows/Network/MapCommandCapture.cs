using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace ShareFileWatch;

/// @brief Windows付属コマンドで記録し、終了後に原本を移動する。
internal sealed class MapCommandCapture : IMapCaptureSession
{
    private static readonly string[] NetshStatus = ["trace", "show", "status"];
    private readonly string _file;
    private readonly string _summaryName;
    private readonly TaskCompletionSource _stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task<string?> _finished;

    public string Method { get; }
    public bool HasPackets { get; }
    public bool CanReplay { get; }
    public Task Completion => _finished;
    public void RequestStop() => _stop.TrySetResult();

    internal MapCommandCapture(string method, bool packets, string file, PacketCaptureOptions options, Func<Task> stop,
        bool canReplay = true, Task? worker = null, string? summaryName = null)
    {
        Method = method;
        HasPackets = packets;
        CanReplay = packets && canReplay;
        _file = file;
        _summaryName = summaryName ?? (packets ? "capture-summary.txt" : "owner-capture-summary.txt");
        _finished = Monitor(options, stop, worker);
    }

    internal static async Task<MapCommandCapture> StartNetsh(ICommandRunner runner, string pending,
        PacketCaptureOptions options, bool owners, bool packets = true)
    {
        string status = await Run(runner, "netsh", "status", NetshStatus, reportMissingTool: true).ConfigureAwait(false);
        // 他の診断が使っているトレースは触らない。未知の応答は停止中と扱わない。
        if (!NetshIdle(status))
        {
            if (TraceFile(status) is not null)
            {
                throw new MapCaptureUnavailable("netsh traceは別の記録で使用中です。");
            }
            AppLog.Warning("map.capture.netsh.status_unrecognized");
            throw new IOException("netsh traceの状態を判定できないため、既存セッションの安全を優先して開始しません。");
        }
        Directory.CreateDirectory(pending);
        string name = packets ? "packets-netsh.etl" : "process-netsh.etl";
        string file = Path.GetFullPath(Path.Combine(pending, name));
        if (owners)
        {
            MapReplayProcessSnapshot.TrySave(pending);
        }
        await LaunchNetsh(runner, file, owners, packets).ConfigureAwait(false);
        return new(packets ? "netsh trace" : "netsh trace（EXE 照合用）", packets, file, options,
            () => StopNetshOwned(runner, file));
    }

    private static async Task LaunchNetsh(ICommandRunner runner, string file, bool owners, bool packets)
    {
        try
        {
            await Run(runner, "netsh", "start", NetshArguments(file, owners, packets)).ConfigureAwait(false);
            string running = await Run(runner, "netsh", "status_after_start", NetshStatus).ConfigureAwait(false);
            if (!NetshOwnsTrace(running, file))
            {
                AppLog.Warning("map.capture.netsh.ownership_unknown");
                throw new IOException("netsh traceの開始後に記録先を確認できません。");
            }
        }
        catch (Exception error) when (error is IOException or TimeoutException or Win32Exception or UnauthorizedAccessException)
        {
            // 開始が間に合っていた場合だけ自分のトレースを回収する。他方式へは進まない。
            try
            {
                await StopNetshOwned(runner, file).ConfigureAwait(false);
            }
            catch (Exception cleanup) when (cleanup is IOException or TimeoutException or Win32Exception or UnauthorizedAccessException)
            {
                AppLog.Warning("map.capture.netsh.recovery_failed", cleanup);
                throw new IOException(error.Message + " 自動回収できませんでした。既存トレースは変更しません。", error);
            }
            throw;
        }
    }

    internal static string[] NetshArguments(string file, bool owners, bool packets = true)
    {
        string[] args = ["trace", "start", packets ? "capture=yes" : "capture=no", "report=disabled", "persistent=no",
            "overwrite=no", "fileMode=single", "maxSize=0", "correlation=disabled", "traceFile=" + file];
        if (!owners)
        {
            return args;
        }
        return [.. args, "provider=Microsoft-Windows-Kernel-Network", "keywords=0x30", "level=4",
            "provider=Microsoft-Windows-Kernel-Process", "keywords=0x10", "level=4"];
    }

    internal static bool NetshIdle(string status) => status.Trim().TrimStart('\uFEFF').Trim().TrimEnd('.', '。') is
        "There is no trace session currently in progress" or "現在進行中のトレース セッションはありません" or
        "現在実行中のトレース セッションはありません";

    internal static bool NetshOwnsTrace(string status, string path) =>
        string.Equals(TraceFile(status), path, StringComparison.OrdinalIgnoreCase);

    private static string? TraceFile(string status)
    {
        string? matched = null;
        foreach (string line in status.Split('\n', StringSplitOptions.TrimEntries))
        {
            int colon = line.IndexOfAny([':', '：']);
            if (colon < 0 || line[..colon].Trim().TrimStart('\uFEFF') is not
                ("Trace File" or "Trace File Name" or "Trace file" or "Trace file name" or "トレース ファイル" or "トレース ファイル名"))
            {
                continue;
            }
            // 一つの確実な出力先以外では停止しない。
            if (matched is not null)
            {
                return null;
            }
            matched = line[(colon + 1)..].Trim().Trim('"');
        }
        return string.IsNullOrWhiteSpace(matched) ? null : matched;
    }

    private static async Task StopNetshOwned(ICommandRunner runner, string path)
    {
        string status = await Run(runner, "netsh", "status_before_stop", NetshStatus).ConfigureAwait(false);
        if (NetshIdle(status))
        {
            return;
        }
        if (!NetshOwnsTrace(status, path))
        {
            AppLog.Warning("map.capture.netsh.ownership_unknown");
            throw new IOException("netsh traceの出力先が一致しないため、自動停止しません。");
        }
        await Run(runner, "netsh", "stop", ["trace", "stop"]).ConfigureAwait(false);
    }

    internal static async Task<MapCommandCapture> StartLogman(ICommandRunner runner, string pending, PacketCaptureOptions options)
    {
        Directory.CreateDirectory(pending);
        string name = "Kawattayo-" + Guid.NewGuid().ToString("N");
        string file = Path.GetFullPath(Path.Combine(pending, "process-trace.etl"));
        string providers = Path.Combine(pending, "providers.txt");
        await File.WriteAllLinesAsync(providers,
            ["Microsoft-Windows-Kernel-Network 0x30 4", "Microsoft-Windows-Kernel-Process 0x10 4"]).ConfigureAwait(false);
        MapReplayProcessSnapshot.TrySave(pending);
        // -ets の直接セッションでは -rf による予約停止は使えない。時間・容量は Monitor が監視する。
        // 停止はこの試行用の新しいセッション名に限る。
        string[] args = ["create", "trace", name, "-ets", "-o", file, "-f", "bin", "-pf", providers];
        await Run(runner, "logman", "start", args, reportMissingTool: true).ConfigureAwait(false);
        return new("Logman（イベントのみ）", false, file, options,
            async () => await Run(runner, "logman", "stop", ["stop", name, "-ets"]).ConfigureAwait(false));
    }

    private async Task<string?> Monitor(PacketCaptureOptions options, Func<Task> stop, Task? worker)
    {
        string? reason = null;
        var clock = Stopwatch.StartNew();
        try
        {
            var disk = new DriveInfo(Path.GetPathRoot(_file)!);
            Task end = worker is null ? _stop.Task : Task.WhenAny(_stop.Task, worker);
            while (await Task.WhenAny(end, Task.Delay(1000)).ConfigureAwait(false) != end)
            {
                var output = new FileInfo(_file);
                reason = options.StopReason(clock.Elapsed, output.Exists ? output.Length : 0, disk.AvailableFreeSpace);
                if (reason is not null)
                {
                    break;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("map.capture.storage_check_failed", error);
            reason = "記録ファイルのサイズまたは空き容量を確認できないため停止しました。";
        }
        finally
        {
            await stop().ConfigureAwait(false);
        }
        return reason;
    }

    public async Task<TrialArtifact[]> Save(string directory)
    {
        RequestStop();
        string? reason = await _finished.ConfigureAwait(false);
        if (!File.Exists(_file) || new FileInfo(_file).Length == 0)
        {
            throw new IOException($"{Method}で記録ファイルが生成されませんでした。");
        }
        Directory.CreateDirectory(directory);
        string name = Path.GetFileName(_file);
        string target = Path.Combine(directory, name);
        File.Move(_file, target, overwrite: false);
        var artifacts = new List<TrialArtifact> { new(name, name, "収集済み", null) };
        string pending = Path.GetDirectoryName(_file)!;
        try
        {
            // 方式ごとの診断ログを保存し、既存のログは同じ名前でも上書きしない。
            using var summary = new StreamWriter(new FileStream(Path.Combine(directory, _summaryName), FileMode.CreateNew));
            summary.WriteLine(Method);
            summary.Write(reason ?? "停止して保存しました。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("map.capture.save_summary_failed", error);
            artifacts.Add(new(_summaryName, "", "収集失敗", error.Message));
        }
        try
        {
            string snapshot = Path.Combine(pending, MapReplayProcessSnapshot.FileName);
            if (File.Exists(snapshot))
            {
                File.Move(snapshot, Path.Combine(directory, MapReplayProcessSnapshot.FileName), overwrite: false);
            }

            File.Delete(Path.Combine(pending, "providers.txt"));
            Directory.Delete(pending, recursive: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("map.capture.save_metadata_failed", error);
            artifacts.Add(new("記録の後処理", "", "収集失敗", error.Message));
        }
        return artifacts.ToArray();
    }

    private static async Task<string> Run(ICommandRunner runner, string tool, string stage, string[] args,
        bool reportMissingTool = false)
    {
        string eventName = "map.capture." + tool + "." + stage;
        CommandResult result;
        try
        {
            // netshはリダイレクト先へUTF-8を出力する。親のコンソールのコードページは使わない。
            Encoding? encoding = tool == "netsh" ? Encoding.UTF8 : null;
            var command = new ProcessCommand(Path.Combine(Environment.SystemDirectory, tool + ".exe"), args,
                Environment.SystemDirectory, OutputEncoding: encoding, ErrorEncoding: encoding);
            result = await runner.RunAsync(command, TimeSpan.FromSeconds(stage == "stop" ? 90 : 15), CancellationToken.None,
                maxOutputCharacters: 32 * 1024).ConfigureAwait(false);
        }
        catch (Win32Exception error) when (reportMissingTool && error.NativeErrorCode is 2 or 3)
        {
            throw new MapCaptureUnavailable(tool + " が見つかりません。");
        }
        catch (Exception error) when (error is Win32Exception or IOException or TimeoutException or UnauthorizedAccessException)
        {
            AppLog.Warning(eventName + ".failed", error);
            throw;
        }
        string detail = (result.StandardError + Environment.NewLine + result.StandardOutput).Trim();
        // セッションがないWindowsでは状態照会が1で返る。明示的な停止文言と揃う場合だけ受け入れる。
        if (tool == "netsh" && args.SequenceEqual(NetshStatus) && result.ExitCode == 1 && NetshIdle(detail))
        {
            return detail;
        }
        if (result.ExitCode != 0)
        {
            AppLog.Warning(eventName + ".exit_" + result.ExitCode.ToString(CultureInfo.InvariantCulture));
            throw new IOException($"{tool} の {stage} が失敗しました（終了コード {result.ExitCode}）：{detail}");
        }
        return result.StandardOutput;
    }
}
