using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private enum CaptureStage { Idle, Starting, Recording, Finalizing }

    private readonly Button _captureStart = new() { Content = "キャプチャ開始" };
    private readonly Button _captureStop = new() { Content = "停止して保存", IsEnabled = false };
    private readonly Button _captureFolders = new() { Content = "採取フォルダを開く…" };
    private readonly Button _captureOpen = new() { Content = "記録ファイルを開く…" };
    private readonly Button _captureSwitch = new() { Content = "記録表示", IsEnabled = false };
    private readonly TextBlock _captureMode = Label("ライブ観測");
    private readonly SelectableTextBlock _captureStatus = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBox _captureMinutes = new() { Text = "5", Width = 70 };
    private readonly TextBox _captureSize = new() { Text = "256", Width = 80 };
    private readonly CheckBox _captureOwners = new() { Content = "ETWも記録する（EXEとの照合）" };
    private readonly Button _captureOptions = new() { Content = "記録設定…" };
    private readonly Button _recordingMenu = new() { Content = "記録を開く ▾" };
    private readonly MapPacketReplayView _packetReplay;
    private Control? _liveToolbar;
    private Action<bool>? _setReplayPanelLayout;
    private IMapCaptureSession? _activeCapture;
    private CaptureStage _captureStage;
    private bool _showingReplay;
    private bool _openingRecording;

    private Control BuildCaptureMethodChoices()
    {
        var methods = _preferences.CaptureMethods;
        var netsh = CaptureMethodCheck("netsh trace（パケット）", "MapCaptureMethodNetsh", methods.Netsh);
        var pktmon = CaptureMethodCheck("Pktmon（従来方式・パケット）", "MapCaptureMethodPktmon", methods.Pktmon);
        var logman = CaptureMethodCheck("Logman（パケットが取れない場合にイベントのみ）",
            "MapCaptureMethodLogman", methods.Logman);
        var notice = Hint("");
        var apply = ActionButton("方式を保存", () =>
        {
            var previous = _preferences.CaptureMethods;
            _preferences.CaptureMethods = new(netsh.IsChecked == true, pktmon.IsChecked == true, logman.IsChecked == true);
            if (!PersistOrganization())
            {
                _preferences.CaptureMethods = previous;
                notice.Text = "記録方式の設定を保存できませんでした。";
                return;
            }
            notice.Text = "記録方式の設定を保存しました。";
        });
        // 実行設定と永続設定を混同しないように、方式だけ明示して保存する。
        return new StackPanel { Spacing = 3, Children =
        {
            SectionTitle("自動切り替えで試す方式"), netsh, pktmon, logman,
            Hint("パケットを優先します。既存セッションを停止せず、開始結果が不明な場合は切り替えません。"),
            apply, notice
        } };
    }

    private static CheckBox CaptureMethodCheck(string title, string id, bool enabled)
    {
        var check = new CheckBox { Content = Hint(title), IsChecked = enabled };
        AutomationProperties.SetAutomationId(check, id);
        AutomationProperties.SetName(check, title);
        return check;
    }

    /// @brief ライブ画面と再生画面で操作バーを共有する。
    private Control BuildCaptureCommands(Control liveToolbar)
    {
        AutomationProperties.SetAutomationId(_captureStart, "MapCaptureAll");
        AutomationProperties.SetAutomationId(_captureStop, "MapCaptureStop");
        AutomationProperties.SetAutomationId(_captureOpen, "MapReplayOpen");
        AutomationProperties.SetAutomationId(_captureSwitch, "MapCaptureSwitch");
        AutomationProperties.SetAutomationId(_captureMode, "MapCaptureMode");
        AutomationProperties.SetAutomationId(_captureOwners, "MapFullCaptureOwners");
        _captureMode.VerticalAlignment = VerticalAlignment.Center;
        _captureStart.Classes.Add("map-accent");
        ToolTip.SetTip(_captureStart, "管理者権限で、このPCの観測可能なパケットを記録します。通信本文が含まれる場合があります。");
        _captureStart.Click += async (_, _) => await StartFullCapture(WindowsCommandRunner.Shared,
            Path.Combine(AppContext.BaseDirectory, "captures"));
        var fileMenu = new Flyout { Content = new StackPanel
        {
            Spacing = 5, Children = { _captureOpen, _captureFolders }
        } };
        _recordingMenu.Flyout = fileMenu;
        AutomationProperties.SetAutomationId(_recordingMenu, "MapRecordingMenu");
        AutomationProperties.SetAutomationId(_captureFolders, "MapReplayOpenFolders");
        AutomationProperties.SetAutomationId(_captureOptions, "MapCaptureOptions");
        AutomationProperties.SetAutomationId(_captureMinutes, "MapCaptureMinutes");
        AutomationProperties.SetAutomationId(_captureSize, "MapCaptureSize");
        AutomationProperties.SetAutomationId(_captureStatus, "MapCaptureStatus");
        _captureStop.Classes.Add("map-accent");
        _captureStop.Click += (_, _) => RequestCaptureStop();
        _captureOpen.Click += async (_, _) => { fileMenu.Hide(); await OpenPacketRecording(); };
        _captureFolders.Click += async (_, _) => { fileMenu.Hide(); await OpenPacketRecording(folders: true); };
        _captureSwitch.Click += (_, _) => SetReplayVisible(!_showingReplay);

        var commands = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Margin = new Thickness(8, 6) };
        foreach (var item in new Control[] { _captureMode, _captureStart, _captureStop, _captureOptions, _recordingMenu, _captureSwitch })
        {
            item.VerticalAlignment = VerticalAlignment.Center;
            commands.Children.Add(item);
        }

        _captureStatus.Margin = new Thickness(8, 2, 8, 6);
        _captureOptions.Flyout = BuildCaptureOptions();
        return new StackPanel { Spacing = 4, Children = { Card(commands), liveToolbar, _captureStatus } };
    }

    private Flyout BuildCaptureOptions()
    {
        var limits = new WrapPanel { ItemSpacing = 8, LineSpacing = 5, Margin = new Thickness(0, 4) };
        foreach (var item in new Control[] { Label("時間上限"), _captureMinutes, Label("分"), Label("容量上限"), _captureSize, Label("MiB") })
        {
            item.VerticalAlignment = VerticalAlignment.Center;
            limits.Children.Add(item);
        }
        var close = new Button { Content = "閉じる" };
        AutomationProperties.SetAutomationId(close, "MapCaptureOptionsClose");
        var options = new Flyout { Content = new StackPanel
        {
            MaxWidth = 360, Spacing = 7, Children =
            {
                SectionTitle("キャプチャの記録設定"), limits, Hint("空欄にした項目は上限なし"), _captureOwners,
                BuildCaptureMethodChoices(),
                Hint("管理者権限が必要です。許可された環境でのみ取得してください。記録に通信本文や機密情報が含まれる場合があります。"), close
            }
        } };
        close.Click += (_, _) => options.Hide();
        return options;
    }

    /// @brief ライブの選択・ズームを残したまま、同じウィンドウの表示だけ切り替える。
    private void SetReplayVisible(bool show)
    {
        bool replay = show && _packetReplay.HasRecording;
        bool changing = replay != _showingReplay;
        if (changing)
        {
            EndMapDrag();
            SaveTopologyViewport();
        }
        if (changing)
        {
            _mockSelection = null;
        }
        _showingReplay = replay;
        UpdateMockAction();
        if (!replay) _packetReplay.Pause();
        _packetReplay.Body.IsVisible = replay;
        _setReplayPanelLayout?.Invoke(replay);
        if (replay)
        {
            _traceWork?.Cancel();
            RefreshReplayTopology();
        }
        else if (changing)
        {
            if (_snapshot is not null) Render(force: true);
            else DrawGraph(new MapGraph([], [], 0), reset: false);
            _ = QueueTrace();
        }
        if (changing) RestoreTopologyViewport();
        SetCaptureState(_captureStage);
    }

    private void SetCaptureState(CaptureStage stage)
    {
        _captureStage = stage;
        bool idle = stage == CaptureStage.Idle && !_openingRecording;
        _captureStart.IsEnabled = _captureOpen.IsEnabled = _captureFolders.IsEnabled = _captureOptions.IsEnabled =
            _recordingMenu.IsEnabled = idle;
        _captureStop.IsEnabled = stage == CaptureStage.Recording;
        _captureSwitch.IsEnabled = idle && _packetReplay.HasRecording;
        _captureSwitch.IsVisible = _packetReplay.HasRecording;
        _captureStart.IsVisible = !_showingReplay && stage == CaptureStage.Idle;
        _captureStop.IsVisible = !_showingReplay && stage == CaptureStage.Recording;
        _captureOptions.IsVisible = !_showingReplay && stage == CaptureStage.Idle;
        _packetReplay.Toolbar.IsVisible = _showingReplay;
        _packetReplay.Toolbar.IsEnabled = idle && _showingReplay;
        _packetReplay.Body.IsEnabled = idle;
        _captureSwitch.Content = _showingReplay ? "ライブに戻る" : "記録表示";
        _captureMode.Text = stage switch
        {
            CaptureStage.Starting => "開始中",
            CaptureStage.Recording => "● キャプチャ中",
            CaptureStage.Finalizing => "保存・変換中",
            _ => _showingReplay ? "記録再生" : "ライブ観測"
        };
    }

    private void SetCaptureStatus(string message)
    {
        _captureStatus.Text = message;
        _captureStatus.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    private IReadOnlyList<MapReplaySet> GetReplaySets() => _preferences.Groups.Select(pair => new MapReplaySet(pair.Key,
        pair.Value.Where(member => !IsExternalKey(member)).ToArray(),
        pair.Value.Where(IsExternalKey).Select(member => member["remote:".Length..]).ToArray())).ToArray();

    private async Task OpenPacketRecording(bool folders = false)
    {
        if (_captureStage != CaptureStage.Idle || _openingRecording)
        {
            return;
        }
        _openingRecording = true;
        SetCaptureState(_captureStage);
        try
        {
            var result = await _packetReplay.PickFiles(folders);
            if (_closed)
            {
                return;
            }
            if (result.Loaded)
            {
                SetCaptureStatus("");
                SetReplayVisible(true);
            }
            else if (result.Error is { } error)
            {
                SetCaptureStatus(error);
            }
        }
        finally
        {
            _openingRecording = false;
            if (!_closed)
            {
                SetCaptureState(_captureStage);
            }
        }
    }

    private async Task StartFullCapture(ICommandRunner commands, string root,
        Func<string, CancellationToken, MapReplayEtlOwners.Inspection>? inspect = null)
    {
        if (_captureStage != CaptureStage.Idle || _openingRecording)
        {
            return;
        }
        PacketCaptureOptions options;
        try
        {
            options = PacketCaptureOptions.Parse(_captureMinutes.Text ?? "", _captureSize.Text ?? "", "", "", "");
        }
        catch (ArgumentException e)
        {
            _captureOptions.Flyout?.ShowAt(_captureOptions);
            SetCaptureStatus(e.Message);
            return;
        }
        _captureOptions.Flyout?.Hide();
        SetReplayVisible(false);
        SetCaptureState(CaptureStage.Starting);
        SetCaptureStatus("記録を開始しています…");
        await RecordFullCapture(options, _captureOwners.IsChecked == true, commands, root, inspect);
    }

    /// @brief 停止、時間・容量上限のいずれでも、保存が完了してから再生へ移る。
    private async Task RecordFullCapture(PacketCaptureOptions options, bool recordOwners, ICommandRunner commands, string root,
        Func<string, CancellationToken, MapReplayEtlOwners.Inspection>? inspect)
    {
        string id = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N")[..12];
        string pending = Path.Combine(root, ".pending-" + id);
        string saved = Path.Combine(root, id);
        try
        {
            if (new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace < options.RequiredFreeSpace)
            {
                throw new IOException("記録用の空き容量が不足しています。");
            }
            var active = await MapCaptureSelection.Start(_preferences.CaptureMethods, commands, pending, options,
                recordOwners, ReportCaptureAttempt);
            _activeCapture = active;
            SetCaptureState(CaptureStage.Recording);
            SetCaptureStatus(active.HasPackets ? $"{active.Method} でこのPCの通信を記録しています。" :
                $"{active.Method}：パケットは取得せず、通信・プロセスのイベントだけを記録します。");
            await active.Completion;
            SetCaptureState(CaptureStage.Finalizing);
            SetCaptureStatus("ETLを保存して、再生用に読み込んでいます…");
            var artifacts = await active.Save(saved);
            bool hasEtl = artifacts.Any(a => a.Status == "収集済み" &&
                a.Relative.EndsWith(".etl", StringComparison.OrdinalIgnoreCase));
            string summary = artifacts.Any(a => a.Status == "収集失敗")
                ? "一部を保存できませんでした。"
                : active.HasPackets ? "ETL 原本を保存しました。" : "イベントのETLを保存しました。パケット本文はありません。";
            await FinishCaptureReplay(active.HasPackets && hasEtl ? saved : null,
                $"{active.Method}：{summary}" + Environment.NewLine + saved, commands, inspect);
        }
        catch (Exception e) when (IsCaptureError(e))
        {
            AppLog.Warning("map.full_capture.failed", e);
            // 収集の途中で失敗しても、起動済みセッションを残さない。
            _activeCapture?.RequestStop();
            SetCaptureStatus(e.Message + (Directory.Exists(pending) ? Environment.NewLine + "一時保存先：" + pending : ""));
        }
        finally
        {
            _activeCapture = null;
            SetCaptureState(CaptureStage.Idle);
        }
    }

    private void ReportCaptureAttempt(string status) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_captureStage == CaptureStage.Starting)
        {
            SetCaptureStatus(status);
        }
    });

    private async Task FinishCaptureReplay(string? saved, string summary, ICommandRunner commands,
        Func<string, CancellationToken, MapReplayEtlOwners.Inspection>? inspect)
    {
        SetCaptureStatus(summary);
        if (saved is null)
        {
            return;
        }
        if (await _packetReplay.OpenSaved(saved, commands, inspect))
        {
            SetReplayVisible(true);
        }
        else
        {
            SetCaptureStatus(summary + Environment.NewLine + _packetReplay.Status);
        }
    }

    private void RequestCaptureStop()
    {
        if (_captureStage != CaptureStage.Recording)
        {
            return;
        }
        _activeCapture?.RequestStop();
        SetCaptureState(CaptureStage.Finalizing);
        SetCaptureStatus("停止しています。保存が終わるまでお待ちください。");
    }

    private void ProtectCaptureOnClose(object? sender, WindowClosingEventArgs args)
    {
        // Pktmonを動かしたまま閉じない。停止・保存後は通常通り閉じられる。
        if (_captureStage == CaptureStage.Idle)
        {
            return;
        }
        args.Cancel = true;
        RequestCaptureStop();
    }
}
