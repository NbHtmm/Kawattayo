#if KAWATTAYO_SMOKE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Dock.Avalonia.Controls;
using Dock.Model.Core;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private static async Task CloseDefinitionPaneForSmoke(MessageDefinitionView view, string id)
    {
        await WaitForDefinitionControl(view, "MessageDefinitionDockClose" + id);
        var close = view.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetAutomationId(button) == "MessageDefinitionDockClose" + id);
        var peer = ControlAutomationPeer.CreatePeerForElement(close) as IInvokeProvider;
        Require(peer is not null, "ネイティブの×ボタンを検出できる");
        peer!.Invoke();
        await Settle();
    }

    private static async Task VerifyDefinitionDockForSmoke(MessageDefinitionView view, Window host, string fixture)
    {
        var dock = (DockControl)view._definitionDock!.Control;
        static IDockable? Tool(IDock root, string id)
        {
            foreach (var item in root.VisibleDockables ?? [])
            {
                if (item.Id == id) return item;
                if (item is IDock subtree && Tool(subtree, id) is { } found) return found;
            }
            return null;
        }

        foreach (var direction in new[] { DockOperation.Top, DockOperation.Bottom, DockOperation.Left, DockOperation.Right })
        {
            var source = Tool(dock.Layout!, ReferencePaneId)!;
            var editor = Tool(dock.Layout!, EditorPaneId)!;
            // 画面のドロップ時と同じマネージャで、方向の判定だけでなく実際の配置変更まで行う。
            var manager = ((IDockControl)dock).DockManager;
            Require(manager.ValidateDockable(source, editor.Owner!, DragAction.Move, direction, true), $"{direction} にドロップする");
            Point? graphAt = null, editorAt = null;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                await Settle();
                graphAt = view._referenceGraph!.TranslatePoint(default, dock);
                editorAt = view._definitionDock.PaneContent(EditorPaneId).TranslatePoint(default, dock);
                if (graphAt is not null && editorAt is not null) break;
            }
            Require(graphAt is not null && editorAt is not null, $"{direction} の配置後も両方のパネルを表示する（グラフ: {graphAt}; 編集: {editorAt}）");
            var graphPosition = graphAt!.Value;
            var editorPosition = editorAt!.Value;
            Require(direction switch
            {
                DockOperation.Top => graphPosition.Y < editorPosition.Y,
                DockOperation.Bottom => graphPosition.Y > editorPosition.Y,
                DockOperation.Left => graphPosition.X < editorPosition.X,
                _ => graphPosition.X > editorPosition.X
            }, $"{direction} の方向にグラフを配置する");
            Require(view._current?.Name == "要求" && view.InDiagram, "移動しても編集中の定義と表示を保つ");
            if (direction == DockOperation.Bottom) SaveDiagramScreenshot(host, fixture, "message-definition-dock-bottom.png");
        }
        var graphTab = Tool(dock.Layout!, ReferencePaneId)!;
        var editorTab = Tool(dock.Layout!, EditorPaneId)!;
        var drop = ((IDockControl)dock).DockManager;
        Require(drop.ValidateDockable(graphTab, editorTab, DragAction.Move, DockOperation.Fill, true) &&
            ReferenceEquals(graphTab.Owner, editorTab.Owner), "中央へのドロップでタブをまとめる");
        // カーソル位置の試験を終えたあと、グラフと編集画面を同時に見せる配置へ戻す。
        Require(drop.ValidateDockable(graphTab, editorTab.Owner!, DragAction.Move, DockOperation.Right, true),
            "同じタブから分割表示へ戻せる");
        await Settle();
    }

    private static async Task VerifyReferenceWorkspaceForSmoke(string fixture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "message-definition-reference-workspace")).FullName;
        var leaf = new MessageFormat { Name = "共有フラグ", IsStructure = true, Fields = [new() { Name = "flag", Bits = 8 }] };
        var common = new MessageFormat { Name = "共通ヘッダ", IsStructure = true, Fields =
            [new() { Name = "flags", Kind = "Struct", Structure = leaf.Name }] };
        MessageFormat Message(string name) => new() { Name = name, Fields =
            [new() { Name = "header", Kind = "Struct", Structure = common.Name }, new() { Name = "body", Bits = 8 }] };
        new MessageLibrary([leaf, common, Message("要求"), Message("応答")], []).Save(folder);

        var host = new MessageDefinitionWindow(folder)
        {
            Width = 1550, Height = 850, RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark
        };
        var view = host.View;
        host.Show();
        try
        {
            await view.Ready;
            await Settle();
            view.SelectDefinition("要求");
            view._tabs.SelectedItem = view._diagramTab;
            view.ToggleReferenceGraph(true);
            await Settle();
            var target = view._referenceGraph!.GetVisualDescendants().OfType<Button>()
                .Single(button => (AutomationProperties.GetName(button) ?? "").Contains("共通ヘッダ"));
            SaveDiagramScreenshot(host, fixture, "message-reference-graph.png");
            await VerifyDefinitionDockForSmoke(view, host, fixture);
            target = view._referenceGraph!.GetVisualDescendants().OfType<Button>()
                .Single(button => (AutomationProperties.GetName(button) ?? "").Contains("共通ヘッダ"));
            target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Require(view._current?.Name == common.Name && view.InDiagram, "グラフのノードから共通型の図に移動する");
            view.SelectDefinition("要求");
            await Settle();

            var originalField = view._current!.Fields[0];
            var block = view.DiagramBlock("header")!;
            var point = block.TranslatePoint(new Point(10, 10), host)!.Value;
            block.RaiseEvent(new PointerPressedEventArgs(block, new Pointer(84, PointerType.Mouse, true), host,
                point, 0, DiagramLeftDown, KeyModifiers.None, clickCount: 2));
            await Settle();
            var detached = view.DetachedViews.Single(item => !item._isBeside);
            Require(detached._current?.Name == common.Name && detached.InDiagram && view._current.Name == "要求" &&
                !view._detailLayer.IsVisible, "共通型のダブルクリックで別ウィンドウの図を開く");
            (TopLevel.GetTopLevel(detached) as Window)!.Close();
            view._tabs.SelectedItem = view._fieldsTab;
            view.OpenStructure(originalField);
            await Settle();
            Require(view._current?.Name == common.Name && ReferenceEquals(view._tabs.SelectedItem, view._fieldsTab),
                "項目の表からの移動は共通型の項目の表を開く");

            view.SelectDefinition("要求");
            view._tabs.SelectedItem = view._diagramTab;
            view.DiagramMenuItem("header", "この項目専用の共通型に複製")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Settle();
            var beside = view._besideView!;
            var fork = beside._current!;
            Require(view.PaneShown(ComparisonPaneId) && view.PaneShown(ReferencePaneId) && beside.InDiagram &&
                originalField.Structure == fork.Name && view._definitions.Single(item => item.Name == "応答").Fields[0].Structure == common.Name,
                "選んだ項目だけを複製先に切り替え、同じウィンドウに並べる");
            string nested = fork.Fields[0].Structure!;
            Require(nested != leaf.Name, "複製した共通型は、その先の共通型も独立させる");
            view.SetDefinitionPane(ListPaneId, false);
            await Settle();
            SaveDiagramScreenshot(host, fixture, "message-reference-workspace.png");

            beside.OpenStructureBeside(fork.Fields[0]);
            await Settle();
            var nestedPane = view._besideView!;
            nestedPane.EditDiagram(() => nestedPane._current!.Fields[0].Bits = 16);
            await Settle();
            Require(nestedPane._current?.Name == nested && view._definitions.Single(item => item.Name == leaf.Name).Fields[0].Bits == 8,
                "複製した依存先を変えても複製元と別メッセージは変えない");
            Require(await view.Save() && MessageLibrary.Load(folder).Find("応答").Fields[0].Structure == common.Name,
                "複製先の編集を保存し、元の参照も保つ");
            await CloseDefinitionPaneForSmoke(view, ComparisonPaneId);
            await CloseDefinitionPaneForSmoke(view, ReferencePaneId);
            Require(!view.PaneShown(ComparisonPaneId) && !view.PaneShown(ReferencePaneId) && view.PaneShown(EditorPaneId),
                "比較とグラフを個別に閉じても定義エディターを使える");
            ClickMenu(host, "MessageDefinitionDisplayMenu", "MessageDefinitionShowComparison");
            Require(view.PaneShown(ComparisonPaneId) && ReferenceEquals(view._besideView, nestedPane),
                "比較を戻すと同じ定義と表示を保つ");
            ClickMenu(host, "MessageDefinitionDisplayMenu", "MessageDefinitionResetPanes");
            Require(view.PaneShown(ListPaneId) && view.PaneShown(EditorPaneId) &&
                !view.PaneShown(ReferencePaneId) && !view.PaneShown(ComparisonPaneId),
                "表示メニューから初期配置へ戻せる");
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }
    }
}
#endif
