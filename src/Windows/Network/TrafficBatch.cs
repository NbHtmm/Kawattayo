using System.Net;

namespace ShareFileWatch;

/// @brief 画面が受け取るまでの送受信イベントを、流れ（PID・プロトコル・送信元・宛先・向き）ごとに1件へまとめる。
/// 大量の通信でもパケット数ではなく流れの数だけ保持するため、短時間の集中で古いイベントを捨てずに済む。
internal sealed class TrafficBatch(int limit)
{
    internal const int MaxFlows = 4096;
    private readonly Dictionary<(int Pid, string Protocol, IPEndPoint Source, IPEndPoint Destination, bool Send), MapTraffic> _flows = new();

    internal int Count => _flows.Count;

    /// @brief 既存の流れには時刻・バイト数・件数を合算する。新しい流れを入れる余地がなければ false を返す。
    internal bool Add(MapTraffic hit)
    {
        var key = (hit.Pid, hit.Protocol, hit.Source, hit.Destination, hit.Send);
        // 同じ流れは件数を増やさずに合算する。
        if (_flows.TryGetValue(key, out var current))
        {
            _flows[key] = current with
            {
                Time = hit.Time > current.Time ? hit.Time : current.Time,
                Bytes = (uint)Math.Min(uint.MaxValue, (ulong)current.Bytes + hit.Bytes),
                Count = current.Count + hit.Count
            };
            return true;
        }
        // 上限に達したら新しい流れだけを捨て、既に保持した流れは残す。
        if (_flows.Count >= limit)
        {
            return false;
        }
        _flows.Add(key, hit);
        return true;
    }

    /// @brief まとめた流れを時刻順で取り出して空にする。
    internal MapTraffic[] Drain()
    {
        var result = _flows.Values.OrderBy(item => item.Time).ToArray();
        _flows.Clear();
        return result;
    }
}
