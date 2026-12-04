using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShareFileWatch;
using Xunit;

public sealed class TrafficNodeInstallerTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TrafficNodeInstall-" + Guid.NewGuid().ToString("N"));
    private const string AssetUrl = "https://github.com/NbHtmm/Kawattayo/releases/download/test/TrafficNode_Windows_x64.zip";
    private const string CdnUrl = "https://release-assets.githubusercontent.com/example";

    [Fact]
    public async Task Install_ValidatesZipAndReusesIdenticalVersionWithoutChangingOlderInstall()
    {
        byte[] package = MakePackage();
        using var client = CreateClient(package);
        string previous = Path.Combine(_directory, "plugins", "TrafficNode", "previous", "TrafficNode.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(previous)!);
        File.WriteAllText(previous, "previous release");
        string path = await Install(client);
        Assert.Equal(Path.Combine(_directory, "plugins", "TrafficNode", Convert.ToHexString(SHA256.HashData(package)), "TrafficNode.exe"), path);
        Assert.Equal("fixture only", File.ReadAllText(path));
        Assert.Equal("previous release", File.ReadAllText(previous));
        Assert.Equal(path, await Install(client));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "licenses", "SharpSnmpLib-MIT.txt")));
        AssertNoStage();
    }

    [Fact]
    public async Task Install_RejectsHashMismatchAndLeavesNoExecutable()
    {
        using var client = CreateClient(MakePackage(), hash: new string('0', 64));
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(client));
        Assert.Empty(Directory.EnumerateFiles(_directory, "*.exe", SearchOption.AllDirectories));
        AssertNoStage();
    }

    [Fact]
    public async Task Install_RejectsArchivePathOutsideThePlugin()
    {
        using var client = CreateClient(MakePackage(extraEntry: "../unexpected.exe"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(client));
        Assert.Empty(Directory.EnumerateFiles(_directory, "*.exe", SearchOption.AllDirectories));
        AssertNoStage();
    }

    [Fact]
    public async Task Install_DoesNotContactUntrustedRedirect()
    {
        var handler = new ReleaseFixture(MakePackage(), null, "https://not-the-release.example/file.zip");
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(client));
        Assert.Equal(2, handler.Requests.Count);
        Assert.DoesNotContain(handler.Requests, url => url.Contains("not-the-release", StringComparison.Ordinal));
        AssertNoStage();
    }

    [Fact]
    public async Task Install_MissingAssetDoesNotCreatePluginDirectory()
    {
        using var client = new HttpClient(new ReleaseFixture(null, null, CdnUrl));
        await Assert.ThrowsAsync<FileNotFoundException>(() => Install(client));
        Assert.False(Directory.Exists(_directory));
    }

    private Task<string> Install(HttpClient client) =>
        TrafficNodeInstaller.InstallAsync(client, _directory, TestContext.Current.CancellationToken);

    private static HttpClient CreateClient(byte[] package, string? hash = null) =>
        new(new ReleaseFixture(package, hash, CdnUrl));

    private static byte[] MakePackage(string? extraEntry = null)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entries = new List<string>
            {
                "TrafficNode.exe", "使い方.md", "LICENSE.txt", "licenses/SharpSnmpLib-MIT.txt",
                "licenses/dotnet-runtime-NOTICES.txt", "licenses/dotnet-runtime-LICENSE.txt", "licenses/dotnet-windowsdesktop-LICENSE.txt"
            };
            if (extraEntry != null)
            {
                entries.Add(extraEntry);
            }
            foreach (string filename in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(filename).Open());
                writer.Write("fixture only");
            }
        }
        return output.ToArray();
    }

    private void AssertNoStage() => Assert.Empty(Directory.EnumerateDirectories(_directory, ".install-*", SearchOption.AllDirectories));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class ReleaseFixture(byte[]? package, string? hash, string redirect) : HttpMessageHandler
    {
        internal List<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            if (request.RequestUri.Host == "api.github.com")
            {
                var assets = new List<object>();
                if (package != null)
                {
                    assets.Add(new { name = TrafficNodeInstaller.AssetName, browser_download_url = AssetUrl,
                        size = package.Length, digest = "sha256:" + (hash ?? Convert.ToHexString(SHA256.HashData(package))) });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { assets }), Encoding.UTF8, "application/json")
                });
            }
            if (url == AssetUrl)
            {
                var response = new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.Location = new Uri(redirect);
                return Task.FromResult(response);
            }
            if (url == CdnUrl && package != null)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(package) });
            }
            throw new InvalidOperationException("Unexpected test request.");
        }
    }
}
