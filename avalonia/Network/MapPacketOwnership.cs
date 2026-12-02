using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShareFileWatch;

[JsonSerializable(typeof(MapReplayOwnerEvent))]
internal sealed partial class MapPacketOwnershipJson : JsonSerializerContext;

/// @brief パケット本体とは分離して、通信イベントと確認できたプロセスの対応だけを残す。
internal static class MapPacketOwnership
{
    internal const string FileName = "packet-owners.jsonl";
    private const int MaxRecords = 100_000;

    internal static async Task<string> Record(string directory, Task packetCompletion)
    {
        try
        {
            return await Task.Run(() => RecordCore(directory, packetCompletion)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or
            EntryPointNotFoundException or InvalidOperationException or ArgumentException)
        {
            AppLog.Warning("map.packet_ownership.failed", e);
            return "EXE情報を一部または全部記録できませんでした：" + e.Message;
        }
    }

    private static async Task<string> RecordCore(string directory, Task packetCompletion)
    {
        using var observer = new WindowsTrafficEvents([], captureAll: true);
        await using var output = new StreamWriter(Path.Combine(directory, FileName), false, new UTF8Encoding(false));
        int count = 0;
        int unknown = 0;
        while (true)
        {
            var completed = await Task.WhenAny(packetCompletion, observer.Completion,
                Task.Delay(TimeSpan.FromMilliseconds(250))).ConfigureAwait(false);
            // ETWはバッファをまとめて渡す。パケット取得の終了後も短時間だけ最終イベントを待つ。
            DateTimeOffset? ended = null;
            if (completed == packetCompletion)
            {
                ended = DateTimeOffset.UtcNow;
                await Task.WhenAny(observer.Completion, Task.Delay(TimeSpan.FromMilliseconds(1200))).ConfigureAwait(false);
            }
            var batch = observer.Drain();
            var owners = batch.Select(item => item.Pid).Distinct().ToDictionary(pid => pid, ReadProcess);
            foreach (var item in batch)
            {
                if (ended is { } cutoff && item.Time > cutoff) continue;
                if (CreateRecord(item, owners[item.Pid]) is not { } data)
                {
                    unknown++;
                    continue;
                }
                await output.WriteLineAsync(JsonSerializer.Serialize(data, MapPacketOwnershipJson.Default.MapReplayOwnerEvent))
                    .ConfigureAwait(false);
                count++;
                if (count == MaxRecords)
                {
                    return $"EXE情報は上限の {MaxRecords:N0} 件まで記録しました。以降のパケットは所有者不明になる場合があります。";
                }
            }
            if (completed == observer.Completion)
            {
                await observer.Completion.ConfigureAwait(false);
                return $"ETW観測が先に終了しました。EXE情報 {count:N0} 件。";
            }
            if (completed == packetCompletion)
            {
                return $"EXE情報 {count:N0} 件、特定できないイベント {unknown:N0} 件、キュー欠落 {observer.Dropped:N0} 件。";
            }
        }
    }

    // 同じPIDを後から取得できても、イベント時にまだ起動していないEXEには関連付けない。
    internal static MapReplayOwnerEvent? CreateRecord(MapTraffic item, MapProcess? process)
    {
        if (process is null || process.Pid != item.Pid || process.Started <= 0 || item.Time.UtcTicks < process.Started)
            return null;
        return new(item.Time.UtcTicks, item.Protocol, WireAddress(item.Source.Address), item.Source.Port,
            WireAddress(item.Destination.Address), item.Destination.Port, item.Send, process.Pid,
            process.Started, process.Name, process.Path);
    }

    private static string WireAddress(System.Net.IPAddress address) =>
        (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();

    private static MapProcess? ReadProcess(int pid)
    {
        if (pid <= 0) return null;
        try
        {
            using var process = Process.GetProcessById(pid);
            long started = process.StartTime.ToUniversalTime().Ticks;
            string name = process.ProcessName;
            string? path = null;
            try { path = process.MainModule?.FileName; }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // 保護されたプロセスでも、確認できたPIDと開始時刻は保持する。
            }
            return new(pid, path is null ? name : Path.GetFileName(path), path, started);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }
}