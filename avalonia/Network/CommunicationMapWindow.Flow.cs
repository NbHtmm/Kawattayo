using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private readonly DispatcherTimer _trafficTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    // 表示済みの配線は、アーチを含めて tracert の詳細表示にも使用する。
    private readonly Dictionary<string, MapPoint[]> _displayRoutes = new(StringComparer.Ordinal);

    /// @brief 受け取ったイベントを表示へ反映する。動くマーカーは作らない。
    private void ObserveTrafficTick()
    {
        if (_snapshot is not { } snapshot || _observer is null || _closed) return;
        int previous = _recentTraffic.Count;
        var batch = CollectTraffic(snapshot);
        if (!_paused && (batch.Length > 0 || _recentTraffic.Count != previous))
        {
            Render();
            _ = QueueTrace();
        }
    }
}
