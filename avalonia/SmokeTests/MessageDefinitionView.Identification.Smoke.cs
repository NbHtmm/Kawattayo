#if KAWATTAYO_SMOKE
using Avalonia.Controls;
using Avalonia.Interactivity;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private static async Task VerifyIdentificationForSmoke(string fixture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "field-identification")).FullName;
        var header = new MessageFormat { Name = "header", IsStructure = true,
            Fields = [new() { Name = "id" }, new() { Name = "sequence" }] };
        var message = new MessageFormat { Name = "message",
            Fields = [new() { Name = "h", Kind = "Struct", Structure = "header" }, new() { Name = "tail" }] };
        new MessageLibrary([header, message], []).Save(folder);
        var host = new MessageDefinitionWindow(folder);
        var view = host.View;
        host.Show();
        try
        {
            await view.Ready;
            view.SelectDefinition("header");
            view._rows[0].Identify.IsChecked = true;
            await Settle();
            Require(view._rows[1].Identify.IsChecked == false, "シーケンス番号は識別に含めない");
            view.SelectDefinition("message");
            await Settle();
            var inherited = view._rows[0];
            Require(inherited.Identify.IsChecked is null && !inherited.Identify.IsEnabled,
                "共通へッダの一部だけを指定すると参照側を解除できない混在表示にする");
            Require(view._problem.Text?.Contains("h.id") == true && !await view.Save(),
                "埋め込み先で識別用の固定値が未入力なら保存を止める");
            inherited.Inner.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            view.FindBox("h の中の値 id")!.Text = "0x12";
            await Settle();
            Require(!view._problem.IsVisible && await view.Save(), "共通ヘッダの識別値をメッセージごとに設定して保存する");
            Require(Match(folder, [0x12, 0, 0]) == "message" && Match(folder, [0x12, 0x99, 0]) == "message" &&
                Match(folder, [0x13, 0x99, 0]) is null, "固定値は照合するがシーケンス番号の違いは無視する");
            await view.Reload();
            view.SelectDefinition("header");
            await Settle();
            Require(view._rows[0].Identify.IsChecked == true, "チェックが再読込後も残る");
            view._rows[0].Identify.IsChecked = false;
            view.SelectDefinition("message");
            await Settle();
            Require(view._rows[0].Identify.IsChecked == false && await view.Save() && Match(folder, [0x12, 0, 0]) is null,
                "共通型で指定を外すと参照元と通信マップに反映する");
            view._rows[1].Identify.IsChecked = true;
            await Settle();
            Require(!await view.Save() && view._problem.Text?.Contains("tail") == true, "直接チェックした項目も固定値を必須にする");
            view._rows[1].Default.Text = "3";
            await Settle();
            Require(await view.Save() && Match(folder, [0xFF, 0, 3]) == "message" &&
                Match(folder, [0xFF, 0, 4]) is null, "項目表の固定値だけで登録できる");
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }
    }
}
#endif