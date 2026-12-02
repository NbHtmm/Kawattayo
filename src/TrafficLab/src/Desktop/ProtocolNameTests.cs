using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace TrafficLab;

internal static class ProtocolNameTests
{
    internal static List<MessageFormat> Sample()
    {
        var definitions = ProtocolDocumentTests.Sample();
        var status = definitions.Single(f => f.Name == "status");
        status.Names = new("状態報告", "Status Report", "StatusReport", "例: 種別1はUTF-8、種別2は100ビット。\nコメント終端テスト */");
        status.Fields.Single(f => f.Name == "text").Names = new("受信内容", "Receive Content", "Rcv", "受信した共通構造");
        var clock = definitions.Single(f => f.Name == "packedClock");
        clock.Names = new("時刻", "Packed Clock", "PackedClock", "時・分・秒をビット詰めする共通構造");
        clock.Fields.Single(f => f.Name == "hour").Names = new("時", "Hour", "Hour", "0–23");
        return definitions;
    }

    internal static void Run()
    {
        var sample = Sample();
        string json = ProtocolDocument.Write(sample);
        Expect(json.Contains("\"version\": 2") && json.Contains("状態報告"), "v2 Japanese JSON");
        Expect(ProtocolDocument.Write(ProtocolDocument.Parse(Format.Utf8.GetBytes(json))) == json, "metadata round trip");
        var dictionary = NameDictionary.Parse("japanese,english\r\n\"受信\",\"Receive\"\r\n\"型\",\"Type, Format\"\r\n", false);
        var aliases = NameDictionary.Parse("english,code\r\nReceive,Rcv\r\n", true);
        Expect(NameDictionary.Parse(dictionary.ToCsv(false), false).Exact("型") == "Type, Format", "quoted CSV");
        Expect(aliases.MakeCode("Receive Buffer") == "RcvBuffer", "abbreviation");
        var phrases = NameDictionary.Parse("english,code\nReceive,Rcv\nReceive Buffer,RcvBuf\n", true);
        Expect(phrases.MakeCode("Receive Buffer Length") == "RcvBufLength", "longest English abbreviation");
        var special = NameDictionary.Parse("japanese,english\n受信,Receive\nバッファ,Buffer\n受信バッファ,Input Queue\n長,Length\n受信バッファ長,Inbound Capacity\n", false);
        Expect(special.TranslateKnown("受信バッファ長") == "Inbound Capacity" &&
            special.TranslateKnown("受信バッファ") == "Input Queue", "whole and longest Japanese terms");
        Expect(NameDictionary.Technical.TranslateKnown("受信バッファ") == "Receive Buffer", "dictionary fallback");
        var terms = dictionary.PreferredTerms("受信した時の識別子");
        Expect(terms.SequenceEqual(new[] { "Receive" }) &&
            NameDictionary.VerifyTerms("receive Identifier", terms) == "Receive Identifier" &&
            NameDictionary.VerifyTerms("Identifier", terms) == null, "preferred technical names");
        var row = new NamedRow("sample", "フィールド", "受信バッファ", null);
        Expect(ProtocolNameEditor.FillKnown(row, "", "Custom Label", "MyCode", dictionary, aliases) == ("Custom Label", "MyCode"),
            "manual values retained");
        var fields = sample.Single(f => f.Name == "status").Fields;
        fields[0].Names = new(null, null, "Rcv", null);
        try { _ = new NamedCodeGenerator(sample, ProtocolDocument.Resolve(sample)); }
        catch (InvalidDataException ex) when (ex.Message.Contains("status.kind") && ex.Message.Contains("status.text")) { return; }
        throw new InvalidOperationException("An identifier collision was not reported.");
    }

    internal static void RunEditor()
    {
        using var designer = new FormatDesigner(false);
        designer.LoadFormats(Sample());
        Expect(ProtocolDocument.Write(designer.Snapshot()) == ProtocolDocument.Write(Sample()), "editor retains v2 metadata");
        using var editor = new ProtocolNameEditor([new("sample", "フィールド", "受信", new("受信", "Receive", "Rcv", "確認用"))]);
        Expect(editor.Controls.Count != 0, "name editor opens");
    }

