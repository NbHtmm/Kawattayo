#if KAWATTAYO_SMOKE
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private static async Task VerifyEnumsForSmoke(string fixture)
    {
        string path = Directory.CreateDirectory(Path.Combine(fixture, "message-enums")).FullName;
        var host = new MessageDefinitionWindow(path);
        var view = host.View;
        host.Show();
        try
        {
            await view.Ready;
            await Settle();
            var create = view._listPanel.ContextMenu!.Items.OfType<MenuItem>().Single();
            Require(Equals(create.Header, "新規作成") && create.Items.OfType<MenuItem>()
                .Select(item => item.Header).SequenceEqual(new object[] { "メッセージ", "共通型", "列挙型" }),
                "一覧の右クリックメニューに新規作成の3種類がある");
            create.Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Settle();
            Require(view._current is { IsEnum: true } && !view._diagramTab.IsVisible &&
                view.ListedLabels.Single().Contains("列挙型"), "列挙型は一覧で区別し、値の編集を開く");
            var enumType = view._current!;
            view._fieldRows.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == "列挙値の名前").Text = "Status";
            view._fieldRows.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == "列挙値の数値").Text = "0x12";
            await Settle();
            Require(await view.Save(), "列挙型単独でも保存できる");
            Require(MessageLibrary.Load(path).Definitions.Single().Fields[0] is { Name: "Status", Default: "0x12" },
                "列挙型の値をJSONから読み戻せる");

            var enumRow = view._listRows.Single(row => row.Item == enumType);
            var itemCreate = enumRow.Row.ContextMenu!.Items.OfType<MenuItem>().First();
            itemCreate.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Settle();
            var message = view._current!;
            var row = view._rows[0];
            row.Kind.SelectedItem = Kinds.Single(choice => choice.Value == "UInt:MessageId");
            await Settle();
            row = view._rows[0];
            Require(row.Settings.IsVisible && row.EnumLine.IsVisible, "メッセージIDを列挙型と紐づけられる");
            row.EnumType.SelectedItem = row.EnumType.Items.OfType<Choice>().Single(choice => choice.Value == enumType.Name);
            row.Default.Text = "Status";
            await Settle();
            Require(view.HexText().StartsWith("0000  12 ", StringComparison.Ordinal) && !view._problem.IsVisible,
                "メッセージIDを列挙名で入力して、設定したバイト値に変換する");
            view.AddBranch(row.Field);
            await Settle();
            Require(message.Fields.Single(field => field.WhenField == row.Field.Name).WhenEquals == "Status" &&
                view._fieldRows.GetVisualDescendants().OfType<ComboBox>()
                    .Any(box => AutomationProperties.GetName(box) == "列挙値を選ぶ"),
                "分岐の選択欄に列挙値を出す");
            var graph = MessageReferenceLayout.Build(view._definitions, message.Name);
            Require(graph.Edges.Any(edge => edge.Source == message.Name && edge.Target == enumType.Name && edge.Fields.Contains(row.Field.Name)),
                "参照グラフでメッセージIDが参照する列挙型が分かる");
            Require(await view.Save(), "メッセージと列挙型との参照を保存できる");
            Require(MessageLibrary.Load(path).Find(message.Name).Fields[0].EnumType == enumType.Name,
                "列挙型への参照を再読込できる");
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }
    }
}
#endif