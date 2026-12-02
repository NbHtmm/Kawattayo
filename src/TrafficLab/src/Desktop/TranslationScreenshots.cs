using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TrafficLab;

// Capture actual controls under the GUI smoke test, using sample data only.
internal static class TranslationScreenshots
{
    internal static async Task Capture(Form owner, string path)
    {
        void Save(Form window, string suffix)
        {
            window.Refresh();
            using var bmp = new Bitmap(window.Width, window.Height);
            window.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(Path.ChangeExtension(path, suffix + ".png"), ImageFormat.Png);
        }

        using (var scenario = new ScenarioEditor(StructureTests.Example(), false))
        {
            scenario.Show(owner);
            var tabs = scenario.Controls[0].Controls.OfType<TabControl>().Single();
            tabs.SelectedIndex = 1;
            Save(scenario, "sequence");
        }
        using (var builder = new MessageBuilder(ProtocolScenario.Example(false).Formats, BuilderMode.Compose, "request"))
        {
            builder.Show(owner);
            Save(builder, "builder");
        }

        using var review = new TranslationReview();
        var rows = new NamedRow[] {
            new("status", "メッセージ", "status", new("装置状態通知", "Device Status Report", "DeviceStatus", "装置の状態を相手に知らせる")),
            new("status / bufferLength", "フィールド", "bufferLength", new("受信バッファ長", null, "RcvBufLen", "受信バッファの長さ")),
            new("status / linkState", "フィールド", "linkState", new("回線状態", "Link State", "LinkState", "0: 未接続 / 1: 接続")),
            new("status / count", "フィールド", "count", new("再試行回数", null, "RetryCount", "前回リセットからの回数"))
        };
        // Split the examples into separate calls so a malformed reply can be shown beside good candidates.
        Task Translate(NamedRow[] inputs, Func<string[]> labels) =>
            review.Start(inputs.Select(r => new TranslationReview.Input(r.ReviewKey, r.Input, r.Names?.English ?? "", [])).ToArray(),
                _ => Task.CompletedTask, (_, _) => Task.FromResult(labels()));
        await Translate([rows[1], rows[3]], () => ["Receive Buffer Length", "Retry Count"]);
        await Translate([rows[2]], () => throw new TranslationResponseException(
            "訳の本文がJSONではありません。", "Here is the translation: Connection State"));
        using var names = new ProtocolNameEditor(rows, review);
        names.Show(owner);
        Save(names, "translation-review");
        using var settings = new TranslationApiEditor(new("http://127.0.0.1:11434/v1", "demo-model", "",
            "Use concise English for software labels.\nUse title case for message names."));
        settings.Show(names);
        Save(settings, "translation-settings");
        settings.Close();
        using var terms = new UnknownTermsEditor(
            [new("再同期カウンタ", "再同期"), new("折返し識別子", "折返し"), new("起動後の経過時間", "経過時間")],
            new TranslationDictionaries(), true);
        terms.Show(names);
        Save(terms, "dictionary");
    }
}
