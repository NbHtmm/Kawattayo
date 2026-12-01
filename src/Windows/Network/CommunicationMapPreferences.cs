using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShareFileWatch;

internal sealed class CommunicationMapPreferences
{
    public Dictionary<string, string> Aliases { get; init; } = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _processNames = new(StringComparer.OrdinalIgnoreCase);

    // Windows の実行パスは大文字・小文字を区別せず、再起動しても同じ表示名を使う。
    public Dictionary<string, string> ProcessNames
    {
        get => _processNames;
        init => _processNames = value is null ? new(StringComparer.OrdinalIgnoreCase) : new(value, StringComparer.OrdinalIgnoreCase);
    }

    internal string ProcessDisplayName(MapProcess process) =>
        process.Path is { } path && ProcessNames.TryGetValue(path, out var name) && !string.IsNullOrWhiteSpace(name)
            ? name : process.Name;

    public MapDisplayPreferences Display { get; set; } = new();
    public Dictionary<string, string[]> Groups { get; init; } = new(StringComparer.Ordinal);
}

/// @brief 表示と、明示的に有効にする自動観測・自動経路調査の設定。
internal sealed record MapDisplayPreferences(
    int RefreshSeconds = 3, bool ShowExternal = true, bool ShowUdp = true,
    bool ShowTimeline = true, bool ShowRoles = true, bool AlwaysObserve = false, bool TraceVisibleHosts = false, bool PreferStraightLinks = true)
{
    internal const int MinRefreshSeconds = 1;
    internal const int MaxRefreshSeconds = 15;

    /// @brief 手編集や旧版の不正な周期でも、列挙頻度を安全な範囲に収める。
    internal MapDisplayPreferences Normalize() =>
        this with { RefreshSeconds = Math.Clamp(RefreshSeconds, MinRefreshSeconds, MaxRefreshSeconds) };
}

[JsonSerializable(typeof(CommunicationMapPreferences))]
internal partial class MapPreferencesJson : JsonSerializerContext;

/// @brief 表示オプション・表示名・グループをローカルに保存する。接続一覧やデータ本文は記録しない。
internal static class CommunicationMapSettings
{
    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Kawattayo", "communication-map.json");

    internal static CommunicationMapPreferences Load(string? path = null)
    {
        path ??= FilePath;
        if (!File.Exists(path))
        {
            return new();
        }
        using var file = File.OpenRead(path);
        if (file.Length > 1024 * 1024)
        {
            throw new IOException("通信マップ設定が大きすぎます。");
        }
        var prefs = JsonSerializer.Deserialize(file, MapPreferencesJson.Default.CommunicationMapPreferences);
        if (prefs is null || prefs.Aliases is null || prefs.Groups is null || prefs.Groups.Values.Any(v => v is null))
        {
            throw new IOException("通信マップ設定が不正です。");
        }
        prefs.Display = (prefs.Display ?? new()).Normalize();
        return prefs;
    }

    internal static void Save(CommunicationMapPreferences settings, string? path = null)
    {
        path ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        DurableFile.Publish(path, DurableFile.WriteMode.Overwrite,
            file => JsonSerializer.Serialize(file, settings, MapPreferencesJson.Default.CommunicationMapPreferences));
    }
}