    internal static void RunTranslationReview()
    {
        const System.Reflection.BindingFlags flags =
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        using var designer = new FormatDesigner(false);
        var sample = Sample();
        designer.LoadFormats(sample);
        var review = (TranslationReview)typeof(FormatDesigner).GetField("translationReview", flags).GetValue(designer);
        var list = (DataGridView)typeof(FormatDesigner).GetField("fields", flags).GetValue(designer);
        string before = ProtocolDocument.Write(designer.Snapshot());
        var status = sample.Single(f => f.Name == "status").Names;
        var rows = new[] {
            new NamedRow("status", "メッセージ", "status", status, "type:status"),
            new NamedRow("next", "フィールド", "next", new("次の値", "Old Value", null, null), "field:next"),
            new NamedRow("changed", "フィールド", "changed", new("前の値", null, null, null), "field:changed")
        };
        var received = new System.Threading.Tasks.TaskCompletionSource<string[]>();
        var work = review.Start(rows.Select(r => new TranslationReview.Input(r.ReviewKey, r.Input, r.Names?.English ?? "", [])).ToArray(),
            _ => System.Threading.Tasks.Task.CompletedTask, (_, _) => received.Task);
        Expect(review.Running && !work.IsCompleted && list.Rows.Cast<DataGridViewRow>().Any(r => Equals(r.Cells[12].Value, "翻訳中")),
            "request runs without blocking and marks the format list");
        using (var editing = new ProtocolNameEditor(rows, review))
        {
            var grid = (DataGridView)typeof(ProtocolNameEditor).GetField("grid", flags).GetValue(editing);
            grid.Rows[2].Cells[2].Value = "別の値";
            grid.Rows[2].Cells[5].Value = "試験中も編集可能";
        }
        Expect(review.Running, "request survives leaving the names editor");
        received.SetResult(["New Status Report", "Next Value", "Stale Value"]);
        for (int i = 0; !work.IsCompleted && i < 100; i++)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Expect(work.IsCompletedSuccessfully && !review.Running, "request completes asynchronously");
        Expect(list.Columns[12].Visible && list.Rows.Cast<DataGridViewRow>().Any(r => Equals(r.Cells[12].Value, "未確定")),
            "format list displays pending marker");
        Expect(ProtocolDocument.Write(designer.Snapshot()) == before, "unconfirmed candidates never change the definition");
        using var editor = new ProtocolNameEditor(rows, review);
        var names = (DataGridView)typeof(ProtocolNameEditor).GetField("grid", flags).GetValue(editor);
        var accept = (Button)typeof(ProtocolNameEditor).GetField("accept", flags).GetValue(editor);
        var reject = (Button)typeof(ProtocolNameEditor).GetField("reject", flags).GetValue(editor);
        var acceptAll = (Button)typeof(ProtocolNameEditor).GetField("acceptAll", flags).GetValue(editor);
        editor.Show();
        names.CurrentCell = names.Rows[0].Cells[3];
        Expect(accept.Enabled && reject.Enabled && acceptAll.Enabled && Equals(names.Rows[0].Cells[6].Value, "New Status Report") &&
            !names.Rows[0].Cells[6].Style.BackColor.IsEmpty && names.Rows[2].Cells[6].Value == null,
            "yellow candidate and three review actions; stale result discarded");
        reject.PerformClick();
        Expect(Equals(names.Rows[0].Cells[3].Value, status.English) && names.Rows[0].Cells[6].Value == null && !list.Columns[12].Visible,
            "reject keeps confirmed value and clears the marker");
        acceptAll.PerformClick();
        Expect(Equals(names.Rows[1].Cells[3].Value, "Next Value") && Equals(names.Rows[1].Cells[4].Value, "OldValue") &&
            names.Rows[1].Cells[6].Value == null && !acceptAll.Enabled, "bulk accept pins the old generated identifier");
        names.Rows[1].Cells[3].Value = "Manual Correction";
        Expect(Equals(names.Rows[1].Cells[3].Value, "Manual Correction"), "accepted English is editable");
        review.Start([new("type:status", rows[0].Input, status.English, [])],
            _ => System.Threading.Tasks.Task.CompletedTask,
            (_, _) => System.Threading.Tasks.Task.FromException<string[]>(new TranslationResponseException("不正な形式", "モデルからのテキスト")))
            .GetAwaiter().GetResult();
        var failedCell = names.Rows[0].Cells[3];
        Expect(Equals(failedCell.Value, status.English) && names.ShowCellToolTips &&
            failedCell.Style.BackColor == System.Drawing.Color.FromArgb(241, 177, 181) &&
            failedCell.ToolTipText.Contains("AI生成に失敗") && failedCell.ToolTipText.Contains("モデルからのテキスト") &&
            Equals(names.Rows[0].Cells[7].Value, "翻訳失敗") &&
            list.Rows.Cast<DataGridViewRow>().Any(r => Equals(r.Cells[12].Value, "翻訳失敗")),
            "failed English uses a red background and reply tooltip without changing the confirmed English");
        names.Rows[0].Cells[3].Value = "Manually Fixed";
        Expect(failedCell.ToolTipText == "" && failedCell.Style.BackColor.IsEmpty,
            "manual edit clears error state");
        editor.Close();
        var resetResponse = new System.Threading.Tasks.TaskCompletionSource<string[]>();
        var resetWork = review.Start([new("type:status", rows[0].Input, status.English, [])],
            _ => System.Threading.Tasks.Task.CompletedTask, (_, _) => resetResponse.Task);
        designer.LoadFormats(sample);
        resetResponse.SetResult(["Old Request"]);
        for (int i = 0; !resetWork.IsCompleted && i < 100; i++)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Expect(resetWork.IsCompletedSuccessfully && !list.Columns[12].Visible, "JSON replacement drops old results");
    }

    internal static void RunLocal(string path)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(155));
        var models = LocalNameTranslator.FindModels(deadline.Token).GetAwaiter().GetResult();
        Expect(models.Length > 0, "installed local model discovered");
        const string input = "受信直後の異常判定";
        var terms = NameDictionary.Technical.PreferredTerms(input);
        string[] translations = LocalNameTranslator.Translate(models[0], [(input, terms), ("未確定の稼働状態", [])], deadline.Token)
            .GetAwaiter().GetResult();
        string grounded = NameDictionary.VerifyTerms(translations[0], terms), ordinary = NameDictionary.VerifyTerms(translations[1], []);
        Expect(grounded != null && grounded.Contains("Receive", StringComparison.Ordinal) && ordinary != null, "actual local translation with and without glossary");
        File.WriteAllText(path, $"PASS: {models[0]}\n{grounded}\n{ordinary}\n", Format.Utf8);
    }

    private static void Expect(bool condition, string note)
    {
        if (!condition) throw new InvalidOperationException("Protocol names: " + note);
    }
}
