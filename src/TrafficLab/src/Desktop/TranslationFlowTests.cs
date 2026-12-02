using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Windows.Forms;

namespace TrafficLab;

internal static class TranslationFlowTests
{
    internal static void Run()
    {
        var tables = new TranslationDictionaries();
        Expect(tables[DictionaryKind.General].Rows.Count() >= 80, "general starter dictionary");
        Expect(tables.Translate("受信バッファ長") == "Receive Buffer Length", "technical phrase plus general suffix");
        Expect(tables[DictionaryKind.Code].MakeCode("Receive Buffer Length") == "RcvBufLen", "abbreviation");
        Expect(tables.Translate("謎の仕様") == null, "unknown terms remain untranslated");
        tables[DictionaryKind.General] = new NameDictionary([("受信バッファ長", "Generic Label"), ("長", "Length")]);
        tables[DictionaryKind.Technical] = new NameDictionary([("受信", "Receive"), ("受信バッファ", "RX Queue")]);
        Expect(tables.Translate("受信バッファ長") == "RX Queue Length", "longest technical match has precedence");
        Expect(tables.UntranslatedSpans("受信バッファ未登録").SequenceEqual(new[] { "未登録" }), "known phrase is not split");
        Expect(tables.UnknownParts(["未", "登録", "長"]).SequenceEqual(new[] { "未", "登録" }), "only unknown terms shown");

        using var review = new TranslationReview();
        var rows = Enumerable.Range(0, 25).Select(i => new TranslationReview.Input($"r{i}", $"日本語{i}", "", [])).ToArray();
        int requests = 0;
        review.Start(rows, _ => Task.CompletedTask, (batch, _) => ++requests == 2
            ? Task.FromException<string[]>(new TranslationResponseException("訳の本文がJSONではありません。", "This is not JSON."))
            : Task.FromResult(batch.Select(_ => "Accepted Candidate").ToArray()))
            .GetAwaiter().GetResult();
        Expect(requests == 3 && review.Find("r0", "日本語0", "") == "Accepted Candidate" &&
            review.Find("r12", "日本語12", "") == null && review.Find("r24", "日本語24", "") == "Accepted Candidate" &&
            review.FindFailure("r12", "日本語12", "")?.Reply == "This is not JSON." &&
            review.FindFailure("r12", "編集後", "") == null &&
            review.Status.Contains("失敗 12 件", StringComparison.Ordinal), "invalid batch marks its own rows and later batches continue");
        review.Start([rows[12]], _ => Task.CompletedTask, (_, _) => Task.FromResult(new[] { "Retried Candidate" }))
            .GetAwaiter().GetResult();
        Expect(review.FindFailure("r12", "日本語12", "") == null &&
            review.Find("r12", "日本語12", "") == "Retried Candidate", "retry clears the failure");
        using var one = new TranslationReview();
        var terms = rows[0] with { Terms = ["Required"] };
        one.Start([terms, rows[1]], _ => Task.CompletedTask, (_, _) => Task.FromResult(new[] { "Missing glossary", "Good Label" }))
            .GetAwaiter().GetResult();
        Expect(one.FindFailure("r0", "日本語0", "")?.Reply == "Missing glossary" &&
            one.Find("r1", "日本語1", "") == "Good Label", "a glossary failure does not discard other labels");

        var local = new TranslationApiSettings("http://127.0.0.1:11434/v1", "model", "");
        Expect(local.Endpoint().AbsoluteUri == "http://127.0.0.1:11434/v1/chat/completions", "compatible API route");
        try { _ = (local with { BaseUrl = "http://example.com/v1" }).Endpoint(); }
        catch (InvalidDataException) { FakeRequest(local).GetAwaiter().GetResult(); return; }
        throw new InvalidOperationException("Remote plain HTTP was allowed.");
    }

