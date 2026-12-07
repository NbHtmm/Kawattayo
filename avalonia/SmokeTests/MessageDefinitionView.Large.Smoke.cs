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
        new MessageLibrary([large, sized], []).Save(path);
        var host = new MessageDefinitionWindow(path);
        var view = host.View;
        host.Show();
        try
        {
            await view.Ready;
            await WaitForDefinitionControl(view, "MessageDefinitionAddMessage");
            view.SelectDefinition("large");
            var repeatCount = view._rows.Single(row => row.Field.Name == "samples7").Count;
            repeatCount.Focus();
            repeatCount.SelectAll();
            repeatCount.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = "1201" });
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

            view.SelectDefinition("sized");
            view._rows.Single(row => row.Field.Name == "size").Size.Text = "8";
            await Settle();
            Require(!await view.Save() && view._problem.Text?.Contains("8 ビット") == true &&
                MessageLibrary.Load(path).Find("sized").Fields[0].Bits == 16,
                "サイズが8ビットに入らない場合は理由を表示し、保存済み定義を上書きしない");
            view._rows.Single(row => row.Field.Name == "size").Size.Text = "16";
            await Settle();
            Require(await view.Save(), "サイズ欄を16ビットに戻せば保存できる");
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }
    }
}
#endif
