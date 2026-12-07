#if KAWATTAYO_SMOKE
using Avalonia.Input;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private static async Task VerifyDiagramClipboardForSmoke(string fixture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "message-diagram-clipboard")).FullName;
        var host = new MessageDefinitionWindow(folder) { Width = 1180, Height = 780 };
        var view = host.View;
        host.Show();
        try
        {
            await view.Ready;
            await Settle();
            Click(view, "MessageDefinitionAddMessage");
            var source = view._current!;
            source.Fields.Clear();
            source.Fields.AddRange([
                new MessageField { Name = "n", Bits = 8 },
                new MessageField { Name = "body", Kind = "Hex", LengthFrom = "n" },
                new MessageField { Name = "tail", Bits = 8 }
            ]);
            view.RebuildFields();
            view.MarkChanged();
            view._tabs.SelectedItem = view._diagramTab;
            await Settle();

            view.PressBlock(host, view.DiagramBlock("n")!);
            view.ChangeDiagramSelection(source.Fields[1], KeyModifiers.Shift);
            Require(view.SelectedDiagramFields().SequenceEqual(source.Fields.Take(2)), "Shift で範囲を選択する");
            view.ChangeDiagramSelection(source.Fields[2], KeyModifiers.Control);
            Require(view.SelectedDiagramFields().Count == 3, "Ctrl で離れた項目を追加できる");
            view.ChangeDiagramSelection(source.Fields[2], KeyModifiers.Control);
            Require(view.SelectedDiagramFields().Count == 2, "Ctrl で選択中の項目を外せる");
            view.PressKey(view._diagram, Key.C, KeyModifiers.Control);

            Click(view, "MessageDefinitionAddMessage");
            var target = view._current!;
            target.Fields[0].Name = "n";
            view.RebuildFields();
            view.MarkChanged();
            view._tabs.SelectedItem = view._diagramTab;
            await Settle();
            view.PressKey(view._diagram, Key.V, KeyModifiers.Control);
            Require(target.Fields[^2].Name == "n2" && target.Fields[^1].LengthFrom == "n2" &&
                view.SelectedDiagramFields().Count == 2 && source.Fields[1].LengthFrom == "n",
                "他定義へ貼り付けるとき同名を避け、選択内の長さ参照だけを追従させる");
            view.SelectDiagramField(target.Fields[^2]);
            view.PressKey(view._diagram, Key.Delete);
            Require(target.Fields.Count == 4 && view._status.Text!.Contains("参照"),
                "単独の削除で既存項目の参照を壊さない");
            view.ChangeDiagramSelection(target.Fields[^1], KeyModifiers.Control);
            view.PressKey(view._diagram, Key.Delete);
            Require(target.Fields.Count == 2 && source.Fields.Count == 3, "図で選んだ項目だけを一括削除する");

            view.SelectDefinition(source.Name);
            view.SelectDiagramField(source.Fields[1]);
            view.PressKey(view._diagram, Key.C, KeyModifiers.Control);
            view.SelectDefinition(target.Name);
            view.PressKey(view._diagram, Key.V, KeyModifiers.Control);
            Require(target.Fields.Count == 2 && view._status.Text!.Contains("参照"),
                "他定義に貼り付けるとき、選んでいない同名項目を勝手に参照しない");
            bool saved = await view.Save();
            Require(saved, $"複数選択の編集後も定義を保存できる：{view._problem.Text} {view._status.Text}");
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }
    }
}
#endif
