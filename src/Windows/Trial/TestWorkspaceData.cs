using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace ShareFileWatch;

[JsonSerializable(typeof(TrialProject))]
[JsonSerializable(typeof(TrialCase))]
[JsonSerializable(typeof(TrialRun))]
[JsonSerializable(typeof(TrialFolderMove[]))]
[JsonSerializable(typeof(TrialRunManifest))]
[JsonSerializable(typeof(TrialManifestFile[]))]
[JsonSerializable(typeof(List<TrialRun>))]
[JsonSerializable(typeof(TrialPreferences))]
internal sealed partial class TrialJson : JsonSerializerContext;

internal sealed class TestWorkspaceStore(string directory)
{
    // 既存監視のキャッシュ初期化やクリアから、試験記録を分離する。
    private string Database => Path.Combine(directory, AppOwnedFiles.TrialDatabase);

    internal TrialPreferences Preferences()
    {
        using var db = new InventoryDb(Database, true);
        return JsonSerializer.Deserialize(db.ReadTestWorkspace("preferences") ?? "{}", TrialJson.Default.TrialPreferences)
            ?? new();
    }

    internal TrialProject? Load(string key)
    {
        using var db = new InventoryDb(Database, true);
        return db.ReadTestWorkspace(key) is { } payload ? JsonSerializer.Deserialize(payload, TrialJson.Default.TrialProject) : null;
    }

    internal void Save(string key, TrialProject project)
    {
        using var db = new InventoryDb(Database, true);
        db.WriteTestWorkspace(key, JsonSerializer.Serialize(project, TrialJson.Default.TrialProject));
    }

    internal void Save(TrialPreferences prefs)
    {
        using var db = new InventoryDb(Database, true);
        db.WriteTestWorkspace("preferences", JsonSerializer.Serialize(prefs, TrialJson.Default.TrialPreferences));
    }

    internal string LegacyCapturePath(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new IOException("収集IDが無効です。");
        return Path.Combine(directory, AppOwnedFiles.TrialEvidenceDirectory, id);
    }

    // 旧版で実施した仕様を、同一パスに置かれた改訂版で上書きしない。
    internal static string ProjectKey(string path, byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant() + "\n" +
            Convert.ToHexString(SHA256.HashData(bytes)))));
}
