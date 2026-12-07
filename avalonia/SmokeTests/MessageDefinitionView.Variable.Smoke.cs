#if KAWATTAYO_SMOKE
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private static async Task VerifyLengthAndPaddingEditor(MessageDefinitionView view, string path)
    {
        view.SelectDefinition("alignment");
        var padding = view._rows.Single(row => row.Field.Name == "pad");
        padding.Alignment.SelectedIndex = 2;
        await Settle();
        Require(await view.Save() && MessageLibrary.Load(path).Find("alignment").Fields[1].AlignmentBytes == 4,
            "自動予備の4バイト境界を画面で選んで保存・再読込できる");
        padding = view._rows.Single(row => row.Field.Name == "pad");
        padding.Alignment.SelectedIndex = 3;
        padding.AlignmentCount.Text = "3";
        await Settle();
        Require(await view.Save() && MessageLibrary.Load(path).Find("alignment").Fields[1].AlignmentBytes == 3,
            "自動予備の任意バイト境界を保存・再読込できる");

        view.SelectDefinition("lengthMode");
        var payload = view._rows.Single(row => row.Field.Name == "payload");
        payload.Length.SelectedIndex = 1;
        await Settle();
        Require(payload.MinByteCount.Text == "0" && payload.MaxByteCount.Text == "65535",
            "16ビットの長さ欄を選ぶと範囲を0～65535で初期化する");
        payload.MinByteCount.Text = "2";
        payload.MaxByteCount.Text = "18";
        await Settle();
        Require(await view.Save(), "長さ参照と最小値・最大値を保存する");
        var loaded = MessageLibrary.Load(path).Find("lengthMode");
        Require(loaded.Fields[1].LengthFrom == "len" && loaded.Fields[1].MinBytes == 2 && loaded.Fields[1].MaxBytes == 18,
            "長さ参照と範囲を再読込できる");

        payload = view._rows.Single(row => row.Field.Name == "payload");
        payload.Length.SelectedIndex = ((System.Collections.IList)payload.Length.ItemsSource!).Count - 1;
        payload.Terminator.Text = "0D 0A";
        await Settle();
        Require(await view.Save(), "複数バイトの終端を指定した定義も保存できる");
        loaded = MessageLibrary.Load(path).Find("lengthMode");
        Require(loaded.Fields[1].TerminatorHex == "0D0A" && loaded.Fields[1].LengthFrom is null,
            "終端方式の保存後に長さ参照を残さない");
    }
}
#endif
