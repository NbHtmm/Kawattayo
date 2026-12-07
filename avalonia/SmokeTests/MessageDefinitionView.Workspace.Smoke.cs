#if KAWATTAYO_SMOKE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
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
            view.SelectDefinition("要求");
            view._tabs.SelectedItem = view._diagramTab;
            view.ToggleReferenceGraph(true);
            await Settle();
            var target = view._referenceGraph!.GetVisualDescendants().OfType<Button>()
                .Single(button => (AutomationProperties.GetName(button) ?? "").Contains("共通ヘッダ"));
            SaveDiagramScreenshot(host, fixture, "message-reference-graph.png");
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
            Require(view._besidePane.IsVisible && view._referencePane.IsVisible && beside.InDiagram &&
                originalField.Structure == fork.Name && view._definitions.Single(item => item.Name == "応答").Fields[0].Structure == common.Name,
                "選んだ項目だけを複製先に切り替え、同じウィンドウに並べる");
            string nested = fork.Fields[0].Structure!;
            Require(nested != leaf.Name, "複製した共通型は、その先の共通型も独立させる");
            view._showList = false;
            view.ApplySections();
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
            Click(view, "MessageDefinitionCloseBeside");
            Click(view, "MessageDefinitionCloseReferenceGraph");
            Require(!view._besidePane.IsVisible && !view._referencePane.IsVisible && view.DetachedViews.Count == 0,
                "横に並べたパネルを閉じられる");
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }
    }
}
#endif
