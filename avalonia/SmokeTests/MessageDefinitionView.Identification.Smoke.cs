#if KAWATTAYO_SMOKE
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private static async Task VerifyInheritedRangesForSmoke(string fixture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "inherited-ranges")).FullName;
        var common = new MessageFormat { Name = "common", IsStructure = true,
            Fields = [new() { Name = "fixedRange", IsHeader = true }, new() { Name = "localRange" }] };
        var wrapper = new MessageFormat { Name = "wrapper", IsStructure = true,
            Fields = [new() { Name = "inside", Kind = "Struct", Structure = "common" }] };
        var message = new MessageFormat { Name = "packet",
            Fields = [new() { Name = "box", Kind = "Struct", Structure = "wrapper" }] };
        new MessageLibrary([common, wrapper, message],
            [new CaptureMessageRule("packet", null, null, null, [new("box.inside.fixedRange", "4")])]).Save(folder);
        var host = new MessageDefinitionWindow(folder);
        var view = host.View;
        host.Show();
        try
        {
            await view.Ready;
            view.SelectDefinition("common");
            view.SetNumericRangesVisible(true);
            await Settle();
            Require(!view._fieldRows.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "ヘッダ") &&
                view._fieldRows.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "識別"), "項目表はヘッダの列を出さず、識別は残す");
            view._rows[0].MinByteCount.Text = "0";
            view._rows[0].MaxByteCount.Text = "12";
            await Settle();
            view.SelectDefinition("packet");

            async Task OpenInner()
            {
                await Settle();
                var row = view._rows[0];
                if (!row.InnerHost.IsVisible) row.Inner.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Settle();
            }

            await OpenInner();
            const string inherited = "box の値域 inside.fixedRange の最大値";
            const string localMin = "box の値域 inside.localRange の最小値";
            const string localMax = "box の値域 inside.localRange の最大値";
            Require(view.FindBox(inherited) is null && view._rows[0].InnerHost.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text == "0 ～ 12（継承）"), "下位で指定した値域はメッセージで編集できない");
            view.FindBox(localMin)!.Text = "1";
            await Settle();
            Require(!await view.Save(), "上位で指定する値域は最小・最大の両方を検査する");
            view.FindBox(localMax)!.Text = "7";
            await Settle();
            Require(await view.Save(), "継承値域と上位の個別値域を合わせて保存できる");
            await view.Reload();
            view.SelectDefinition("packet");
            await OpenInner();
            Require(view.FindBox(inherited) is null && view.FindBox(localMax)?.Text == "7", "再読込でも設定元が維持される");

            view.SelectDefinition("wrapper");
            await OpenInner();
            view.FindBox("inside の値域 localRange の最小値")!.Text = "0";
            await Settle();
            view.FindBox("inside の値域 localRange の最大値")!.Text = "9";
            await Settle();
            Require(view._current!.Fields[0].Ranges?.GetValueOrDefault("localRange") is { MinValue: "0", MaxValue: "9" },
                "中間の共通型に値域を指定できる");
            view.SelectDefinition("packet");
            await OpenInner();
            Require(!await view.Save() && view.FindBox(localMax) is null, "下位で値域を設定した時点で上位の重複を検出する");
            view._rows[0].InnerHost.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "上位の指定を削除"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Require(await view.Save(), "上位の重複を消すと下位を継承して保存できる");
            Require(Match(folder, [4, 3]) == "packet" && Match(folder, [5, 3]) is null,
                "ヘッダ列がなくても従来の照合条件は保存・再読込後に機能する");
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }
    }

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