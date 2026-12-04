using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private readonly CommunicationMapLayout _replayLayout = new();
    private MapDrawing? _replayDrawing;
    private MapNode[]? _replayNodes;
    private readonly Canvas _replayHighlight = new() { IsHitTestVisible = false };
    private string? _replaySelected;
    private MapDataDirection _replayDirection;
    private Action? _updateScopeHeadings;
    private (double Zoom, Vector Offset) _liveViewport = (1, default);
    private (double Zoom, Vector Offset)? _replayViewport;

    private bool ShowExternalZone => !_showingReplay && _externalToggle.IsChecked == true;

    /// @brief 再生位置までの図を描く。force は位置・名前・表示設定の変更を、端点が同じでも配線へ反映する。
    private void RefreshReplayTopology(bool force = false)
    {
        if (!_showingReplay || _closed || MapGestureIsActive || _nodeGroupMenu?.IsOpen == true) return;
        var timeline = _packetReplay.Topology;
        SetReplayPlacementKeys(timeline);
        bool overview = _replayAllParticipants.IsChecked == true;
        var graph = timeline.ObserveThrough(_packetReplay.PacketIndex, overview: overview);
        string? selected = _packetReplay.CurrentFlow;
        var direction = graph.Edges.FirstOrDefault(edge => edge.Key == selected)?.Data ?? MapDataDirection.None;
        if (force || _replayDrawing is null || !ReferenceEquals(_replayNodes, graph.Nodes))
        {
            // ライブ側の配置・選択とは分け、同じ箱・ピン・配線の処理で描画する。
            _replayNodes = graph.Nodes;
            _replayDrawing = ArrangeReplay(graph);
        }
        _mapCount.Text = graph.Nodes.Length == 0 ? "この時点までに表示できる端点はありません" :
            $"記録した端点 {graph.Nodes.Length}　/　{(overview ? "範囲内の通信線" : "ここまでに観測した通信線")} {graph.Edges.Length}" +
            (graph.Omitted > 0 ? $"（ほか {graph.Omitted} 本）" : "");
        bool changed = selected != _replaySelected || direction != _replayDirection;
        _replaySelected = selected;
        _replayDirection = direction;
        if (!ReferenceEquals(_lastDrawing, _replayDrawing))
            DrawMapDrawing(graph, _replayDrawing);
        else if (changed)
        {
            PaintReplayHighlight();
            UpdateSelfHover();
        }
    }

    private void PaintReplayHighlight()
    {
        _replayHighlight.Children.Clear();
        if (_replaySelected is not { } key || !_displayRoutes.TryGetValue(key, out var route) ||
            _replayDrawing is not { } drawing || !drawing.Routes.TryGetValue(key, out var original) ||
            original.Length < 2) return; // 自己通信の線は共用の自己通信レイヤーに表示する。

        var tint = MapBrush(SelectionColor);
        AddEdgeStroke(ToCanvasPoints(route), tint, 4, target: _replayHighlight);
        var a = ToCanvasPoints(original);
        if (_replayDirection == MapDataDirection.ToRight)
            DrawArrow(a[^1], a[^2], tint, _replayHighlight);
        else if (_replayDirection == MapDataDirection.ToLeft)
            DrawArrow(a[0], a[1], tint, _replayHighlight);
    }

    private void SaveTopologyViewport()
    {
        if (_mapViewport is not { } viewport) return;
        if (_showingReplay) _replayViewport = (_zoom, viewport.Offset);
        else
        {
            _liveViewport = (_zoom, viewport.Offset);
            CaptureLivePositionsForReplay();
        }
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
