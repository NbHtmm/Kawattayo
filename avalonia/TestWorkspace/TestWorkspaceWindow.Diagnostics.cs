using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow
{
    private TrialProcessDiagnostics? _diagnostics; //!< このウィンドウで観測中の一つの試験だけを保持する。
    private TrialRun? _diagnosticsRun;
    private readonly TextBlock _diagnosticsState = Label("");
    private Button _resumeDiagnostics = null!;
    private TrialPacketCapture? _packetCapture;
    private TrialRun? _packetOwner;
    private string? _packetError;
    private bool IsRecordingDiagnostics => _diagnostics is not null || _packetCapture is not null;

    /// @brief 収集を有効にするかと、観測するEXEを明示的に指定する。
    private async Task ConfigureDiagnostics()
    {
        if (_busy || HasOpenTrial)
        {
            _status.Text = "試験を完了または中止してから、次回の実行支援を設定してください。";
            return;
        }
        var dialog = Dialog("試験の実行支援", 790, 685);
        var paths = new TextBox { Text = string.Join(Environment.NewLine, _preferences.DiagnosticsExecutables),
            PlaceholderText = @"C:\試験\対象.exe", AcceptsReturn = true, Height = 128 };
        paths.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        Avalonia.Automation.AutomationProperties.SetAutomationId(paths, "TrialDiagnosticsExecutables");
        var auto = new CheckBox { Content = "合格・不合格を確定する前に差分を収集する", IsChecked = _preferences.AutoCollectOnVerdict };
        var packets = new CheckBox { Content = "試験中はこのPC全体のパケットを全長で保存（管理者権限が必要）",
            IsChecked = _preferences.CaptureAllPackets };
        var limits = _preferences.PacketCapture ?? new();
        var minutes = PacketField("取得時間（分）", limits.Minutes?.ToString() ?? "", "PacketMinutes");
        var size = PacketField("保存容量（MiB）", limits.SizeMiB?.ToString() ?? "", "PacketSizeMiB");
        minutes.PlaceholderText = size.PlaceholderText = "空欄：上限なし";
        var address = PacketField("IPv4 / IPv6 / CIDR（任意）", limits.Address, "PacketAddress");
        var port = PacketField("ポート（任意）", limits.Port?.ToString() ?? "", "PacketPort");
        var protocol = new ComboBox { ItemsSource = new[] { "指定なし", "TCP", "UDP", "ICMP", "ICMPv6" },
            SelectedIndex = Math.Max(0, Array.IndexOf(PacketCaptureOptions.Protocols, limits.Protocol)), MinWidth = 100 };
        Avalonia.Automation.AutomationProperties.SetName(protocol, "プロトコル");
        var hint = Label("");
        PacketCaptureOptions? updatedOptions = null;
        var pick = Button("EXEを追加…", async () =>
        {
            var files = await dialog.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "試験する実行ファイル", AllowMultiple = true,
                FileTypeFilter = [new("実行ファイル") { Patterns = ["*.exe"] }]
            });
            var added = files.Select(file => file.TryGetLocalPath()).OfType<string>();
            paths.Text = string.Join(Environment.NewLine, Lines(paths.Text).Concat(added).Distinct(StringComparer.OrdinalIgnoreCase));
        });
        var save = Button("保存", () =>
        {
            try
            {
                updatedOptions = PacketCaptureOptions.Parse(minutes.Text ?? "", size.Text ?? "", address.Text ?? "",
                    port.Text ?? "", PacketCaptureOptions.Protocols[Math.Max(0, protocol.SelectedIndex)]);
                dialog.Close(TrialProcessDiagnostics.CheckTargets(Lines(paths.Text)));
            }
            catch (ArgumentException e) { hint.Text = e.Message; }
            return Task.CompletedTask;
        });
        dialog.Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(12), Spacing = 9, Children =
        {
            Label($"試験対象EXE（1行に1件・最大 {TrialProcessDiagnostics.TargetLimit} 件。空欄で無効）"), paths, pick,
            Label("実行中の登録EXEだけを5秒間隔で観測します。同名のEXEもパスで区別します。EXEは起動しません。この設定だけでは通信の中身は取りません。"),
            auto, packets,
            Bar(FieldColumn("取得時間（分）", minutes), FieldColumn("保存容量（MiB）", size)),
            Bar(FieldColumn("IPv4 / IPv6 / CIDR（任意）", address), FieldColumn("ポート（任意）", port), FieldColumn("プロトコル", protocol)),
            Label("フィルターなしはPC全体。入力した条件はすべて一致が必要です。指定しても登録外アプリの通信が含まれる場合があります。古い記録は上書きしません。時間と容量を空欄にしても、ディスクの空きが少なくなれば停止します。"),
            hint, save
        } } };
        if (await dialog.ShowDialog<string[]?>(this) is not { } selected || updatedOptions is null)
        {
            return;
        }
        var before = (_preferences.DiagnosticsExecutables, _preferences.AutoCollectOnVerdict, _preferences.CaptureAllPackets, limits);
        _preferences.DiagnosticsExecutables = selected;
        _preferences.AutoCollectOnVerdict = auto.IsChecked == true;
        _preferences.CaptureAllPackets = packets.IsChecked == true;
        _preferences.PacketCapture = updatedOptions;
        try { await Task.Run(() => _store.Save(_preferences)); }
        catch (Exception e)
        {
            AppLog.Error("trial.diagnostics.settings.save_failed", e);
            (_preferences.DiagnosticsExecutables, _preferences.AutoCollectOnVerdict, _preferences.CaptureAllPackets, _preferences.PacketCapture) = before;
            _status.Text = "実行支援の設定を保存できません：" + e.Message;
            return;
        }
        AppLog.Info("trial.diagnostics.settings.saved");
        _status.Text = "実行支援の設定を保存しました。次の試験から適用します。";
    }

    private static TextBox PacketField(string label, string value, string id)
    {
        var box = new TextBox { Text = value, MinWidth = 100 };
        Avalonia.Automation.AutomationProperties.SetName(box, label);
        Avalonia.Automation.AutomationProperties.SetAutomationId(box, id);
        return box;
    }

    private static Control FieldColumn(string label, Control field) =>
        new StackPanel { Margin = new Thickness(0, 0, 12, 0), Children = { Label(label), field } };

    /// @brief 開始済みまたは中断から再開する実施へ収集を結び付ける。
    private async Task StartDiagnostics(TrialRun run)
    {
        StartProcessDiagnostics(run);
        if (!_preferences.CaptureAllPackets || _packetOwner is not null)
        {
            return;
        }
        _packetOwner = run;
        _packetError = null;
        try
        {
            var temporary = Path.GetFullPath(_store.PacketWorkDirectory);
            var stagingDisk = new DriveInfo(Path.GetPathRoot(temporary)!);
            if (stagingDisk.DriveType is not (DriveType.Fixed or DriveType.Ram))
            {
                throw new IOException("ネットワーク上の一時フォルダにはパケットを保存しません。");
            }
            var options = (_preferences.PacketCapture ?? new()).Validate();
            if (stagingDisk.AvailableFreeSpace < options.RequiredFreeSpace)
            {
                throw new IOException($"一時フォルダのドライブに {options.RequiredFreeSpace / PacketCaptureOptions.MiB} MiB以上の空きが必要です。");
            }
            for (string? part = temporary; part is not null; part = Path.GetDirectoryName(part))
            {
                if (Directory.Exists(part) && File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("リンクを経由するフォルダにはパケットを保存しません。");
            }
            var directory = Path.Combine(temporary, "Kawattayo-packets-" + Guid.NewGuid().ToString("N"));
            _packetCapture = await TrialPacketCapture.Start(WindowsCommandRunner.Shared, directory, _lifetime.Token, options);
            _diagnosticsState.Text += options.HasFilters ? "  ｜ 指定条件でパケット取得を開始" : "  ｜ PC全体のパケット取得を開始";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            AppLog.Warning("trial.packet_capture.start_failed", e);
            _packetError = e.Message;
            _diagnosticsState.Text = "パケット取得を開始できません：" + e.Message;
        }
    }

    private void StartProcessDiagnostics(TrialRun run)
    {
        if (_diagnostics is not null || _preferences.DiagnosticsExecutables.Length == 0)
        {
            return;
        }
        try
        {
            _diagnostics = new(_preferences.DiagnosticsExecutables);
            _diagnosticsRun = run;
            _diagnosticsState.Text = $"観測中：登録EXE {_diagnostics.Targets.Count} 件（第{run.Number}回）";
            ToolTip.SetTip(_diagnosticsState, string.Join(Environment.NewLine, _diagnostics.Targets));
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("trial.process_diagnostics.start_failed", e);
            _diagnosticsState.Text = "観測を開始できません：" + e.Message;
        }
    }

    /// @brief 試験が終わる前に観測を停止し、既存のエビデンス保存の経路へ取り込む。
    private async Task SealDiagnostics()
    {
        _packetCapture?.RequestStop();
        try { await SealProcessDiagnostics(); }
        finally { await SealPacketCapture(); }
    }

    private async Task SealPacketCapture()
    {
        if (_packetOwner is not { } run)
        {
            return;
        }
        var capture = _packetCapture;
        var id = Guid.NewGuid().ToString("N");
        TrialArtifact[] artifacts;
        try
        {
            if (capture is null)
            {
                throw new IOException(_packetError ?? "パケット取得を開始できませんでした。");
            }
            string evidence = CapturePath(id, run);
            artifacts = await Task.Run(() => capture.Save(evidence));
            _diagnosticsState.Text = artifacts.Any(a => a.Status != "収集済み")
                ? "パケットの収集に失敗したファイルがあります。エビデンスで確認してください。"
                : "パケットをエビデンスに保存しました。";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            AppLog.Error("trial.packet_capture.save_failed", e);
            string detail = e.Message + (capture is null ? "" : " 一時保存先：" + capture.RecoveryDirectory);
            artifacts = [new("PC全体のパケット", "", "収集失敗", detail)];
            _diagnosticsState.Text = detail;
        }
        finally { _packetOwner = null; _packetCapture = null; _packetError = null; }

        if (_saveInFlight is { } pending)
        {
            await pending;
        }
        run.Captures.Add(new(id, DateTimeOffset.UtcNow, artifacts.ToList(), "パケット取得"));
        _dirty = true;
    }

    private async Task SealProcessDiagnostics()
    {
        if (_diagnostics is not { } recorder || _diagnosticsRun is not { } run)
        {
            return;
        }
        var id = Guid.NewGuid().ToString("N");
        List<TrialArtifact> artifacts = [];
        try
        {
            byte[] bytes = await recorder.Stop();
            string directory = CapturePath(id, run);
            var file = TrialProcessDiagnostics.FileName;
            string sha = await Task.Run(() => WriteDiagnosticFile(directory, file, bytes));
            artifacts.Add(new(file, file, "収集済み", null, Sha256: sha));
            artifacts.Add(await CollectDiagnosticEvents(recorder, directory));
            _diagnosticsState.Text = artifacts.Exists(x => x.Status == "収集失敗")
                ? "実行ログを保存しました。イベントログは取得できませんでした。"
                : "実行ログをエビデンスに追加しました。";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warning("trial.process_diagnostics.save_failed", e);
            artifacts.Add(new(TrialProcessDiagnostics.FileName, "", "収集失敗", e.Message));
            _diagnosticsState.Text = "実行ログを保存できません：" + e.Message;
        }
        finally { _diagnostics = null; _diagnosticsRun = null; }
        if (_saveInFlight is { } pendingSave)
        {
            await pendingSave;
        }
        run.Captures.Add(new(id, DateTimeOffset.UtcNow, artifacts, "実行支援"));
        _dirty = true;
    }

    /// @brief 試験に無関係なイベントは自動収集しない。手動ビューアーの検索範囲とは区別する。
    private async Task<TrialArtifact> CollectDiagnosticEvents(TrialProcessDiagnostics recorder, string directory)
    {
        const string file = "application-events.txt";
        var to = DateTimeOffset.UtcNow;
        try
        {
            var entries = await TrialEventLog.Read("Application", recorder.Started, to, _lifetime.Token);
            var content = new StringBuilder($"Application | {recorder.Started:O} ～ {to:O}\n");
            content.AppendLine($"登録EXEの完全パスが記載された重大・エラー・警告（最新 {TrialEventLog.Limit} 件を確認）");
            content.AppendLine("完全パスが記録されないイベントは、自動では関連付けません。");
            foreach (string target in recorder.Targets)
            {
                var matched = TrialEventLog.ForExecutable(entries, target);
                content.AppendLine().AppendLine($"{target}：{matched.Length} 件");
                foreach (var entry in matched)
                {
                    content.AppendLine().AppendLine(entry.ToString()).AppendLine(entry.Message);
                }
            }
            string sha = await Task.Run(() => WriteDiagnosticFile(directory, file, Encoding.UTF8.GetBytes(content.ToString())));
            return new(file, file, "収集済み", null, Sha256: sha);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception or System.Xml.XmlException)
        {
            AppLog.Warning("trial.event_log.collect_failed", e);
            return new(file, "", "収集失敗", e.Message);
        }
    }

    private static string WriteDiagnosticFile(string directory, string name, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, name);
        using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        output.Write(bytes);
        output.Flush(true);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    /// @brief 中断後にユーザーが明示して再開する。中断中の時刻は収集しない。
    private async Task ResumeDiagnostics()
    {
        if (!_busy && Active is { } run)
        {
            await Work(_ => StartDiagnostics(run));
        }
    }
}