    private static async Task FakeRequest(TranslationApiSettings local)
    {
        var custom = local with { TranslationPrompt = "Use British English.\nKeep labels short." };
        var restored = JsonSerializer.Deserialize<TranslationApiSettings>(JsonSerializer.Serialize(custom));
        var legacy = JsonSerializer.Deserialize<TranslationApiSettings>("""{"BaseUrl":"http://localhost/v1","Model":"old"}""");
        Expect(restored.EffectivePrompt == custom.TranslationPrompt && legacy.EffectivePrompt == TranslationApiSettings.DefaultPrompt,
            "custom prompt round trip and legacy settings default");
        using var http = new HttpClient(new TestHandler("""{"labels":["Map"]}""", custom.TranslationPrompt));
        string[] result = await TranslationApi.Translate(restored, [("地図", [])], CancellationToken.None, http);
        Expect(result.SequenceEqual(new[] { "Map" }), "compatible API response");
        foreach (var (body, expected) in new[] {
            ("Here is the translation: Map", "JSONではありません"),
            ("```json\n{\"labels\":[\"Map\"]}\n```", "JSONではありません"),
            ("""{"labels":["Map"],"note":"extra"}""", "配列だけ"),
            ("""{"labels":["Map"],"labels":["Other"]}""", "配列だけ"),
            ("""{"labels":"Map"}""", "配列だけ"),
            ("""{"labels":[]}""", "件数"),
            ("""{"labels":[1]}""", "文字列以外"),
            ("""{"labels":[" "]}""", "空欄")
        })
        {
            using var bad = new HttpClient(new TestHandler(body, custom.TranslationPrompt));
            try { _ = await TranslationApi.Translate(restored, [("地図", [])], CancellationToken.None, bad); }
            catch (TranslationResponseException ex) when (ex.Message.Contains(expected, StringComparison.Ordinal))
            {
                Expect(ex.Reply == body, "invalid model content is inspectable");
                continue;
            }
            throw new InvalidOperationException("Invalid translation response was accepted: " + body);
        }
    }

    private sealed class TestHandler(string reply, string prompt) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Expect(request.RequestUri.AbsolutePath == "/v1/chat/completions" && request.Headers.Authorization == null, "request route and auth");
            string body = await request.Content.ReadAsStringAsync(ct);
            Expect(body.Contains("\"model\":\"model\"") && body.Contains("\"response_format\""), "request JSON");
            using var json = JsonDocument.Parse(body);
            string system = json.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
            Expect(system.Contains(prompt, StringComparison.Ordinal) &&
                system.EndsWith(TranslationApi.FixedRules, StringComparison.Ordinal), "editable wording with mandatory JSON rules");
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = reply } } } }))
            };
        }
    }

    internal static void RunSettingsEditor()
    {
        var initial = new TranslationApiSettings("http://127.0.0.1:11434/v1", "model", "");
        TranslationApiSettings saved = null;
        using var editor = new TranslationApiEditor(initial, value => saved = value);
        editor.Show();
        var prompt = (TextBox)editor.Controls.Find("editableTranslationPrompt", true).Single();
        var rules = (TextBox)editor.Controls.Find("fixedTranslationRules", true).Single();
        Expect(!prompt.ReadOnly && prompt.Text == TranslationApiSettings.DefaultPrompt && rules.ReadOnly &&
            rules.Text.ReplaceLineEndings("\n") == TranslationApi.FixedRules, "editor exposes editable and fixed parts separately");
        var buttons = editor.Controls[0].Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().ToArray();
        prompt.Text = "Use title case.";
        buttons.Single(b => b.Text == "プロンプトを既定に戻す").PerformClick();
        Expect(prompt.Text == TranslationApiSettings.DefaultPrompt, "restore only the default prompt");
        prompt.Text = "Use sentence case.";
        buttons.Single(b => b.Text == "保存").PerformClick();
        Expect(saved?.TranslationPrompt == "Use sentence case." && saved.Model == initial.Model &&
            editor.DialogResult == DialogResult.OK, "save custom prompt without changing connection");
    }

    internal static void RunWindows(string path)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(160));
        var windows = JapaneseWordSegments.Split(["未登録の時刻", "受信バッファ長"], deadline.Token).GetAwaiter().GetResult();
        Expect(windows.UsedWindows && windows.Tokens[0].Contains("時刻") &&
            windows.Tokens[1].Contains("受信") && windows.Tokens[1].Contains("バッファ"), "actual Windows word segmentation");
        var local = LocalNameTranslator.FindModels(deadline.Token).GetAwaiter().GetResult();
        Expect(local.Length > 0, "local Ollama available");
        string[] translation = TranslationApi.Translate(new("http://127.0.0.1:11434/v1", local[0], ""),
            [("地図", []), ("再起動後の通信状況", [])], deadline.Token).GetAwaiter().GetResult();
        Expect(translation.All(x => NameDictionary.VerifyTerms(x, []) != null), "real OpenAI-compatible local translation");
        File.WriteAllText(path, "PASS: Windows word segmentation and local OpenAI-compatible translation\n" +
            string.Join(" / ", windows.Tokens[0]) + "\n" + string.Join("\n", translation), Format.Utf8);
    }

    private static void Expect(bool condition, string text)
    {
        if (!condition) throw new InvalidOperationException("Translation flow: " + text);
    }
}
