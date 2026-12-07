#if KAWATTAYO_SMOKE
using Avalonia.Controls;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief 表示メニューが一覧形式であり、パネルを別ウィンドウに出し入れできることを確認する。
    private async Task VerifyPaneWindowsForSmoke()
    {
        var display = FindMapDockControl<Button>("MapDisplayMenu");
        var menu = (MenuFlyout)display.Flyout!;
        menu.ShowAt(display);
        await SettleWindowsForSmoke();
        object[] entries = [.. menu.Items.OfType<object>()];
        // 項目を持つだけでなく、開いたメニューに実際に並んで描画されていること。
        var drawn = entries.OfType<MenuItem>().Where(item =>
            Avalonia.VisualTree.VisualExtensions.IsAttachedToVisualTree(item) && item.IsEffectivelyVisible && item.Bounds.Height > 0).ToArray();
        menu.Hide();
        CheckCaptureSmoke(drawn.Length == entries.OfType<MenuItem>().Count() && drawn.Length > 0,
            $"表示メニューを開いても項目が描画されません（描画 {drawn.Length} / 項目 {entries.OfType<MenuItem>().Count()}）。");
        CheckCaptureSmoke(entries.Length > 0 && entries.All(entry => entry is MenuItem or Separator),
            "表示メニューは項目の一覧で表示する必要があります（ボタンを置かない）。");
        // 見出しを画面の外へドラッグして離したとき、Dock が別ウィンドウにできる設定になっていること。
        foreach (var dock in new[] { _livePaneDock, _packetReplay.PaneDock })
        {
            string[] blocked = dock.PanesBlockedFromDragFloatForSmoke();
            CheckCaptureSmoke(blocked.Length == 0, "ドラッグで別ウィンドウに出せないパネルがあります：" + string.Join(",", blocked));
        }

        OpenPaneForSmoke(display, "MapLiveFloatPaneInspector");
        await SettleWindowsForSmoke();
        var inspector = _livePaneDock.FloatingWindowHosts().SingleOrDefault();
        CheckCaptureSmoke(_livePaneDock.IsFloating("Inspector") && _livePaneDock.IsShown("Inspector") &&
            inspector is { IsVisible: true }, "インスペクターを別ウィンドウで開けません。");

        // 別ウィンドウを残したまま、閉じていたパネルを本体へ戻せる。
        _livePaneDock.SetShown(TimelinePane, false);
        OpenPaneForSmoke(display, "MapLiveShowPane" + TimelinePane);
        await SettleWindowsForSmoke();
        CheckCaptureSmoke(_livePaneDock.IsShown(TimelinePane) && !_livePaneDock.IsFloating(TimelinePane) &&
            _livePaneDock.IsFloating("Inspector"), "別ウィンドウがある状態で閉じたパネルを本体へ戻せません。");

        // 本体のパネルを全部閉じて別ウィンドウだけにしても、本体へパネルを戻せる。
        foreach (string id in new[] { "Processes", "Graph", TimelinePane })
        {
            _livePaneDock.SetShown(id, false);
        }
        await SettleWindowsForSmoke();
        OpenPaneForSmoke(display, "MapLiveShowPaneGraph");
        await WaitForTopLevelForSmoke(_liveGraphHost, window => ReferenceEquals(window, this));
        CheckCaptureSmoke(_livePaneDock.IsShown("Graph") && !_livePaneDock.IsFloating("Graph") &&
            _livePaneDock.IsFloating("Inspector") && ReferenceEquals(TopLevel.GetTopLevel(_liveGraphHost), this),
            "別ウィンドウだけが残った状態から、本体へパネルを戻せません。");
        OpenPaneForSmoke(display, "MapLiveShowPaneProcesses");
        OpenPaneForSmoke(display, "MapLiveShowPane" + TimelinePane);
        await SettleWindowsForSmoke();
        CheckCaptureSmoke(_livePaneDock.IsShown("Processes") && _livePaneDock.IsShown(TimelinePane),
            "別ウィンドウがある状態で、本体へ続けてパネルを戻せません。");

        SaveWorkspace(replay: false);
        CheckCaptureSmoke(CommunicationMapSettings.Load(OrganizationPath).LiveWorkspace?.Contains("Inspector") == true,
            "別ウィンドウのパネルが保存した配置から消えました。");

        await VerifyFloatingGraphAcrossModesForSmoke(display);

        OpenPaneForSmoke(display, "MapLiveFloatPaneInspector");
        await SettleWindowsForSmoke();
        CheckCaptureSmoke(!_livePaneDock.IsFloating("Inspector") && _livePaneDock.IsShown("Inspector") &&
            _livePaneDock.FloatingWindowHosts().Length == 0, "別ウィンドウのパネルを元の画面に戻せません。");

        // 利用者が別ウィンドウを閉じたら、そのパネルは閉じた扱いになり保存にも残らない。
        OpenPaneForSmoke(display, "MapLiveFloatPaneInspector");
        await SettleWindowsForSmoke();
        _livePaneDock.FloatingWindowHosts().Single().Close();
        await SettleWindowsForSmoke();
        CheckCaptureSmoke(!_livePaneDock.IsShown("Inspector") && _livePaneDock.FloatingWindowHosts().Length == 0 &&
            CommunicationMapSettings.Load(OrganizationPath).LiveWorkspace?.Contains("Inspector") == false,
            "別ウィンドウを閉じたパネルが閉じた扱いになりません。");

        // 親ウィンドウを閉じると Avalonia は別ウィンドウを先に閉じ、その後で親の終了処理が動く。
        // この順番でも、別ウィンドウのパネルを閉じた扱いにせず終了時の配置に残す。
        OpenPaneForSmoke(display, "MapLiveFloatPaneInspector");
        await SettleWindowsForSmoke();
        _livePaneDock.FloatingWindowHosts().Single().Close();
        _livePaneDock.BeginShutdown();
        await SettleWindowsForSmoke();
        CheckCaptureSmoke(_livePaneDock.Snapshot().Contains("Inspector"),
            "親ウィンドウを閉じたときに、別ウィンドウのパネルが終了時の配置から消えました。");
        _livePaneDock.EndShutdownForSmoke();

        // 初期化では別ウィンドウも閉じて、既定の配置に戻す。
        OpenPaneForSmoke(display, "MapLiveFloatPaneProcesses");
        await SettleWindowsForSmoke();
        OpenPaneForSmoke(display, "MapLiveResetPanes");
        await SettleWindowsForSmoke();
        CheckCaptureSmoke(_livePaneDock.FloatingWindowHosts().Length == 0 && _livePaneDock.IsShown("Processes") &&
            _livePaneDock.IsShown("Inspector") && _livePaneDock.IsShown("Graph") && _livePaneDock.IsShown(TimelinePane),
            "初期化で別ウィンドウが残るか、既定の配置に戻りません。");
    }

    /// @brief ライブと再生で共有する図を別ウィンドウに出しても、画面の切り替えで行き来できることを確認する。
    private async Task VerifyFloatingGraphAcrossModesForSmoke(Button display)
    {
        OpenPaneForSmoke(display, "MapLiveFloatPaneGraph");
        await SettleWindowsForSmoke();
        await WaitForTopLevelForSmoke(_liveGraphHost, window => window is not null && !ReferenceEquals(window, this));
        var graphWindow = _livePaneDock.FloatingWindowHosts().SingleOrDefault(window =>
            ReferenceEquals(TopLevel.GetTopLevel(_liveGraphHost), window));
        CheckCaptureSmoke(_livePaneDock.IsFloating("Graph") && graphWindow is { IsVisible: true },
            $"通信トポロジーを別ウィンドウで開けません。floating={_livePaneDock.IsFloating("Graph")} windows={_livePaneDock.FloatingWindowHosts().Length} " +
            $"visible={string.Join(",", _livePaneDock.FloatingWindowHosts().Select(w => w.IsVisible))} top={TopLevel.GetTopLevel(_liveGraphHost)?.GetType().Name ?? "null"} parent={_liveGraphHost.Parent?.GetType().Name ?? "null"}");

        SetReplayVisible(true);
        await SettleWindowsForSmoke();
        CheckCaptureSmoke(_livePaneDock.FloatingWindowHosts().All(window => !window.IsVisible) &&
            ReferenceEquals(_replayGraphHost.Child, _graphPane), "再生に切り替えてもライブの別ウィンドウが残るか、図が移りません。");

        SetReplayVisible(false);
        await SettleWindowsForSmoke();
        CheckCaptureSmoke(graphWindow!.IsVisible && ReferenceEquals(_liveGraphHost.Child, _graphPane) &&
            ReferenceEquals(TopLevel.GetTopLevel(_liveGraphHost), graphWindow), "ライブに戻っても別ウィンドウの図が表示されません。");

        OpenPaneForSmoke(display, "MapLiveFloatPaneGraph");
        await SettleWindowsForSmoke();
        await WaitForTopLevelForSmoke(_liveGraphHost, window => ReferenceEquals(window, this));
        CheckCaptureSmoke(!_livePaneDock.IsFloating("Graph") && _livePaneDock.IsShown("Graph") &&
            ReferenceEquals(TopLevel.GetTopLevel(_liveGraphHost), this), "通信トポロジーを元の画面に戻せません。");
    }

    private Control FindInspectorContentForSmoke() => _livePaneDock.PaneContent("Inspector");

    /// @brief 別ウィンドウは描画のときに中身を作るため、部品が目的のウィンドウに載るまで待つ。
    private static async Task WaitForTopLevelForSmoke(Control control, Func<TopLevel?, bool> expected)
    {
        for (int attempt = 0; attempt < 80 && !expected(TopLevel.GetTopLevel(control)); attempt++)
        {
            await Task.Delay(25);
        }
    }

    /// @brief Dock がウィンドウを開閉して部品を作り直すまで待つ。
    private static async Task SettleWindowsForSmoke()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }
}
#endif
