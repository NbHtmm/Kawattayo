using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShareFileWatch;

internal sealed record CaptureProcessStart(int Pid, string Exe, DateTimeOffset StartedUtc);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CaptureProcessStart[]))]
internal sealed partial class CaptureProcessStartJson : JsonSerializerContext;

/// @brief 採取開始前に起動済みのプロセスを補う。コマンドラインやパスは保存しない。
internal static class MapReplayProcessSnapshot
{
    internal const string FileName = "processes-at-start.json";

    internal static void TrySave(string directory)
    {
        string path = Path.Combine(directory, FileName);
        try
        {
            var entries = new List<CaptureProcessStart>();
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (process.Id <= 0 || process.ProcessName is not { Length: > 0 } name) continue;
                        string exe = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
                        entries.Add(new(process.Id, exe, process.StartTime.ToUniversalTime()));
                    }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        // 読み取れないプロセスの名前や起動時刻は推定しない。
                    }
                }
            }
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(stream, entries.ToArray(), CaptureProcessStartJson.Default.CaptureProcessStartArray);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            AppLog.Warning("map.capture.snapshot_failed", e);
        }
    }
}
