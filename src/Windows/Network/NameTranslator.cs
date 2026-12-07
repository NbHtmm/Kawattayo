using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace ShareFileWatch;

/// @brief メッセージ定義の和名・英名を、OpenAI 互換の chat/completions API で相互に翻訳する。
/// 送るのは名前の文字列だけで、通信データや定義の他の内容は送らない。
internal static partial class NameTranslator
{
    internal const int MaxNames = 48, MaxNameLength = 120;
    // 転送先へ認証ヘッダーを渡さないよう、リダイレクトはたどらない。
    internal static HttpClient Shared { get; } = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
    private const int MaxResponseBytes = 256 * 1024;
    // 和名を XXXX にせずそのまま送り、AI が読みやすい形にする。
    private static readonly NameTranslatorJson Json = new(new JsonSerializerOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
    });

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Blob { public int Size; public byte* Data; }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    private static unsafe partial int CryptProtectData(Blob* input, nint description, nint entropy,
        nint reserved, nint prompt, uint flags, Blob* output);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    private static unsafe partial int CryptUnprotectData(Blob* input, nint description, nint entropy,
        nint reserved, nint prompt, uint flags, Blob* output);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint handle);

    /// @brief 接続先と機種が入力済みなら、翻訳を使える。
    internal static bool IsConfigured(NameTranslationOptions? options) =>
        options is not null && !string.IsNullOrWhiteSpace(options.BaseUrl) && !string.IsNullOrWhiteSpace(options.Model);

    /// @brief APIキーを現在の Windows ユーザーだけが戻せる形に暗号化する。空のキーは空のまま返す。
    internal static string ProtectKey(string key)
    {
        // キー不要の接続先（ローカルの推論サーバーなど）では何も保存しない。
        if (string.IsNullOrEmpty(key))
        {
            return "";
        }
        byte[] protectedBytes = Transform(Encoding.UTF8.GetBytes(key), protect: true)
            ?? throw new IOException("APIキーを暗号化できませんでした。");
        return Convert.ToBase64String(protectedBytes);
    }

    /// @brief 暗号化したAPIキーを戻す。別のユーザー・PCで暗号化した値や壊れた値は null を返す。
    internal static string? UnprotectKey(string? stored)
    {
        // キーを保存していない接続先では、認証ヘッダーを付けない。
        if (string.IsNullOrEmpty(stored))
        {
            return "";
        }
        try
        {
            byte[]? plain = Transform(Convert.FromBase64String(stored), protect: false);
            return plain is null ? null : Encoding.UTF8.GetString(plain);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static unsafe byte[]? Transform(byte[] bytes, bool protect)
    {
        const uint UiForbidden = 1;
        fixed (byte* data = bytes)
        {
            var input = new Blob { Data = data, Size = bytes.Length };
            Blob output = default;
            try
            {
                int result = protect ? CryptProtectData(&input, 0, 0, 0, 0, UiForbidden, &output)
                    : CryptUnprotectData(&input, 0, 0, 0, 0, UiForbidden, &output);
                return result != 0 ? new ReadOnlySpan<byte>(output.Data, output.Size).ToArray() : null;
            }
            finally
            {
                // 暗号化APIが確保した領域は、成否にかかわらず解放する。
                if (output.Data != null)
                {
                    LocalFree((nint)output.Data);
                }
            }
        }
    }

    internal const int MaxModels = 1000, MaxModelLength = 100;

    /// @brief 翻訳の送信先（chat/completions）の URL を作る。
    internal static Uri Endpoint(string baseUrl)
    {
        var (root, path, complete) = ApiRoot(baseUrl);
        return complete ? root : new Uri(root, path + "/chat/completions");
    }

    /// @brief 使える機種の一覧（models）の URL を作る。chat/completions まで入力されていても同じ階層の models を使う。
    internal static Uri ModelsEndpoint(string baseUrl)
    {
        var (root, path, complete) = ApiRoot(baseUrl);
        string parent = complete ? path[..^"/chat/completions".Length] : path;
        return new Uri(root, parent + "/models");
    }

    /// @brief 接続先の URL を検める。APIキーを平文で流さないよう、https 以外はこの PC 内の接続先だけを許す。
    private static (Uri Root, string Path, bool Complete) ApiRoot(string baseUrl)
    {
        // URL として読めない値は、設定画面で直してもらう。
        if (!Uri.TryCreate(baseUrl.Trim().TrimEnd('/'), UriKind.Absolute, out var root) || root.Scheme is not ("https" or "http"))
        {
            throw new ArgumentException("翻訳AIの接続先は https:// で始まる URL を入力してください。");
        }
        // 暗号化しない http は、この PC 内のサーバーだけに使う。
        if (root.Scheme == "http" && !root.IsLoopback)
        {
            throw new ArgumentException("http:// の接続先は、この PC 内（localhost）のサーバーだけに使えます。");
        }
        string path = root.AbsolutePath.TrimEnd('/');
        // chat/completions まで含む完全な URL が入力されたかどうかを返す。
        return (root, path, path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase));
    }

    /// @brief models の応答から機種名を取り出す。OpenAI 互換の data[].id のほか、models[].name 形式も読む。
    internal static string[] ParseModels(ReadOnlySpan<byte> body)
    {
        using var document = JsonDocument.Parse(body.ToArray());
        var root = document.RootElement;
        // 一覧を持たない応答は、models に対応していない接続先として扱う。
        if (root.ValueKind != JsonValueKind.Object ||
            !(root.TryGetProperty("data", out var list) || root.TryGetProperty("models", out list)) || list.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("接続先が機種の一覧を返しませんでした。機種名を直接入力してください。");
        }
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in list.EnumerateArray())
        {
            // 機種名は id、なければ name から読む。どちらもない項目は飛ばす。
            if (entry.ValueKind != JsonValueKind.Object ||
                !((entry.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String) ||
                  (entry.TryGetProperty("name", out id) && id.ValueKind == JsonValueKind.String)))
            {
                continue;
            }
            string name = id.GetString()!.Trim();
            // 設定に保存できない長さや制御文字を含む名前は候補にしない。
            if (name.Length == 0 || name.Length > MaxModelLength || name.Any(char.IsControl))
            {
                continue;
            }
            names.Add(name);
            // 想定外に多い一覧は、先頭の一部だけを候補にする。
            if (names.Count >= MaxModels)
            {
                break;
            }
        }
        return [.. names];
    }

    /// @brief 接続先から使える機種の一覧を取得する。key は平文の APIキー（キー不要の接続先では空）。
    internal static async Task<string[]> ListModelsAsync(HttpClient client, string baseUrl, string key, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ModelsEndpoint(baseUrl));
        // キー不要の接続先には認証ヘッダーを付けない。
        if (key.Length > 0)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        // 失敗した応答の本文は表示しない。状態コードだけを知らせる。
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"機種の一覧を取得できませんでした（HTTP {(int)response.StatusCode}）。" + StatusHint((int)response.StatusCode));
        }
        byte[] body = await ReadLimitedAsync(response, token).ConfigureAwait(false);
        try
        {
            return ParseModels(body);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("機種の一覧を読み取れませんでした。機種名を直接入力してください。", e);
        }
    }

    internal const int MaxErrorReasonLength = 240;

    /// @brief 依頼の内容が原因の失敗（400・404・422）のときだけ、応答から短い説明を読む。認証の失敗では本文を読まない。
    private static async Task<string> ReadErrorReasonAsync(HttpResponseMessage response, int status, string key, CancellationToken token)
    {
        // 認証やサーバー側の失敗は、状態コードだけで見直す箇所が分かる。
        if (status is not (400 or 404 or 422))
        {
            return "";
        }
        try
        {
            return ErrorReason(await ReadLimitedAsync(response, token).ConfigureAwait(false), key);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or HttpRequestException)
        {
            // 説明を読めなくても、状態コードによる案内は出せる。
            return "";
        }
    }

    /// @brief エラー応答（{"error":{"message":"..."}} か {"error":"..."}）から説明を取り出す。
    /// 制御文字を除き、長さを切り詰め、APIキーが含まれていれば伏せる。読めない本文は空文字にする。
    internal static string ErrorReason(ReadOnlySpan<byte> body, string key)
    {
        string? text = null;
        try
        {
            using var document = JsonDocument.Parse(body.ToArray());
            // error が文字列ならそのまま、オブジェクトなら message を説明として使う。
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("error", out var error))
            {
                text = error.ValueKind == JsonValueKind.String ? error.GetString()
                    : error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message) &&
                      message.ValueKind == JsonValueKind.String ? message.GetString() : null;
            }
        }
        catch (JsonException)
        {
            // JSON でない本文（HTML のエラーページなど）は表示しない。
            return "";
        }
        // 説明のない応答では何も添えない。
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }
        string cleaned = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        // 接続先が依頼のキーを説明に含めても、画面には出さない。
        if (key.Length > 0)
        {
            cleaned = cleaned.Replace(key, "（APIキー）", StringComparison.Ordinal);
        }
        return cleaned.Length <= MaxErrorReasonLength ? cleaned : cleaned[..MaxErrorReasonLength] + "…";
    }

    /// @brief 状態コードから、利用者が見直す箇所を示す。応答の本文は使わない。
    internal static string StatusHint(int status) => status switch
    {
        400 or 422 => "接続先がこの依頼を受け付けませんでした。機種がチャット形式（chat/completions）に対応しているか確認してください。",
        401 => "APIキーが認められませんでした。キーの入力（前後の空白や途中までのコピー）と有効期限を確認してください。",
        403 => "このAPIキーでは使えません。キーの権限や、組織・プロジェクトの設定を確認してください。",
        404 => "接続先の URL か機種名が見つかりません。機種は「一覧を取得」から選んでください。",
        429 => "利用の上限に達しています。時間をおくか、契約の利用枠を確認してください。",
        >= 500 => "接続先のサーバーで問題が起きています。時間をおいて試してください。",
        _ => "接続先・機種・APIキーを確認してください。"
    };

    /// @brief 応答の本文を上限まで読む。想定外に大きい応答は読み続けない。
    private static async Task<byte[]> ReadLimitedAsync(HttpResponseMessage response, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var body = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            body.Write(chunk, 0, read);
            // 上限を超えたら、その時点で打ち切る。
            if (body.Length > MaxResponseBytes)
            {
                throw new InvalidDataException("接続先の応答が大きすぎます。");
            }
        }
        return body.ToArray();
    }

    /// @brief 翻訳を依頼する JSON を作る。名前の配列を、同じ順・同じ件数の JSON 配列で返すよう指示する。
    internal static byte[] BuildRequest(string model, IReadOnlyList<string> names, bool toEnglish)
    {
        string instruction = toEnglish
            ? "Translate each Japanese name of a network message or message field into a short English name (a noun phrase, " +
              "Sentence case, no trailing period). Keep abbreviations such as ID, CRC and IP."
            : "Translate each English name of a network message or message field into a short natural Japanese term used in " +
              "technical specifications. Keep abbreviations such as ID, CRC and IP.";
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("model", model.Trim());
            // temperature は送らない。既定値以外を受け付けない機種があり、依頼ごと拒否される（HTTP 400）。
            json.WriteStartArray("messages");
            json.WriteStartObject();
            json.WriteString("role", "system");
            json.WriteString("content", instruction + " Reply with only a JSON array of strings, in the same order and with the same number of items as the input array.");
            json.WriteEndObject();
            json.WriteStartObject();
            json.WriteString("role", "user");
            json.WriteString("content", JsonSerializer.Serialize(names.ToArray(), Json.StringArray));
            json.WriteEndObject();
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return buffer.ToArray();
    }

    /// @brief 応答から翻訳結果を取り出す。件数が合わない・長すぎる・制御文字を含む結果は受け付けない。
    internal static string[] ParseResponse(ReadOnlySpan<byte> body, int expected)
    {
        using var document = JsonDocument.Parse(body.ToArray());
        string content = document.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
        content = content.Trim();
        // コードブロックで囲んで返す機種があるため、囲みを外す。
        if (content.StartsWith("```", StringComparison.Ordinal))
        {
            int start = content.IndexOf('[');
            int end = content.LastIndexOf(']');
            content = start >= 0 && end > start ? content[start..(end + 1)] : content;
        }
        string[]? result = JsonSerializer.Deserialize(content, Json.StringArray);
        // 依頼と同じ件数で、名前として使える値だけを受け付ける。
        if (result is null || result.Length != expected ||
            result.Any(item => string.IsNullOrWhiteSpace(item) || item.Length > MaxNameLength || item.Any(char.IsControl)))
        {
            throw new InvalidDataException("翻訳AIの応答が、依頼した名前の一覧と対応していません。");
        }
        return result.Select(item => item.Trim()).ToArray();
    }

    /// @brief 名前の一覧を翻訳する。toEnglish が true なら和名から英名、false なら英名から和名にする。
    internal static async Task<string[]> TranslateAsync(HttpClient client, NameTranslationOptions options, IReadOnlyList<string> names,
        bool toEnglish, CancellationToken token)
    {
        // 依頼する名前がなければ通信しない。
        if (names.Count == 0)
        {
            return [];
        }
        // 一度に送る量を抑え、長い入力をそのまま外部へ送らない。
        if (names.Count > MaxNames || names.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength))
        {
            throw new ArgumentException($"翻訳できる名前は {MaxNames} 件・各 {MaxNameLength} 文字までです。");
        }
        string key = UnprotectKey(options.ProtectedKey)
            ?? throw new InvalidDataException("保存したAPIキーを読めません。共通設定でAPIキーを入力し直してください。");
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(options.BaseUrl))
        {
            Content = new ByteArrayContent(BuildRequest(options.Model, names, toEnglish))
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        // キー不要の接続先には認証ヘッダーを付けない。
        if (key.Length > 0)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        // 失敗した応答は状態コードで知らせる。依頼の内容が原因のとき（400 など）だけ、接続先の短い説明を添える。
        if (!response.IsSuccessStatusCode)
        {
            int status = (int)response.StatusCode;
            string reason = await ReadErrorReasonAsync(response, status, key, token).ConfigureAwait(false);
            throw new HttpRequestException($"翻訳AIがエラーを返しました（HTTP {status}）。" + StatusHint(status) +
                (reason.Length == 0 ? "" : $" 接続先の説明：{reason}"));
        }
        byte[] body = await ReadLimitedAsync(response, token).ConfigureAwait(false);
        try
        {
            return ParseResponse(body, names.Count);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException)
        {
            throw new InvalidDataException("翻訳AIの応答を読み取れませんでした。chat/completions 形式の接続先か確認してください。", e);
        }
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string[]))]
internal sealed partial class NameTranslatorJson : System.Text.Json.Serialization.JsonSerializerContext;
