#if KAWATTAYO_SMOKE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief 再生の同じ図をドックで組み替え、閉じた状態とパケット位置を別々に保持する。
    private async Task VerifyReplayPaneDockForSmoke()
    {
        var surface = FindReplayControl<DockControl>("MapReplayPaneDock");
        var graph = FindDockToolOwner(surface.Layout!, "Graph");
        var zoom = FindReplayControl<Border>("MapGraphCornerControls");
        var corner = zoom.TranslatePoint(default, _graphPane);
        CheckCaptureSmoke(corner is { } point && point.X > _graphPane.Bounds.Width / 2 &&
            point.Y > _graphPane.Bounds.Height / 2 && zoom.Bounds.Height <= 35,
            "拡大縮小は図の右下に小さく重ねる必要があります。");
        CheckCaptureSmoke(graph.GripMode == GripMode.Hidden &&
            FindDockToolOwner(surface.Layout!, "Packets").GripMode == GripMode.Visible,
            "単独の通信図だけネイティブ見出しを省く必要があります。");
        var display = FindMapDockControl<Button>("MapDisplayMenu");
        OpenPaneForSmoke(display, "MapReplayToggleGraphGrip");
        CheckCaptureSmoke(graph.GripMode == GripMode.Visible, "配置変更用に図の見出しを表示できません。");
        OpenPaneForSmoke(display, "MapReplayToggleGraphGrip");
        CheckCaptureSmoke(graph.GripMode == GripMode.Hidden, "図の見出しを隠せません。");
        var packets = FindDockToolOwner(surface.Layout!, "Packets");
        var graphTool = graph.VisibleDockables!.Single();
        var packetTool = packets.VisibleDockables!.Single();
        int selected = _packetReplay.PacketIndex;
        surface.Factory!.MoveDockable(graph, packets, graphTool, packetTool);
        var moved = _packetReplay.PaneDock.Snapshot();
        CheckCaptureSmoke(HasDockTabs(moved, "Graph", "Packets"), "図をパケット一覧とタブにできません。");
        CheckCaptureSmoke(_packetReplay.PacketIndex == selected, "タブ変更でパケットの選択が失われました。");

        await WaitForReplayDockVisual("MapReplayPaneDockCloseGraph");
        await InvokeNativeCloseForSmoke(FindReplayControl<Button>("MapReplayPaneDockCloseGraph"));
        var settings = CommunicationMapSettings.Load(OrganizationPath);
        CheckCaptureSmoke(settings.ReplayWorkspace is { } layout && !layout.Contains("Graph") &&
            layout.Contains("Packets") && layout.Contains("Details"), "閉じた図の状態が保存されません。");

        SetReplayVisible(false);
        CheckCaptureSmoke(ReferenceEquals(_liveGraphHost.Child, _graphPane) && _livePaneDock.IsShown("Graph") &&
            !_packetReplay.PaneDock.IsShown("Graph"), "再生で閉じた図がライブ表示に影響しました。");

        await VerifyLivePaneDockForSmoke();
        SetReplayVisible(true);
        CheckCaptureSmoke(!_packetReplay.PaneDock.IsShown("Graph") &&
            _packetReplay.PacketIndex == selected, "画面を切り替えると図または再生位置が戻ってしまいます。");
        OpenPaneForSmoke(FindMapDockControl<Button>("MapDisplayMenu"), "MapReplayShowPaneGraph");
        CheckCaptureSmoke(_packetReplay.PaneDock.IsShown("Graph"), "表示メニューから図を戻せません。");

        OpenPaneForSmoke(FindMapDockControl<Button>("MapDisplayMenu"), "MapReplayResetPanes");
        await WaitForReplayDockVisual("MapReplayPacketList");
        CheckCaptureSmoke(FindReplayControl<ListBox>("MapReplayPacketList").SelectedIndex == selected &&
            _packetReplay.PaneDock.IsShown("Graph"), "初期化で図またはパケットの選択が失われました。");
    }

    private async Task VerifyLivePaneDockForSmoke()
    {
        var surface = FindMapDockControl<DockControl>("MapLivePaneDock");
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Loaded);
        await InvokeNativeCloseForSmoke(FindMapDockControl<Button>("MapLivePaneDockCloseInspector"));
        CheckCaptureSmoke(!_livePaneDock.IsShown("Inspector") &&
            _livePaneDock.IsShown("Processes"), "ライブのインスペクターを独立して閉じられません。");
        var settings = CommunicationMapSettings.Load(OrganizationPath);
        CheckCaptureSmoke(settings.LiveWorkspace?.Contains("Inspector") == false,
            "ライブで閉じたパネルが設定に残りません。");

        OpenPaneForSmoke(FindMapDockControl<Button>("MapDisplayMenu"), "MapLiveShowPaneInspector");
        CheckCaptureSmoke(_livePaneDock.IsShown("Inspector"), "表示メニューからインスペクターを戻せません。");

        foreach (string id in new[] { "Processes", "Graph", "Inspector", TimelinePane })
        {
            var tool = FindDockToolOwner(surface.Layout!, id).VisibleDockables!.Single();
            surface.Factory!.CloseDockable(tool);
        }
        CheckCaptureSmoke(_livePaneDock.Snapshot().IsEmpty, "全部のパネルを閉じられません。");
        OpenPaneForSmoke(FindMapDockControl<Button>("MapDisplayMenu"), "MapLiveShowPaneGraph");
        CheckCaptureSmoke(_livePaneDock.IsShown("Graph"), "空のライブ画面から図を復元できません。");
        OpenPaneForSmoke(FindMapDockControl<Button>("MapDisplayMenu"), "MapLiveResetPanes");
        await Task.Yield();
        CheckCaptureSmoke(_livePaneDock.IsShown("Graph") && _livePaneDock.IsShown("Inspector") &&
            _livePaneDock.IsShown("Processes") && _livePaneDock.IsShown(TimelinePane), "ライブの既定配置へ戻せません。");
        await VerifyPaneWindowsForSmoke();
    }

    private static async Task InvokeNativeCloseForSmoke(Button button)
    {
        var peer = ControlAutomationPeer.CreatePeerForElement(button);
        CheckCaptureSmoke(peer is IInvokeProvider, "パネルの閉じる操作を実行できません。");
        ((IInvokeProvider)peer!).Invoke();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private T FindMapDockControl<T>(string id) where T : Control => this.GetVisualDescendants().OfType<T>()
        .First(child => AutomationProperties.GetAutomationId(child) == id);

    /// @brief 表示メニューを開き、一覧（入れ子を含む）から項目を選ぶ。
    private static void OpenPaneForSmoke(Button menuButton, string id)
    {
        var menu = (MenuFlyout)menuButton.Flyout!;
        menu.ShowAt(menuButton);
        try
        {
            var item = DisplayMenuItemsForSmoke(menu).Single(child => AutomationProperties.GetAutomationId(child) == id);
            CheckCaptureSmoke(item.IsEnabled, $"表示メニューの {id} が選べません。");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        finally { menu.Hide(); }
    }

    private static IEnumerable<MenuItem> DisplayMenuItemsForSmoke(MenuFlyout menu) => menu.Items.OfType<MenuItem>()
        .SelectMany(item => item.Items.OfType<MenuItem>().Prepend(item));

    private static bool HasDockTabs(MapPaneNode root, string first, string second) =>
        (root.Panes.Contains(first) && root.Panes.Contains(second)) ||
        root.Children.Any(branch => HasDockTabs(branch, first, second));

    private static IToolDock FindDockToolOwner(IDock root, string id)
    {
        return EnumerateDockTree(root).OfType<IToolDock>()
            .Single(dock => dock.VisibleDockables?.Any(tool => tool.Id == id) == true);
    }

    private static IEnumerable<IDock> EnumerateDockTree(IDock root)
    {
        yield return root;
        foreach (var child in root.VisibleDockables?.OfType<IDock>() ?? [])
        {
            foreach (var branch in EnumerateDockTree(child))
            {
                yield return branch;
            }
        }
    }

    /// @brief Dock が次の描画フレームで部品を作るため、目的の部品が見えるまで待つ。
    private async Task WaitForReplayDockVisual(string id)
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            if (_packetReplay.Body.GetVisualDescendants().OfType<Control>()
                .Any(child => AutomationProperties.GetAutomationId(child) == id && child.IsEffectivelyVisible))
            {
                return;
            }
            await Task.Delay(25);
        }
        throw new InvalidOperationException($"再生パネルに {id} が表示されません。");
    }
}
#endif
