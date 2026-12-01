using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private const int PulseDurationMs = 900;
    private readonly DispatcherTimer _trafficTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _motionTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly Dictionary<string, MapPoint[]> _pulseRoutes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Edge, bool Reverse), FlowPulse> _pulses = new();

    private sealed record FlowPulse(long Started, Ellipse Dot);

    /// @brief イベントの到着をソケット再照会より細かく処理する。OSへの一覧照会は増やさない。
    private void ObserveTrafficTick()
    {
        if (_snapshot is not { } snapshot || _observer is null || _closed)
        {
            return;
        }
        int previous = _recentTraffic.Count;
        var batch = CollectTraffic(snapshot);
        if (!_paused && (batch.Length > 0 || _recentTraffic.Count != previous))
        {
            Render();
            ShowFlowEvents(batch);
            _ = QueueTrace();
        }
    }

    /// @brief 観測した送受信だけに反応する。大量受信時も1本・1方向あたり1つにまとめる。
    private void ShowFlowEvents(MapTraffic[] batch)
    {
        if (batch.Length == 0 || _graph is not { } graph)
        {
            return;
        }
        var events = batch.ToLookup(MapFlowMotion.EventKey);
        var owners = graph.Nodes.ToDictionary(n => n.Key, n => n.Process?.Pid);
        foreach (var edge in graph.Edges)
        {
            int? left = owners[edge.LeftNode];
            int? right = owners[edge.RightNode];
            if (events[MapFlowMotion.Forward(edge)].Any(m => m.Pid == (m.Send ? left : right)))
            {
                StartPulse(edge, reverse: false);
            }
            if (events[MapFlowMotion.Backward(edge)].Any(m => m.Pid == (m.Send ? right : left)))
            {
                StartPulse(edge, reverse: true);
            }
        }
        AdvancePulses();
        if (_pulses.Count > 0 && !_motionTimer.IsEnabled)
        {
            _motionTimer.Start();
        }
    }

    private void StartPulse(MapEdge edge, bool reverse)
    {
        var key = (edge.Key, reverse);
        // 連続データが来てもマーカーが始点で足踏みしないよう、先行するマーカーを完走させる。
        if (_pulses.ContainsKey(key))
        {
            return;
        }
        var dot = new Ellipse { Width = 10, Height = 10, Fill = ProtocolBrush(edge.Protocol),
            Stroke = MapBrush(PulseRim), StrokeThickness = 2, IsHitTestVisible = false };
        _pulses.Add(key, new(Stopwatch.GetTimestamp(), dot));
        _canvas.Children.Add(dot);
    }

    /// @brief メタデータ処理と分離してマーカーだけを移動し、静止時は描画タイマーを止める。
    private void AdvancePulses()
    {
        foreach (var (key, pulse) in _pulses.ToArray())
        {
            var fraction = Stopwatch.GetElapsedTime(pulse.Started).TotalMilliseconds / PulseDurationMs;
            if (fraction >= 1 || !_pulseRoutes.TryGetValue(key.Edge, out var coordinates))
            {
                _canvas.Children.Remove(pulse.Dot);
                _pulses.Remove(key);
                continue;
            }
            if (!_canvas.Children.Contains(pulse.Dot))
            {
                _canvas.Children.Add(pulse.Dot);
            }
            var point = MapFlowMotion.Sample(coordinates, fraction, key.Reverse);
            Canvas.SetLeft(pulse.Dot, point.X - 5);
            Canvas.SetTop(pulse.Dot, point.Y - 5);
        }
        if (_pulses.Count == 0)
        {
            _motionTimer.Stop();
        }
    }

    private void ClearPulses()
    {
        foreach (var pulse in _pulses.Values)
        {
            _canvas.Children.Remove(pulse.Dot);
        }
        _pulses.Clear();
        _motionTimer.Stop();
    }
}
