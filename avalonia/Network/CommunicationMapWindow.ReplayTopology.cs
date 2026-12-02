using Avalonia;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private readonly CommunicationMapLayout _replayLayout = new();
    private MapDrawing? _replayDrawing;
    private MapReplayTopology? _lastReplayTopology;
    private string[] _replayRoutes = [];
    private string? _replaySelected;
    private MapDataDirection _replayDirection;
    private Action? _updateScopeHeadings;
    private (double Zoom, Vector Offset) _liveViewport = (1, default);
    private (double Zoom, Vector Offset)? _replayViewport;

    private bool ShowExternalZone => !_showingReplay && _externalToggle.IsChecked == true;

    private void RefreshReplayTopology(bool reset = false)
    {
        if (!_showingReplay || _closed) return;
        var timeline = _packetReplay.Topology;
        bool newScope = !ReferenceEquals(_lastReplayTopology, timeline);
        var graph = timeline.ObserveThrough(_packetReplay.PacketIndex);
        string? selected = _packetReplay.CurrentFlow;
        var direction = graph.Edges.FirstOrDefault(edge => edge.Key == selected)?.Data ?? MapDataDirection.None;
        string[] routeKeys = graph.Edges.Select(edge => edge.Key).ToArray();
        if (reset || newScope || _replayDrawing is null || !_replayRoutes.SequenceEqual(routeKeys, StringComparer.Ordinal))
        {
            // ライブ側の配置・選択とは分け、同じ箱・ピン・配線の処理で描画する。
            _lastReplayTopology = timeline;
            _replayRoutes = routeKeys;
            _replayDrawing = RouteTopology(graph, _replayLayout, reset, null, null, null);
        }
        _mapCount.Text = graph.Nodes.Length == 0 ? "この時点までに表示できる端点はありません" :
            $"記録した端点 {graph.Nodes.Length}　/　ここまでに観測した通信線 {graph.Edges.Length}" +
            (graph.Omitted > 0 ? $"（ほか {graph.Omitted} 本）" : "");
        if (!ReferenceEquals(_lastDrawing, _replayDrawing) || selected != _replaySelected || direction != _replayDirection)
        {
            _replaySelected = selected;
            _replayDirection = direction;
            DrawMapDrawing(graph, _replayDrawing);
        }
    }

    private void SaveTopologyViewport()
    {
        if (_mapViewport is not { } viewport) return;
        if (_showingReplay) _replayViewport = (_zoom, viewport.Offset);
        else _liveViewport = (_zoom, viewport.Offset);
    }

    private void RestoreTopologyViewport()
    {
        bool replay = _showingReplay;
        var state = replay ? _replayViewport : _liveViewport;
        SetZoom(state?.Zoom ?? 1);
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed || replay != _showingReplay || _mapViewport is not { } viewport) return;
            if (state is { } saved) viewport.Offset = saved.Offset;
            else FitMap();
        }, DispatcherPriority.Loaded);
    }
}
