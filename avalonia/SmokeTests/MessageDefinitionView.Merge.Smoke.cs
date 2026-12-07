#if KAWATTAYO_SMOKE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private static async Task VerifyMergeDefinitionsForSmoke(string fixture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "message-definition-merge")).FullName;
        MessageFormat Type(string name, int bits) => new()
        {
            Name = name, IsStructure = true, Fields = [new MessageField { Name = "id", Bits = bits }]
        };
        var left = Type("headerA", 8);
        var duplicate = Type("headerB", 8);
        var different = Type("headerC", 16);
        var consumer = new MessageFormat
        {
            Name = "status",
            Fields = [new MessageField { Name = "header", Kind = "Struct", Structure = "headerB" }]
        };
        new MessageLibrary([left, duplicate, different, consumer], [],
            [new MessageGroup("headers", ["headerA", "headerB", "headerC"])]).Save(folder);
        var host = new MessageDefinitionWindow(folder) { Width = 1120, Height = 740 };
        var view = host.View;
        host.Show();
        try
        {
            await view.Ready;
            view.SelectDefinition("headerA");
            await Settle();
            var equalDialog = await OpenMerge("headerB");
            Require(equalDialog.Title == "定義の統合", "名前以外が同じ共通型を通常統合として扱う");
            Keep(equalDialog, "headerA");
            Click(equalDialog, "MessageDefinitionMergeConfirm");
            await Settle();
            Require(view._definitions.Single(item => item.Name == "status").Fields[0].Structure == "headerA" &&
                view._definitions.All(item => item.Name != "headerB"), "通常統合で共通型の参照を書き換える");
            view.Undo();
            Require(view._definitions.Single(item => item.Name == "status").Fields[0].Structure == "headerB" &&
                view._definitions.Any(item => item.Name == "headerB"), "1回の取り消しで参照と項目を元に戻す");
            view.Redo();

            view.SelectDefinition("headerA");
            await Settle();
            var forceDialog = await OpenMerge("headerC");
            Require(forceDialog.Title == "定義の内容が異なります" &&
                forceDialog.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                    block.Text?.Contains("bits", StringComparison.OrdinalIgnoreCase) == true &&
                    block.Text.Contains("8") && block.Text.Contains("16")), "差分ダイアログに項目の値の違いを表示する");
            forceDialog.Close(false);
            await Settle();
            Require(view._definitions.Any(item => item.Name == "headerA"), "取り消しでは定義を変更しない");

            // もう一度押すと選択解除になるため、統合対象を一度リセットする。
            view.SelectItem(view._definitions.Single(item => item.Name == "headerA"));
            forceDialog = await OpenMerge("headerC");
            Keep(forceDialog, "headerC");
            Click(forceDialog, "MessageDefinitionMergeConfirm");
            await Settle();
            Require(await view.Save(), "強制統合した定義集を保存できる");
            MessageLibrary library = MessageLibrary.Load(folder);
            Require(library.Find("headerA") is null && library.Find("headerC").Fields[0].Bits == 16 &&
                library.Find("status").Fields[0].Structure == "headerC" &&
                library.Groups.Single().Items.SequenceEqual(["headerC"]), "選んだ型の内容、参照、グループにそろえて保存する");
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }

        async Task<Window> OpenMerge(string name)
        {
            var row = view._listRows.Single(entry => entry.Item?.Name == name).Row;
            var at = row.TranslatePoint(new Point(3, 3), host)!.Value;
            row.RaiseEvent(new PointerPressedEventArgs(row, new Pointer(101, PointerType.Mouse, true), host,
                at, 0, DiagramLeftDown, KeyModifiers.Control));
            view._listRows.Single(entry => entry.Item?.Name == name).Row.ContextMenu!.Open(row);
            var menu = row.ContextMenu!;
            var merge = menu.Items.OfType<MenuItem>().Single(entry =>
                AutomationProperties.GetAutomationId(entry) == "MessageDefinitionMerge");
            Require(merge.IsEnabled, "Ctrl＋クリックで複数選択して統合メニューを開く");
            menu.Close();
            merge.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Settle();
            return ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Windows.Single(window =>
                window.Title is "定義の統合" or "定義の内容が異なります");
        }

        static void Keep(Window dialog, string name)
        {
            var picker = dialog.GetVisualDescendants().OfType<ComboBox>().Single(combo =>
                AutomationProperties.GetAutomationId(combo) == "MessageDefinitionMergeKeep");
            picker.SelectedItem = picker.Items.OfType<string>().Single(item => item.EndsWith(name, StringComparison.Ordinal));
        }
    }
}
#endif
