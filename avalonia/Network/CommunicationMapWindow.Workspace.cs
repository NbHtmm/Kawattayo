using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private const string TimelinePane = "Events";
    private readonly Border _liveGraphHost = new();
    private readonly Border _replayGraphHost = new();
    private MapPaneDock _livePaneDock = null!;
    private Control _liveWorkspace = null!;
    private Control _graphPane = null!;
    private MapPaneNode? _savedLiveWorkspace;
    private MapPaneNode? _savedReplayWorkspace;

    /// @brief 上部の開始・停止操作を固定し、ライブと再生の作業領域だけを切り替える。
    private Control BuildDockWorkspace()
    {
        _graphPane = GraphPane();
        _timeline.Background = Brushes.Transparent;
        _timeline.FontFamily = new FontFamily("Consolas, Yu Gothic UI");
        _timeline.MaxHeight = double.PositiveInfinity;
        AutomationProperties.SetAutomationId(_timeline, "MapLiveEvents");
        var main = MapPaneNode.Split("horizontal",
            MapPaneNode.Tab("Processes") with { Weight = 0.17 },
            MapPaneNode.Tab("Graph") with { Weight = 0.62 },
            MapPaneNode.Tab("Inspector") with { Weight = 0.21 });
        var defaults = MapPaneNode.Split("vertical", main with { Weight = 0.83 },
            MapPaneNode.Tab(TimelinePane) with { Weight = 0.17 });
        var saved = _preferences.LiveWorkspace;
        // 旧設定がイベント欄を非表示にしていた場合は最初の表示に引き継ぐ。
        if (saved is null && !_preferences.Display.ShowTimeline)
        {
            saved = main;
        }
        _livePaneDock = new MapPaneDock("MapLivePaneDock", [
            ("Processes", "プロセス・セット", ProcessPane()),
            ("Graph", "通信トポロジー", _liveGraphHost),
            ("Inspector", "インスペクター", DetailPane()),
            (TimelinePane, "送受信イベント（本文なし）", Card(_timeline)),
            (MockPane, MockPaneTitle, _liveMockHost)
        ], defaults, saved);
        _savedLiveWorkspace = _livePaneDock.Snapshot();
        _savedReplayWorkspace = _packetReplay.PaneDock.Snapshot();


        _livePaneDock.SaveOnClose(() => SaveWorkspace(replay: false));
        _gateways.Classes.Add("map-muted");
        _gateways.Margin = new Thickness(2, 4, 0, 0);
        var live = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_gateways, PanelDock.Bottom);
        live.Children.Add(_gateways);
        live.Children.Add(_livePaneDock.Control);
        _liveWorkspace = live;

        var shell = new DockPanel { LastChildFill = true, Margin = new Thickness(8, 5, 8, 5) };
        var commands = BuildCaptureCommands(_liveToolbar!);
        commands.Margin = new Thickness(0, 0, 0, 5);
        DockPanel.SetDock(commands, PanelDock.Top);
        shell.Children.Add(commands);
        shell.Children.Add(new Grid { Children = { live, _packetReplay.Body } });
        return shell;
    }

    private Button? _displayButton;
    private MenuFlyout? _liveDisplayMenu, _replayDisplayMenu;

    /// @brief ライブ・記録再生で共通の入口を使い、その時点の表示モードだけを一覧で操作する。
    private Button CreateDisplayMenu()
    {
        var button = new Button { Content = "表示" };
        AutomationProperties.SetAutomationId(button, "MapDisplayMenu");
        _displayButton = button;
        return button;
    }

    /// @brief 図の操作と描画は同じ部品を使い、移動先のドックだけを取り替える。
    private void ShowWorkspace(bool replay)
    {
        Border source = replay ? _liveGraphHost : _replayGraphHost;
        Border target = replay ? _replayGraphHost : _liveGraphHost;
        // 同じモードで状態表示を更新するだけなら再接続しない。
        if (!ReferenceEquals(target.Child, _graphPane))
        {
            source.Child = null;
            target.Child = _graphPane;
        }
        AttachMockEditor(replay);
        // 別ウィンドウに出したパネルも、表示中のモードの分だけを見せる。
        _livePaneDock.SetWindowsVisible(!replay);
        _packetReplay.PaneDock.SetWindowsVisible(replay);
        // 表示メニューも、表示中のモードのパネル一覧に切り替える。
        if (_displayButton is { } display)
        {
            // 各モードのパネルが揃ってから一覧を作る。以降は同じ一覧を使い回す。
            _liveDisplayMenu ??= _livePaneDock.CreateDisplayMenu("MapLive", () => SaveWorkspace(replay: false));
            _replayDisplayMenu ??= _packetReplay.PaneDock.CreateDisplayMenu("MapReplay", () => SaveWorkspace(replay: true));
            display.Flyout = replay ? _replayDisplayMenu : _liveDisplayMenu;
        }
        _liveWorkspace.IsVisible = !replay;
        _liveToolbar!.IsVisible = !replay;
        _packetReplay.Body.IsVisible = replay;
        _updateScopeHeadings?.Invoke();
    }

    /// @brief 画面を切り替える時と閉じる時に、変更された側の配置だけを保存する。
    private void SaveWorkspace(bool replay)
    {
        var current = (replay ? _packetReplay.PaneDock : _livePaneDock).Snapshot();
        var previous = replay ? _savedReplayWorkspace : _savedLiveWorkspace;
        // 同じ配置のままなら設定ファイルを書かない。
        if (current.SameLayout(previous))
        {
            return;
        }

        if (replay)
        {
            var persisted = _preferences.ReplayWorkspace;
            _preferences.ReplayWorkspace = current;
            if (PersistOrganization())
            {
                _savedReplayWorkspace = current;
            }
            else
            {
                _preferences.ReplayWorkspace = persisted;
            }
            return;
        }

        var oldWorkspace = _preferences.LiveWorkspace;
        var oldDisplay = _preferences.Display;
        _preferences.LiveWorkspace = current;
        _preferences.Display = oldDisplay with { ShowTimeline = current.Contains(TimelinePane) };
        if (PersistOrganization())
        {
            _savedLiveWorkspace = current;
        }
        else
        {
            _preferences.LiveWorkspace = oldWorkspace;
            _preferences.Display = oldDisplay;
        }
    }
}
