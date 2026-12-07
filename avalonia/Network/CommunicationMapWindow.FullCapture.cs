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
    private const string DefaultCaptureSize = "256";
    private const string PktmonCaptureSize = "1024"; // Pktmon は通過した層ごとに記録するため、同じ通信でも原本が大きくなる。
    private readonly TextBox _captureSize = new() { Text = DefaultCaptureSize, Width = 80 };
    private string _captureSizeDefault = DefaultCaptureSize;
    private Func<string?> _wfpUnavailable = MapWfpCapture.UnavailableReason;
    private readonly ComboBox _packetMethod = new() { MinWidth = 250 };
    private readonly ComboBox _ownerMethod = new() { MinWidth = 250 };
    private readonly CheckBox _captureLoopback = new() { Content = "PC内（localhost）の通信も同時に記録（Npcap）" };
    private Func<bool> _npcapInstalled = MapNpcapCapture.IsInstalled;
    private readonly Button _captureOptions = new() { Content = "記録設定…" };
    private readonly Button _recordingMenu = new() { Content = "記録を開く ▾" };
    private readonly MapPacketReplayView _packetReplay;

    /// @brief メッセージ定義の画面で保存したとき、記録再生の識別と解析表示を読み直す。
    internal void ReloadMessageDefinitions() => _ = _packetReplay.ReloadMessages(TrafficLabIntegration.RegistrationDirectory, showStatus: false);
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
        AutomationProperties.SetAutomationId(_captureLoopback, "MapCaptureLoopback");
        ToolTip.SetTip(_captureLoopback, "外部との通信を netsh trace または Pktmon で記録しながら、同じ PC 内のアプリ同士の通信も Npcap で記録します。Npcap の導入が必要です。");
        // 既定では通信の対象を広げず、利用者が選んだときだけ PC 内も記録する。
        _captureLoopback.IsChecked = false;
        var notice = Hint("");
        AutomationProperties.SetAutomationId(notice, "MapCaptureNotice");
        var start = new Button { Content = "この設定で開始" };
        AutomationProperties.SetAutomationId(start, "MapCaptureConfirm");
        // 記録設定で変えた上限を、開き直したときの表示へ反映する。
        menu.Opened += (_, _) => UpdateCaptureMenu(start, notice);
        start.Click += async (_, _) =>
        {
            var plan = ReadCapturePlan();
            menu.Hide();
            await StartFullCapture(plan, WindowsCommandRunner.Shared, Path.Combine(AppContext.BaseDirectory, "captures"));
        };
        _packetMethod.SelectionChanged += (_, _) => UpdateCaptureMenu(start, notice);
        _ownerMethod.SelectionChanged += (_, _) => UpdateCaptureMenu(start, notice);
        _captureLoopback.IsCheckedChanged += (_, _) => UpdateCaptureMenu(start, notice);
        items.Children.Add(Label("パケットの取得方法"));
        items.Children.Add(_packetMethod);
        items.Children.Add(_captureLoopback);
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

    private MapCapturePlan ReadCapturePlan()
    {
        var plan = new MapCapturePlan(
            (_packetMethod.SelectedItem as ComboBoxItem)?.Tag is MapCaptureMethod packets ? packets : MapCaptureMethod.None,
            (_ownerMethod.SelectedItem as ComboBoxItem)?.Tag is MapOwnerCapture owners ? owners : MapOwnerCapture.None);
        // 外部との通信を記録する方式のときだけ、PC 内の同時記録の指定を使う。
        return plan with { Loopback = plan.CanAddLoopback && _captureLoopback.IsChecked == true };
    }

    private void UpdateCaptureMenu(Button start, TextBlock notice)
    {
        var plan = ReadCapturePlan();
        // この Windows で使えない方式は、開始する前に理由を示して止める。
        string? unavailable = CaptureUnavailable(plan);
        start.IsEnabled = plan.HasSelection && unavailable is null;
        // PC 内の同時記録は、外部との通信を記録する方式を選んだときだけ選べる。
        _captureLoopback.IsEnabled = plan.CanAddLoopback;
        ApplyDefaultCaptureSize(plan.Packets);
        notice.Text = unavailable ?? (plan.UsesSharedNetsh ? "netsh の1セッションでパケットとEXE照合を記録します。" : "選んだ方式だけを実行します。") +
            ScopeNote(plan) + Environment.NewLine + CaptureLimitSummary();
    }

    /// @brief 記録される通信の範囲（外部・PC 内）を、開始前に示す。
    private string ScopeNote(MapCapturePlan plan)
    {
        // localhost 専用の方式では、ブラウザーなど外部との通信が記録に入らない。
        if (plan.Packets is MapCaptureMethod.Npcap or MapCaptureMethod.Wfp)
        {
            return Environment.NewLine + "この方式はPC内（localhost）の通信だけを記録します。外部との通信も記録するには netsh trace か Pktmon を選び、「PC内の通信も同時に記録」にチェックを付けてください。";
        }
        // 外部向けの方式だけでは、同じ PC 内のアプリ同士の通信は記録されない。
        if (plan.CanAddLoopback && !plan.Loopback)
        {
            return Environment.NewLine + "外部との通信を記録します。PC内（localhost）の通信は記録されません。" +
                (_npcapInstalled() ? "" : "PC内の通信も記録するには Npcap を導入してください。");
        }
        return plan.Loopback ? Environment.NewLine + "外部との通信と、PC内（localhost）の通信を同時に記録します。" : "";
    }

    private string? CaptureUnavailable(MapCapturePlan plan) =>
        plan.Packets == MapCaptureMethod.Wfp ? _wfpUnavailable() : null;

    /// @brief 容量上限が既定値のままのときだけ、方式に合った既定値へ入れ替える。利用者が入力した値は変えない。
    private void ApplyDefaultCaptureSize(MapCaptureMethod packets)
    {
        string preferred = packets == MapCaptureMethod.Pktmon ? PktmonCaptureSize : DefaultCaptureSize;
        if (preferred == _captureSizeDefault || (_captureSize.Text ?? "").Trim() != _captureSizeDefault)
        {
            return;
        }
        _captureSize.Text = _captureSizeDefault = preferred;
    }

    private string CaptureLimitSummary()
    {
        static string Limit(string? text, string unit) => string.IsNullOrWhiteSpace(text) ? "なし" : text.Trim() + " " + unit;
        return $"上限：時間 {Limit(_captureMinutes.Text, "分")}・容量 {Limit(_captureSize.Text, "MiB")}（「記録設定…」で変更できます）";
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
        _showingReplay = replay;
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
        // メニューを通らない開始でも、使えない方式のために採取用のフォルダーや EXE 照合の記録を作らない。
        if (CaptureUnavailable(plan) is { } unavailable)
        {
            SetCaptureStatus(unavailable);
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
        var (saved, pending) = MapCaptureSelection.CaptureFolders(root, id);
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
            string summary = CaptureSaveSummary(plan, artifacts);
            await FinishCaptureReplay(active.CanReplay ? saved : null,
                $"{active.Method}：{summary}" + Environment.NewLine + saved, commands, inspect);
        }
        catch (Exception e) when (IsCaptureError(e))
        {
            AppLog.Failure("map.full_capture.failed", e);
            // 収集の途中で失敗しても、起動済みセッションを残さない。
            _activeCapture?.RequestStop();
            SetCaptureStatus(e.Message + (Directory.Exists(pending) ? Environment.NewLine + "記録途中のファイル：" + pending : ""));
        }
        finally
        {
            _activeCapture = null;
            SetCaptureState(CaptureStage.Idle);
        }
    }

    /// @brief 原本の形式と再生可否を方式別に表示する。
    internal static string CaptureSaveSummary(MapCapturePlan plan, TrialArtifact[] artifacts)
    {
        bool loopbackSaved = artifacts.Any(a => a.Status == "収集済み" &&
            string.Equals(a.Relative, MapNpcapCapture.FileName, StringComparison.OrdinalIgnoreCase));
        if (plan.Packets == MapCaptureMethod.Npcap && !loopbackSaved)
        {
            return "ループバックの PCAP 原本を保存できませんでした。";
        }

        string summary = artifacts.Any(a => a.Status == "収集失敗") ? "一部を保存できませんでした。" : plan.Packets switch
        {
            MapCaptureMethod.Wfp => "WFP の ETL 原本を保存しました。この形式のパケット再生には未対応です。",
            MapCaptureMethod.Npcap => "ループバックの PCAP 原本を保存しました。",
            MapCaptureMethod.None => "イベントの ETL を保存しました。パケット本文はありません。",
            _ => "ETL 原本を保存しました。"
        };
        if (!plan.Loopback)
        {
            return summary;
        }
        return summary + (loopbackSaved
            ? " PC内（localhost）の通信の PCAP も保存しました。"
            : " PC内（localhost）の通信の PCAP は保存できませんでした。");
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
