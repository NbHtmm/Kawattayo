using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Xunit;

namespace ShareFileWatch;

public sealed class NameTranslatorTests
{
    /// @brief 送信内容と応答を差し替える試験用の通信。
    private sealed class FakeHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        internal HttpRequestMessage? Request { get; private set; }
        internal string RequestBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            RequestBody = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static string Reply(string content) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["choices"] = new[] { new Dictionary<string, object> { ["message"] = new Dictionary<string, string> { ["content"] = content } } }
    });

    [Fact]
    public void ProtectKeyAndUnprotectKey_RoundTripWithoutKeepingPlainText()
    {
        string stored = NameTranslator.ProtectKey("sk-test-value");
        Assert.DoesNotContain("sk-test-value", stored);
        Assert.Equal("sk-test-value", NameTranslator.UnprotectKey(stored));
        // キー不要の接続先は空のまま扱い、壊れた値は読めないことを返す。
        Assert.Equal("", NameTranslator.ProtectKey(""));
        Assert.Equal("", NameTranslator.UnprotectKey(""));
        Assert.Null(NameTranslator.UnprotectKey("not base64!"));
        Assert.Null(NameTranslator.UnprotectKey(Convert.ToBase64String([1, 2, 3])));
    }

    [Fact]
    public void Endpoint_AddsChatCompletionsAndRejectsPlainHttpToOtherHosts()
    {
        Assert.Equal("https://api.example.com/v1/chat/completions", NameTranslator.Endpoint("https://api.example.com/v1/").ToString());
        Assert.Equal("https://api.example.com/v1/chat/completions", NameTranslator.Endpoint("https://api.example.com/v1/chat/completions").ToString());
        Assert.Equal("http://localhost:8080/v1/chat/completions", NameTranslator.Endpoint("http://localhost:8080/v1").ToString());
        Assert.Throws<ArgumentException>(() => NameTranslator.Endpoint("http://api.example.com/v1"));
        Assert.Throws<ArgumentException>(() => NameTranslator.Endpoint("ftp://api.example.com"));
        Assert.Throws<ArgumentException>(() => NameTranslator.Endpoint("not a url"));
    }

    [Fact]
    public void ParseResponse_AcceptsFencedArraysAndRejectsMismatchedCounts()
    {
        Assert.Equal(["Status request", "Count"], NameTranslator.ParseResponse(Encoding.UTF8.GetBytes(Reply("```json\n[\"Status request\", \" Count \"]\n```")), 2));
        Assert.Throws<InvalidDataException>(() => NameTranslator.ParseResponse(Encoding.UTF8.GetBytes(Reply("[\"only one\"]")), 2));
        Assert.Throws<InvalidDataException>(() => NameTranslator.ParseResponse(Encoding.UTF8.GetBytes(Reply("[\"\", \"x\"]")), 2));
    }

    [Fact]
    public async Task TranslateAsync_SendsOnlyNamesWithBearerKeyAndReturnsTranslations()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, Reply("[\"Status request\"]"));
        using var client = new HttpClient(handler);
        var options = new NameTranslationOptions { BaseUrl = "https://api.example.com/v1", Model = "model-a", ProtectedKey = NameTranslator.ProtectKey("secret") };
        string[] result = await NameTranslator.TranslateAsync(client, options, ["状態要求"], toEnglish: true, CancellationToken.None);
        Assert.Equal(["Status request"], result);
        Assert.Equal("Bearer", handler.Request!.Headers.Authorization!.Scheme);
        Assert.Equal("secret", handler.Request.Headers.Authorization.Parameter);
        using var sent = JsonDocument.Parse(handler.RequestBody);
        Assert.Equal("model-a", sent.RootElement.GetProperty("model").GetString());
        // 和名はエスケープせずに送り、名前の配列だけを依頼する。
        Assert.Equal("[\"状態要求\"]", sent.RootElement.GetProperty("messages")[1].GetProperty("content").GetString());
        // 既定値以外の temperature を拒否する機種があるため、送らない。
        Assert.False(sent.RootElement.TryGetProperty("temperature", out _));
    }

    [Fact]
    public async Task TranslateAsync_ReportsStatusWithoutEchoingTheResponseBody()
    {
        var handler = new FakeHandler(HttpStatusCode.Unauthorized, "{\"error\":\"secret-detail\"}");
        using var client = new HttpClient(handler);
        var options = new NameTranslationOptions { BaseUrl = "https://api.example.com/v1", Model = "model-a" };
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            NameTranslator.TranslateAsync(client, options, ["状態"], toEnglish: true, CancellationToken.None));
        Assert.Contains("401", error.Message);
        Assert.Contains("APIキー", error.Message);
        Assert.DoesNotContain("secret-detail", error.Message);
        // キーを保存していない接続先には認証ヘッダーを付けない。
        Assert.Null(handler.Request!.Headers.Authorization);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            NameTranslator.TranslateAsync(client, options, [new string('a', NameTranslator.MaxNameLength + 1)], toEnglish: false, CancellationToken.None));
    }

    [Fact]
    public void ModelsEndpoint_UsesModelsBesideChatCompletions()
    {
        Assert.Equal("https://api.example.invalid/v1/models", NameTranslator.ModelsEndpoint("https://api.example.invalid/v1/").ToString());
        Assert.Equal("https://api.example.invalid/v1/models", NameTranslator.ModelsEndpoint("https://api.example.invalid/v1/chat/completions").ToString());
        Assert.Equal("http://localhost:11434/v1/models", NameTranslator.ModelsEndpoint("http://localhost:11434/v1").ToString());
        // 一覧の取得でも、平文の http で社外へキーを送らない。
        Assert.Throws<ArgumentException>(() => NameTranslator.ModelsEndpoint("http://api.example.invalid/v1"));
    }

    [Fact]
    public void ParseModels_ReadsIdsOrNamesSortedWithoutUnsafeValues()
    {
        string body = """{"object":"list","data":[{"id":"model-b"},{"id":"Model-A"},{"id":"model-b"},{"id":""},{"id":"bad\u0001"},{"name":"x"},{"other":1},"text"]}""";
        Assert.Equal(["Model-A", "model-b", "x"], NameTranslator.ParseModels(Encoding.UTF8.GetBytes(body)));
        Assert.Equal(["local"], NameTranslator.ParseModels(Encoding.UTF8.GetBytes("""{"models":[{"name":"local"}]}""")));
        // 一覧を持たない応答は、対応していない接続先として知らせる。
        Assert.Throws<InvalidDataException>(() => NameTranslator.ParseModels(Encoding.UTF8.GetBytes("""{"error":"none"}""")));
        string many = "{\"data\":[" + string.Join(",", Enumerable.Range(0, NameTranslator.MaxModels + 5).Select(i => $"{{\"id\":\"m{i:D5}\"}}")) + "]}";
        Assert.Equal(NameTranslator.MaxModels, NameTranslator.ParseModels(Encoding.UTF8.GetBytes(many)).Length);
    }

    [Fact]
    public async Task ListModelsAsync_SendsKeyOnlyWhenGivenAndHidesErrorBody()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, """{"data":[{"id":"gpt-test"}]}""");
        using var client = new HttpClient(handler);
        Assert.Equal(["gpt-test"], await NameTranslator.ListModelsAsync(client, "https://api.example.invalid/v1", "sk-test", CancellationToken.None));
        Assert.Equal(HttpMethod.Get, handler.Request!.Method);
        Assert.Equal("Bearer", handler.Request.Headers.Authorization?.Scheme);
        Assert.Equal("sk-test", handler.Request.Headers.Authorization?.Parameter);

        var keyless = new FakeHandler(HttpStatusCode.OK, """{"data":[]}""");
        using var keylessClient = new HttpClient(keyless);
        Assert.Empty(await NameTranslator.ListModelsAsync(keylessClient, "http://localhost:11434/v1", "", CancellationToken.None));
        Assert.Null(keyless.Request!.Headers.Authorization);

        // 失敗した応答の本文（キーが含まれることがある）は例外の文言に出さない。
        using var failing = new HttpClient(new FakeHandler(HttpStatusCode.Unauthorized, "secret-detail"));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            NameTranslator.ListModelsAsync(failing, "https://api.example.invalid/v1", "sk-test", CancellationToken.None));
        Assert.Contains("401", error.Message);
        Assert.DoesNotContain("secret-detail", error.Message);
    }

    [Fact]
    public async Task TranslateAsync_AddsTheServerReasonOnlyForRejectedRequests()
    {
        var options = new NameTranslationOptions { BaseUrl = "https://api.example.invalid/v1", Model = "model-a", ProtectedKey = NameTranslator.ProtectKey("sk-test-key") };
        using var rejected = new HttpClient(new FakeHandler(HttpStatusCode.BadRequest,
            """{"error":{"message":"Unsupported value for sk-test-key:\n'temperature'","type":"invalid_request_error"}}"""));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            NameTranslator.TranslateAsync(rejected, options, ["状態"], toEnglish: true, CancellationToken.None));
        Assert.Contains("400", error.Message);
        Assert.Contains("Unsupported value", error.Message);
        Assert.Contains("'temperature'", error.Message);
        // 説明にキーが含まれていても伏せ、改行は空白にする。
        Assert.DoesNotContain("sk-test-key", error.Message);
        Assert.DoesNotContain("\n", error.Message);
    }

    [Fact]
    public void ErrorReason_ReadsShortTextAndIgnoresOtherBodies()
    {
        Assert.Equal("model not found", NameTranslator.ErrorReason(Encoding.UTF8.GetBytes("""{"error":"model not found"}"""), ""));
        Assert.Equal("", NameTranslator.ErrorReason(Encoding.UTF8.GetBytes("<html>Bad Request</html>"), ""));
        Assert.Equal("", NameTranslator.ErrorReason(Encoding.UTF8.GetBytes("""{"error":{"code":1}}"""), ""));
        Assert.Equal("", NameTranslator.ErrorReason(Encoding.UTF8.GetBytes("""["error"]"""), ""));
        string longReason = NameTranslator.ErrorReason(Encoding.UTF8.GetBytes("{\"error\":{\"message\":\"" + new string('x', 1000) + "\"}}"), "");
        Assert.Equal(NameTranslator.MaxErrorReasonLength + 1, longReason.Length);
    }
}
