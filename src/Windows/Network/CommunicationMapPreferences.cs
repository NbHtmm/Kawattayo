using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShareFileWatch;

internal sealed class CommunicationMapPreferences
{
    public Dictionary<string, string> Aliases { get; init; } = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _hostNames = new(StringComparer.Ordinal);
    public Dictionary<string, string> HostNames
    {
        get => _hostNames;
        init => _hostNames = value is null ? new(StringComparer.Ordinal) : new(value, StringComparer.Ordinal);
    }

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
    public Dictionary<string, MapSetLayout> SetLayouts { get; set; } = new(StringComparer.Ordinal);
    public int? MapBoundary { get; set; }
    // 旧版の一覧・詳細の配置は読み込み時の引き継ぎにだけ使う。
    public MapReplayPaneLayout ReplayPanes { get; set; } = new();
    public MapPaneNode? ReplayWorkspace { get; set; }
    public MapPaneNode? LiveWorkspace { get; set; }
}

/// @brief 表示と、明示的に有効にする自動観測・自動経路調査の設定。
internal sealed record MapDisplayPreferences(
    int RefreshSeconds = 3, bool ShowExternal = true, bool ShowUdp = true,
    bool ShowTimeline = true, bool ShowRoles = true, bool AlwaysObserve = false, bool TraceVisibleHosts = false, bool PreferStraightLinks = true,
    int TraceRefreshSeconds = 300, bool BundleByAddress = false, bool StraightOnly = false)
{
    internal const int DefaultRefreshSeconds = 3;
    internal const int MinTraceRefreshSeconds = 30;
    internal const int MaxTraceRefreshSeconds = 3600;
    internal const int MinRefreshSeconds = 1;
    internal const int MaxRefreshSeconds = 15;

    // ETW はイベントを随時受け取り、PID と待ち受け状態の照合には別に固定周期の一覧が必要。
    internal int SnapshotRefreshSeconds => AlwaysObserve ? DefaultRefreshSeconds : RefreshSeconds;

    /// @brief 手編集や旧版の不正な周期でも、列挙頻度を安全な範囲に収める。
    internal MapDisplayPreferences Normalize() =>
        this with
        {
            RefreshSeconds = Math.Clamp(RefreshSeconds, MinRefreshSeconds, MaxRefreshSeconds),
            TraceRefreshSeconds = Math.Clamp(TraceRefreshSeconds, MinTraceRefreshSeconds, MaxTraceRefreshSeconds)
        };
}

/// @brief 再生ペインの表示順と分割幅。通信図の表示セットとは独立して保持する。
internal sealed record MapReplayPaneLayout(string Mode = "horizontal", bool DetailsFirst = false,
    double Ratio = 0.6, bool DetailsActive = false)
{
    internal MapReplayPaneLayout Normalize() => this with
    {
        Mode = Mode is "vertical" or "tabs" ? Mode : "horizontal",
        Ratio = double.IsFinite(Ratio) && Ratio > 0 ? Math.Clamp(Ratio, 0.15, 0.85) : 0.6
    };
}

[JsonSerializable(typeof(CommunicationMapPreferences))]
internal partial class MapPreferencesJson : JsonSerializerContext;

/// @brief 表示オプション・表示名・グループをローカルに保存する。接続一覧やデータ本文は記録しない。
internal static class CommunicationMapSettings
{
    internal const string FileName = "communication-map.json";
    private static string FilePath => Path.Combine(AppContext.BaseDirectory, FileName);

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
        if (prefs is null || prefs.Aliases is null || prefs.Groups is null || prefs.Groups.Values.Any(v => v is null) ||
            prefs.SetLayouts is null || prefs.SetLayouts.Values.Any(v => v?.Positions is null))
        {
            throw new IOException("通信マップ設定が不正です。");
        }
        foreach (string group in prefs.SetLayouts.Keys.ToArray())
        {
            if (!prefs.Groups.TryGetValue(group, out var entries))
            {
                prefs.SetLayouts.Remove(group);
                continue;
            }
            var layout = prefs.SetLayouts[group];
            layout.Sizes ??= new(StringComparer.OrdinalIgnoreCase);
            var members = entries.ToHashSet(StringComparer.OrdinalIgnoreCase);
            // 古い設定に残る未登録箱の位置とサイズを復元しない。
            foreach (string key in layout.Positions.Keys.Where(key => !members.Contains(MapSetLayout.MemberOf(key))).ToArray())
                layout.Positions.Remove(key);
            foreach (string key in layout.Sizes.Keys.Where(key => !members.Contains(MapSetLayout.MemberOf(key))).ToArray())
                layout.Sizes.Remove(key);
            foreach (var key in layout.Sizes.Keys.ToArray())
                layout.Sizes[key] = layout.Sizes[key].Normalize();
            foreach (var key in layout.Positions.Keys.ToArray())
                layout.Positions[key] = MapSetLayout.Clamp(layout.Positions[key]);
        }

        prefs.Display = (prefs.Display ?? new()).Normalize();
        prefs.ReplayPanes = (prefs.ReplayPanes ?? new()).Normalize();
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
