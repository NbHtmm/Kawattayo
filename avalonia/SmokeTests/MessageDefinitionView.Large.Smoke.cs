#if KAWATTAYO_SMOKE
using Avalonia.Controls;
using Avalonia.Input;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private static async Task VerifyLargeDefinitionForSmoke(string fixture)
    {
        string path = Directory.CreateDirectory(Path.Combine(fixture, "large-message")).FullName;
        var large = new MessageFormat
        {
            Name = "large",
            Fields = [.. Enumerable.Range(0, 8).Select(i => new MessageField
            {
                Name = $"samples{i}", Kind = "Repeat", Count = i == 7 ? 2 : 1160, Bits = 16
            }), new() { Name = "tail", Bits = 8 }]
        };
        var sized = new MessageFormat
        {
            Name = "sized",
            Fields = [new() { Name = "size", Bits = 16, Role = "Size" },
                new() { Name = "samples", Kind = "Repeat", Count = 1201, Bits = 8 }]
        };
        var variable = new MessageFormat
        {
            Name = "variable",
            Fields = [new() { Name = "len", Bits = 8 }, new() { Name = "data", Kind = "Hex", LengthFrom = "len", MaxBytes = 4 }]
        };
        var manyLayouts = new MessageFormat
        {
            Name = "manyLayouts", MaxWireBytes = 2408,
            Fields = [new() { Name = "size", Bits = 16, Role = "Size" },
                new() { Name = "first", Bits = 16 },
                new() { Name = "values", Kind = "Repeat", CountFrom = "first", MaxCount = 63 },
                new() { Name = "second", Bits = 16 },
                new() { Name = "more", Kind = "Repeat", CountFrom = "second", MaxCount = 63 }]
        };
        var alignment = new MessageFormat
        {
            Name = "alignment",
            Fields = [new() { Name = "flag", Bits = 3 }, new() { Name = "pad", Kind = "Padding", AlignmentBytes = 1 },
                new() { Name = "tail", Bits = 8 }]
        };
        var lengthMode = new MessageFormat
        {
            Name = "lengthMode",
            Fields = [new() { Name = "len", Bits = 16 }, new() { Name = "payload", Kind = "Hex", Bytes = 4 },
                new() { Name = "tail", Bits = 8 }]
        };
        new MessageLibrary([large, sized, variable, manyLayouts, alignment, lengthMode], []).Save(path);
        var host = new MessageDefinitionWindow(path);
        var view = host.View;
        host.Show();
        try
        {
            await view.Ready;
            await WaitForDefinitionControl(view, "MessageDefinitionAddMessage");
            view.SelectDefinition("large");
            var repeat = view._rows.Single(row => row.Field.Name == "samples7");
            view._tabs.SelectedItem = view._fieldsTab;
            await Settle();
            repeat.Settings.BringIntoView();
            await Settle();
            repeat.Settings.Flyout!.ShowAt(repeat.Settings);
            await Settle();
            var repeatCount = repeat.Count;
            Require(repeatCount.Focus(), "1行表示でも詳細設定を開くと回数を編集できる");
            repeatCount.SelectAll();
            repeatCount.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = "1201" });
            repeat.Settings.Flyout.Hide();
            await Settle();
            Require(await view.Save(), "サイズ欄がなくても旧8192項目と旧16 KiBを超える定義を登録できる");
            var loaded = MessageLibrary.Load(path);
            var expanded = new FormatSchema(loaded.Definitions).Expand(loaded.Find("large")).Format;
            Require(expanded.Fields.Count == 9322 && expanded.Fields[^1].Name == "tail",
                "繰り返しと末尾項目を保存・再読込したときに正しく展開する");
            var codec = new MessageCodec(expanded);
            byte[] bytes = codec.Encode(expanded.Fields.ToDictionary(field => field.Name, field => field.Name == "tail" ? "123" : "0"));
            var decoded = codec.Read(new MemoryStream(bytes, writable: false), datagram: true);
            Require(bytes.Length == 18643 && bytes[^1] == 123 && decoded.Values["tail"] == "123",
                "16 KiBを超える構造化メッセージをエンコード・デコードできる");

            view._maxWireBytes.Text = "16 GiB";
            await Settle();
            Require(await view.Save() &&
                MessageLibrary.Load(path).Find("large").MaxWireBytes == Format.MaxConfiguredMessageBytes,
                "画面で16 GiBを指定し、定義に保存して読み直せる");
            view._maxWireBytes.Text = "18 KiB";
            await Settle();
            Require(!await view.Save() && view._problem.Text?.Contains("18432") == true &&
                MessageLibrary.Load(path).Find("large").MaxWireBytes == Format.MaxConfiguredMessageBytes,
                "実際のサイズより小さい上限は保存できず、保存済み定義を保つ");
            view._maxWireBytes.Text = "19 KiB";
            await Settle();
            Require(await view.Save(), "メッセージより大きい上限に修正すれば保存できる");

            view.SelectDefinition("sized");
            view._rows.Single(row => row.Field.Name == "size").Size.Text = "8";
            await Settle();
            Require(!await view.Save() && view._problem.Text?.Contains("8 ビット") == true &&
                MessageLibrary.Load(path).Find("sized").Fields[0].Bits == 16,
                "サイズが8ビットに入らない場合は理由を表示し、保存済み定義を上書きしない");
            view._rows.Single(row => row.Field.Name == "size").Size.Text = "16";
            await Settle();
            Require(await view.Save(), "サイズ欄を16ビットに戻せば保存できる");

            view.SelectDefinition("variable");
            var variableCap = view._rows.Single(row => row.Field.Name == "len").MaxByteCount;
            Require(variableCap.Text == "4" && view._rows.Single(row => row.Field.Name == "data").MaxByteLine.IsVisible == false,
                "旧可変長の上限を参照先に引き継ぎ、可変部に値域を出さない");
            variableCap.Text = "";
            await Settle();
            Require(!await view.Save() && view._problem.Text?.Contains("値域") == true,
                "可変長の最大バイト数を空欄にすると保存できない");
            variableCap.Text = "6";
            await Settle();
            Require(await view.Save() && MessageLibrary.Load(path).Find("variable").Fields[0].MaxValue == "6",
                "可変長の上限を入力すると、保存して読み直せる");

            view.SelectDefinition("manyLayouts");
            view._rows.Single(row => row.Field.Name == "values").Count.Text = "1201";
            view._rows.Single(row => row.Field.Name == "more").Count.Text = "1201";
            await Settle();
            Require(await view.Save(), "可変回数が各1201回の定義も4096通りで保存を拒まない");
            var reopened = MessageLibrary.Load(path).Find("manyLayouts");
            Require(reopened?.Fields[2].MaxCount == 1201 && reopened.Fields[4].MaxCount == 1201,
                "両方の最大回数を変えた定義を読み直せる");

            await VerifyLengthAndPaddingEditor(view, path);
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }
    }
}
#endif
