using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private enum CaptureStage { Idle, Starting, Recording, Finalizing }

    private readonly Button _captureStart = new() { Content = "キャプチャ開始 ▾" };
    private readonly Button _captureStop = new() { Content = "停止して保存", IsEnabled = false };
    private readonly Button _captureFolders = new() { Content = "採取フォルダを開く…" };
    private readonly Button _captureOpen = new() { Content = "記録ファイルを開く…" };
    private readonly Button _captureSwitch = new() { Content = "記録表示", IsEnabled = false };
    private readonly TextBlock _captureMode = Label("ライブ観測");
    private readonly SelectableTextBlock _captureStatus = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBox _captureMinutes = new() { Text = "5", Width = 70 };
    private readonly TextBox _captureSize = new() { Text = "256", Width = 80 };
    private readonly ComboBox _packetMethod = new() { MinWidth = 250 };
    private readonly ComboBox _ownerMethod = new() { MinWidth = 250 };
    private readonly Button _captureOptions = new() { Content = "記録設定…" };
    private readonly Button _recordingMenu = new() { Content = "記録を開く ▾" };
    private readonly MapPacketReplayView _packetReplay;
    private Control? _liveToolbar;

    private IMapCaptureSession? _activeCapture;
    private CaptureStage _captureStage;
    private bool _showingReplay;
    private bool _openingRecording;

    /// @brief パケットとEXE照合の設定を、開始ボタンを押す前に確認できるようにする。
    private Flyout BuildCaptureMethodMenu()
    {
        var items = new StackPanel { Spacing = 6, MinWidth = 266 };
        var menu = new Flyout { Content = items };
        PopulateMethodChoices(_packetMethod, Enum.GetValues<MapCaptureMethod>(), MapCaptureMethod.Netsh, "MapPacketOption", MapCaptureSelection.Label);
        PopulateMethodChoices(_ownerMethod, Enum.GetValues<MapOwnerCapture>(), MapOwnerCapture.None, "MapOwnerOption", MapCaptureSelection.Label);
        AutomationProperties.SetAutomationId(_packetMethod, "MapPacketCaptureMethod");
        AutomationProperties.SetAutomationId(_ownerMethod, "MapExeCaptureMethod");
        AutomationProperties.SetName(_packetMethod, "パケットの取得方法");
        AutomationProperties.SetName(_ownerMethod, "EXE照合情報の取得方法");
        var notice = Hint("");
        var start = new Button { Content = "この設定で開始" };
        AutomationProperties.SetAutomationId(start, "MapCaptureConfirm");
        start.Click += async (_, _) =>
        {
            var plan = ReadCapturePlan();
            menu.Hide();
            await StartFullCapture(plan, WindowsCommandRunner.Shared, Path.Combine(AppContext.BaseDirectory, "captures"));
        };
        _packetMethod.SelectionChanged += (_, _) => UpdateCaptureMenu(start, notice);
        _ownerMethod.SelectionChanged += (_, _) => UpdateCaptureMenu(start, notice);
        items.Children.Add(Label("パケットの取得方法"));
        items.Children.Add(_packetMethod);
        items.Children.Add(Label("EXE照合情報の取得方法"));
        items.Children.Add(_ownerMethod);
        items.Children.Add(notice);
        items.Children.Add(start);
        UpdateCaptureMenu(start, notice);
        return menu;
    }

    private static void PopulateMethodChoices<T>(ComboBox box, T[] methods, T selected, string idPrefix, Func<T, string> label)
        where T : struct, Enum
    {
        foreach (var method in methods)
        {
            var item = new ComboBoxItem { Content = label(method), Tag = method };
            AutomationProperties.SetAutomationId(item, idPrefix + method);
            box.Items.Add(item);
        }
        box.SelectedIndex = Array.IndexOf(methods, selected);
    }

    private MapCapturePlan ReadCapturePlan() => new(
        (_packetMethod.SelectedItem as ComboBoxItem)?.Tag is MapCaptureMethod packets ? packets : MapCaptureMethod.None,
        (_ownerMethod.SelectedItem as ComboBoxItem)?.Tag is MapOwnerCapture owners ? owners : MapOwnerCapture.None);

    private void UpdateCaptureMenu(Button start, TextBlock notice)
    {
        var plan = ReadCapturePlan();
        start.IsEnabled = plan.HasSelection;
        notice.Text = plan.UsesSharedNetsh ? "netsh の1セッションで両方を記録します。" :
            "選んだ方式だけを実行します。";
    }

    /// @brief ライブ画面と再生画面で操作バーを共有する。
    private Control BuildCaptureCommands(Control liveToolbar)
    {
        AutomationProperties.SetAutomationId(_captureStart, "MapCaptureAll");
        AutomationProperties.SetAutomationId(_captureStop, "MapCaptureStop");
        AutomationProperties.SetAutomationId(_captureOpen, "MapReplayOpen");
        AutomationProperties.SetAutomationId(_captureSwitch, "MapCaptureSwitch");
        AutomationProperties.SetAutomationId(_captureMode, "MapCaptureMode");
        _captureMode.VerticalAlignment = VerticalAlignment.Center;
        _captureStart.Classes.Add("map-accent");
        ToolTip.SetTip(_captureStart, "記録方式を選びます。失敗時に別方式へは切り替えません。");
        _captureStart.Flyout = BuildCaptureMethodMenu();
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

        commands.Children.Add(_packetReplay.Toolbar);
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
                SectionTitle("キャプチャの記録設定"), limits, Hint("空欄にした項目は上限なし"),

                Hint("方式によっては管理者権限が必要です。許可された環境でのみ取得してください。記録に通信本文や機密情報が含まれる場合があります。"), close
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
            EndBoxGesture();
            EndMapDrag();
            // 図を別のドックへ移すので、元の表示に属する右クリックメニューは閉じる。
            var menu = _nodeGroupMenu;
            _nodeGroupMenu = null;
            menu?.Close();
            _selectedBoxes.Clear();
            SaveTopologyViewport();
        }
        if (changing)
        {
            _mockSelection = null;
        }
        _showingReplay = replay;
        UpdateMockAction();
        if (!replay) _packetReplay.Pause();
        // 切り替える前のドックだけを保存し、もう一方の配置を変更しない。
        if (changing)
        {
            SaveWorkspace(!replay);
        }
        ShowWorkspace(replay);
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
        UpdateReplaySearchCommand();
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

    private async Task StartFullCapture(MapCapturePlan plan, ICommandRunner commands, string root,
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
        SetCaptureStatus("選択した方式で記録を開始しています…");
        await RecordFullCapture(plan, options, commands, root, inspect);
    }

    /// @brief 停止、時間・容量上限のいずれでも、保存が完了してから再生へ移る。
    private async Task RecordFullCapture(MapCapturePlan plan, PacketCaptureOptions options, ICommandRunner commands, string root,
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
            var active = await MapCaptureSelection.Start(plan, commands, pending, options);
            _activeCapture = active;
            SetCaptureState(CaptureStage.Recording);
            SetCaptureStatus(active.HasPackets ? $"{active.Method} でこのPCの通信を記録しています。" :
                $"{active.Method}：パケットは取得せず、通信・プロセスのイベントだけを記録します。");
            await active.Completion;
            SetCaptureState(CaptureStage.Finalizing);
            SetCaptureStatus(active.CanReplay ? "記録を保存して、再生用に読み込んでいます…" : "記録を保存しています…");
            var artifacts = await active.Save(saved);
            string summary = CaptureSaveSummary(plan.Packets, artifacts);
            await FinishCaptureReplay(active.CanReplay ? saved : null,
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

    /// @brief 原本の形式と再生可否を方式別に表示する。
    private static string CaptureSaveSummary(MapCaptureMethod method, TrialArtifact[] artifacts)
    {
        if (artifacts.Any(a => a.Status == "収集失敗"))
        {
            return "一部を保存できませんでした。";
        }
        return method switch
        {
            MapCaptureMethod.Wfp => "WFP の ETL 原本を保存しました。この形式のパケット再生には未対応です。",
            MapCaptureMethod.Npcap => "ループバックの PCAP 原本を保存しました。",
            MapCaptureMethod.None => "イベントの ETL を保存しました。パケット本文はありません。",
            _ => "ETL 原本を保存しました。"
        };
    }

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
