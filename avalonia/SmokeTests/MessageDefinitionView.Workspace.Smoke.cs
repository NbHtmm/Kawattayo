#if KAWATTAYO_SMOKE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Dock.Avalonia.Controls;
using Dock.Model.Core;
using Dock.Model.Controls;
using Dock.Settings;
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

        Require(new[] { view._save, view._undoButton, view._redoButton }.All(button =>
            button.Content is PathIcon && !string.IsNullOrEmpty(AutomationProperties.GetName(button))),
            "保存・元に戻す・やり直すを名前付きアイコンで操作できる");
        Require(view._definitionDock.PanesBlockedFromDragFloatForSmoke().Length == 0,
            "パネルも見出しのグループもウィンドウ外へドラッグできる");

        // ドックの実際のドラッグ入口へポインター操作を送り、画面外へドロップする。
        var primary = view._definitionDock.PaneContent(EditorPaneId);
        var start = await WaitForDefinitionToolGrip(dock, EditorPaneId);
        await DragDefinitionPaneForSmoke(dock, start, dock.PointToScreen(new Point(-180, 120)));
        for (int attempt = 0; attempt < 60 && !view._definitionDock.IsFloating(EditorPaneId); attempt++)
            await Settle();
        for (int attempt = 0; attempt < 60 && ReferenceEquals(TopLevel.GetTopLevel(primary), host); attempt++)
            await Settle();
        var floated = view._definitionDock.FloatingWindowHosts().Single();
        Require(ReferenceEquals(TopLevel.GetTopLevel(primary), floated) && !ReferenceEquals(floated, host) &&
            view._current?.Name == "要求" && view.InDiagram, "編集中の定義を別ウィンドウに表示する");
        var floatingDock = floated.GetVisualDescendants().OfType<DockControl>().Single();
        var undo = new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Z, KeyModifiers = KeyModifiers.Control };
        primary.RaiseEvent(undo);
        Require(undo.Handled, "外へ出した編集パネルでも Ctrl+Z を受け付ける");
        var graph = view._definitionDock.PaneContent(ReferencePaneId);
        for (int attempt = 0; attempt < 60 && (!ReferenceEquals(TopLevel.GetTopLevel(graph), host) || graph.Bounds.Width < 20); attempt++)
            await Task.Delay(25);
        var graphCenter = graph.PointToScreen(new Point(graph.Bounds.Width / 2, graph.Bounds.Height / 2));
        // 画面の大きさによっては浮いたウィンドウがドロップ先を覆うので、試験では重なりを避けて置く。
        floated.Position = new PixelPoint(graphCenter.X + 48, graphCenter.Y + 48);
        await Settle();
        var floatingGrip = await WaitForDefinitionToolGrip(floatingDock, EditorPaneId);
        await DragDefinitionPaneForSmoke(floatingDock, floatingGrip, graphCenter);
        for (int attempt = 0; attempt < 60 && !ReferenceEquals(TopLevel.GetTopLevel(primary), host); attempt++)
            await Task.Delay(25);
        Require(ReferenceEquals(TopLevel.GetTopLevel(primary), host) &&
            !view._definitionDock.IsFloating(EditorPaneId) && view._current?.Name == "要求" && view.InDiagram,
            "元へ戻したあとも表示中の定義とタブを保つ");
        // 中央ドロップでは参照グラフはタブの裏に入るので、次の試験用に再び並べて表示する。
        var redockedEditor = Tool(dock.Layout!, EditorPaneId)!;
        var redockedGraph = Tool(dock.Layout!, ReferencePaneId)!;
        if (ReferenceEquals(redockedEditor.Owner, redockedGraph.Owner))
        {
            Require(drop.ValidateDockable(redockedGraph, redockedEditor.Owner!, DragAction.Move, DockOperation.Right, true),
                "入れ直した編集パネルと参照グラフを横に並べられる");
        }
        view._definitionDock.ShowAndActivate(ReferencePaneId);
        await Settle();
    }

    private static async Task<Control> WaitForDefinitionToolGrip(DockControl dock, string id)
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            var grip = dock.GetVisualDescendants().OfType<Control>()
                .Where(control => control.IsEffectivelyVisible && control.Bounds.Width > 10 &&
                    control.GetValue(DockProperties.IsDragAreaProperty))
                .FirstOrDefault(control => control.DataContext is IDockable item &&
                    (item.Id == id || item is IToolDock group && group.ActiveDockable?.Id == id));
            if (grip is not null) return grip;
            await Task.Delay(25);
        }
        throw new InvalidOperationException($"{id}: ドッキングに使う見出しが表示されません。");
    }

    private static async Task DragDefinitionPaneForSmoke(DockControl dock, Control grip, PixelPoint destination)
    {
        var root = TopLevel.GetTopLevel(dock)!;
        var start = grip.TranslatePoint(new Point(8, grip.Bounds.Height / 2), root)!.Value;
        var end = root.PointToClient(destination);
        var pointer = new Pointer(807, PointerType.Mouse, true);
        dock.RaiseEvent(new PointerPressedEventArgs(dock, pointer, root, start, 0, DiagramLeftDown, KeyModifiers.None));
        dock.RaiseEvent(new PointerEventArgs(PointerMovedEvent, dock, pointer, root, end, 1, DiagramLeftDown, KeyModifiers.None));
        await Settle();
        dock.RaiseEvent(new PointerEventArgs(PointerMovedEvent, dock, pointer, root, end, 2, DiagramLeftDown, KeyModifiers.None));
        dock.RaiseEvent(new PointerReleasedEventArgs(dock, pointer, root, end, 3, DiagramLeftUp, KeyModifiers.None, MouseButton.Left));
        await Settle();
    }

    private static async Task VerifyReferenceWorkspaceForSmoke(string fixture)
    {
        await VerifyReferenceBridgesForSmoke(fixture);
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
            Require(view._current?.Name == "要求", "参照グラフのシングルクリックで定義を切り替えない");
            target.RaiseEvent(new TappedEventArgs(DoubleTappedEvent,
                new PointerPressedEventArgs(target, new Pointer(99, PointerType.Mouse, true), host,
                    new Point(4, 4), 0, DiagramLeftDown, KeyModifiers.None, 2)));
            await Settle();
            Require(view._current?.Name == common.Name && view.InDiagram &&
                view._referenceGraph!.GetVisualDescendants().OfType<Button>().Any(button =>
                    AutomationProperties.GetName(button) == "共通型 共通ヘッダ" &&
                    AutomationProperties.GetHelpText(button) == "表示中の定義"),
                "グラフのダブルクリックで共通型の図へ移動し、表示中の定義を強調する");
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
            view.SelectDefinition(common.Name);
            await Settle();
            var targetNode = view._referenceGraph!.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "共通型 共通ヘッダ");
            var split = targetNode.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "別の共通型に分離"));
            split.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "要求.header → 共通ヘッダ"))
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
