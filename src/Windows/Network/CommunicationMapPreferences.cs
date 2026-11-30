using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShareFileWatch;

internal sealed class CommunicationMapPreferences
{
    public Dictionary<string, string> Aliases { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string[]> Groups { get; init; } = new(StringComparer.Ordinal);
}

[JsonSerializable(typeof(CommunicationMapPreferences))]
internal partial class MapPreferencesJson : JsonSerializerContext;

/// @brief 表示名とグループだけをローカルに保存する。接続一覧やデータ本文は記録しない。
internal static class CommunicationMapSettings
{
    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Kawattayo", "communication-map.json");

    internal static CommunicationMapPreferences Load()
    {
        if (!File.Exists(FilePath))
        {
            return new();
        }
        using var file = File.OpenRead(FilePath);
        if (file.Length > 1024 * 1024)
        {
            throw new IOException("通信マップ設定が大きすぎます。");
        }
        var prefs = JsonSerializer.Deserialize(file, MapPreferencesJson.Default.CommunicationMapPreferences);
        if (prefs is null || prefs.Aliases is null || prefs.Groups is null || prefs.Groups.Values.Any(v => v is null))
        {
            throw new IOException("通信マップ設定が不正です。");
        }
        return prefs;
    }

    internal static void Save(CommunicationMapPreferences settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        DurableFile.Publish(FilePath, DurableFile.WriteMode.Overwrite,
            file => JsonSerializer.Serialize(file, settings, MapPreferencesJson.Default.CommunicationMapPreferences));
    }
}
