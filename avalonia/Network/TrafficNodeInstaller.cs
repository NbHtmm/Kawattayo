using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace ShareFileWatch;

/// @brief 公式Releaseの検証済みZIPだけを、かわったよの隣に実行せず配置する。
internal static class TrafficNodeInstaller
{
    internal const string ReleasePage = "https://github.com/NbHtmm/Kawattayo/releases";
    internal const string AssetName = "TrafficNode_Windows_x64.zip";
    private static readonly Uri Latest = new("https://api.github.com/repos/NbHtmm/Kawattayo/releases/latest");
    private const long MaxPackageSize = 160 * 1024 * 1024;
    private static readonly HashSet<string> PackageFiles = new(StringComparer.Ordinal)
    {
        "TrafficNode.exe", "使い方.md", "LICENSE.txt", "licenses/SharpSnmpLib-MIT.txt",
        "licenses/dotnet-runtime-LICENSE.txt", "licenses/dotnet-runtime-NOTICES.txt",
        "licenses/dotnet-windowsdesktop-LICENSE.txt"
    };

    internal static async Task<string> InstallAsync(string appDirectory, CancellationToken cancellationToken)
    {
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false });
        return await InstallAsync(client, appDirectory, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<string> InstallAsync(HttpClient client, string appDirectory, CancellationToken cancellationToken)
    {
        var asset = await FindAssetAsync(client, cancellationToken).ConfigureAwait(false);
        string root = Path.Combine(appDirectory, "plugins", "TrafficNode");
        string stage = Path.Combine(root, ".install-" + Guid.NewGuid().ToString("N"));
        string payload = Path.Combine(stage, "contents");
        string archive = Path.Combine(stage, "download.zip");
        string destination = Path.Combine(root, asset.Digest);
        Directory.CreateDirectory(payload);
        try
        {
            await DownloadVerifiedAsync(client, asset, archive, cancellationToken).ConfigureAwait(false);
            await ExtractAsync(archive, payload, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return await CommitAsync(payload, destination, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // この呼び出しが生成したステージの中だけを片付ける。既存版は上書き・削除しない。
            try { Directory.Delete(stage, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task<ReleaseAsset> FindAssetAsync(HttpClient client, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Latest);
        request.Headers.UserAgent.ParseAdd("Kawattayo-TrafficNode");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var metadata = new MemoryStream();
        await CopyLimitedAsync(response.Content, metadata, 1024 * 1024, token).ConfigureAwait(false);
        metadata.Position = 0;
        using var document = await JsonDocument.ParseAsync(metadata, cancellationToken: token).ConfigureAwait(false);
        return ReadAsset(document.RootElement);
    }

    private static ReleaseAsset ReadAsset(JsonElement release)
    {
        if (release.ValueKind != JsonValueKind.Object || !release.TryGetProperty("assets", out var assets) ||
            assets.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("GitHub のリリース情報を読み取れません。");
        }
        foreach (var asset in assets.EnumerateArray())
        {
            if (!asset.TryGetProperty("name", out var name) || name.GetString() != AssetName)
            {
                continue;
            }
            return ValidateAsset(asset);
        }
        throw new FileNotFoundException("最新の GitHub Release に TrafficNode の配布ZIPがありません。公開後にダウンロードできます。");
    }

    private static ReleaseAsset ValidateAsset(JsonElement asset)
    {
        string? url = asset.GetProperty("browser_download_url").GetString();
        string? publishedHash = asset.TryGetProperty("digest", out var digest) ? digest.GetString() : null;
        long size = asset.GetProperty("size").GetInt64();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var source) || source.Scheme != Uri.UriSchemeHttps ||
            source.Host != "github.com" || !source.IsDefaultPort || source.UserInfo.Length != 0 ||
            !source.AbsolutePath.StartsWith("/NbHtmm/Kawattayo/releases/download/", StringComparison.Ordinal) ||
            !source.AbsolutePath.EndsWith("/" + AssetName, StringComparison.Ordinal) ||
            source.Query.Length != 0 || source.Fragment.Length != 0 ||
            publishedHash is not { Length: 71 } || !publishedHash.StartsWith("sha256:", StringComparison.Ordinal) ||
            !publishedHash[7..].All(Uri.IsHexDigit) || size is <= 0 or > MaxPackageSize)
        {
            throw new InvalidDataException("TrafficNode の配布先・サイズ・SHA-256 を確認できません。");
        }
        return new ReleaseAsset(source, publishedHash[7..].ToUpperInvariant(), size);
    }

    private static async Task DownloadVerifiedAsync(HttpClient client, ReleaseAsset asset, string path, CancellationToken token)
    {
        using var response = await GetArchiveAsync(client, asset.Source, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var archive = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true);
        await CopyLimitedAsync(response.Content, archive, asset.Size, token).ConfigureAwait(false);
        archive.Position = 0;
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(archive, token).ConfigureAwait(false));
        if (archive.Length != asset.Size || !string.Equals(hash, asset.Digest, StringComparison.Ordinal))
        {
            throw new InvalidDataException("ダウンロードしたZIPのサイズまたはSHA-256がGitHubの記録と一致しません。");
        }
    }

    private static async Task<HttpResponseMessage> GetArchiveAsync(HttpClient client, Uri source, CancellationToken token)
    {
        for (int redirect = 0; redirect <= 3; redirect++)
        {
            // GitHubの署名付きアセットURLへの転送だけを許し、未検証の接続先にはアクセスしない。
            if (source.Scheme != Uri.UriSchemeHttps || !source.IsDefaultPort || source.UserInfo.Length != 0 ||
                source.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
            {
                break;
            }
            var response = await client.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
            {
                return response;
            }
            using (response)
            {
                if (response.Headers.Location is not { } next)
                {
                    break;
                }
                source = next.IsAbsoluteUri ? next : new Uri(source, next);
            }
        }
        throw new InvalidDataException("GitHub の公式配布先以外からは取得しません。");
    }

    private static async Task CopyLimitedAsync(HttpContent content, Stream output, long limit, CancellationToken token)
    {
        await using var input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await CopyLimitedAsync(input, output, limit, token).ConfigureAwait(false);
    }

    private static async Task CopyLimitedAsync(Stream input, Stream output, long limit, CancellationToken token)
    {
        var buffer = new byte[81920];
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + count > limit)
            {
                throw new InvalidDataException("配布データがサイズ上限を超えました。");
            }
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }
    }

    private static async Task ExtractAsync(string path, string directory, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(path);
        var names = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        // 固定されたファイルだけを受け入れ、絶対パスやディレクトリを遡るエントリは展開しない。
        foreach (var entry in archive.Entries)
        {
            if (!PackageFiles.Contains(entry.FullName) || !names.Add(entry.FullName) ||
                entry.Length < 1 || entry.Length > MaxPackageSize - total)
            {
                throw new InvalidDataException("TrafficNode のZIPに想定外のファイルがあります。");
            }
            total += entry.Length;
            string file = Path.Combine(directory, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await using var input = entry.Open();
            await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await CopyLimitedAsync(input, output, entry.Length, token).ConfigureAwait(false);
            if (output.Length != entry.Length)
            {
                throw new InvalidDataException("TrafficNode のZIP内のファイルサイズが一致しません。");
            }
        }
        if (!names.SetEquals(PackageFiles))
        {
            throw new InvalidDataException("TrafficNode のZIPに必要なファイルがありません。");
        }
    }

    private static async Task<string> CommitAsync(string staging, string destination, CancellationToken token)
    {
        const string filename = "TrafficNode.exe";
        string installed = Path.Combine(destination, filename);
        try
        {
            Directory.Move(staging, destination);
        }
        catch (IOException) when (Directory.Exists(destination))
        {
            // 既に同じ配布版を取得していたら、検証済みの展開結果と実行ファイルを照合して再利用する。
            await using var expected = File.OpenRead(Path.Combine(staging, filename));
            await using var existing = File.OpenRead(installed);
            var expectedHash = await SHA256.HashDataAsync(expected, token).ConfigureAwait(false);
            var existingHash = await SHA256.HashDataAsync(existing, token).ConfigureAwait(false);
            if (!expectedHash.SequenceEqual(existingHash))
            {
                throw new IOException("以前取得した TrafficNode.exe が変更されているため、上書きしません。");
            }
        }
        return installed;
    }

    private sealed record ReleaseAsset(Uri Source, string Digest, long Size);
}
