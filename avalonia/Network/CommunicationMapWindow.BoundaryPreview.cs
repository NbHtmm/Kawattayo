using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private readonly DispatcherTimer _boundaryFrames = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private BoundaryPreview? _boundaryPreview;
    private MapGraph? _lastDrawnGraph;

    /// @brief 開始時の座標を固定し、直前のプレビューに移動量を足し重ねない。
    private sealed class BoundaryPreview(MapDrawing original, MapGraph graph)
    {
        internal MapDrawing Original { get; } = original;
        internal MapGraph Graph { get; } = graph;
        internal CommunicationMapLayout Layout { get; } = new();
        internal int? Pending { get; set; }
        internal int? Shown { get; set; }
    }

    private void BeginBoundaryPreview()
    {
        if (_lastDrawing is { } drawing && _lastDrawnGraph is { } graph)
        {
            _boundaryPreview = new(drawing, graph);
        }
    }

    private void QueueBoundaryPreview(int requested)
    {
        if (_boundaryPreview is not { } preview)
        {
            return;
        }
        preview.Pending = requested;
        // 動き始めはすぐに表示し、その後は1フレームに溜まった最後の座標だけを使う。
        if (!_boundaryFrames.IsEnabled)
        {
            _boundaryFrames.Start();
            PaintBoundaryPreview();
        }
    }

    private void PaintBoundaryPreview()
    {
        if (_boundaryPreview is not { Pending: int requested } preview)
        {
            _boundaryFrames.Stop();
            return;
        }
        preview.Pending = null;
        var original = preview.Original;
        var adjustment = BoundaryAdjustment(original, requested);
        // 余白の最小値で止まっている間は、同じ図を描き直さない。
        if (preview.Shown == adjustment.Boundary)
        {
            return;
        }

        preview.Shown = adjustment.Boundary;
        int externalShift = adjustment.Boundary - original.ExternalZoneStart;
        var positions = new Dictionary<string, MapPoint>(StringComparer.Ordinal);
        var sizes = new Dictionary<string, MapBoxSize>(StringComparer.Ordinal);
        foreach (var (key, box) in original.Boxes)
        {
            positions.Add(key, new(box.X + (IsExternalKey(key) ? externalShift : adjustment.Offset), box.Y));
            sizes.Add(key, new(box.Width, box.Height));
        }
        var drawing = RouteTopology(preview.Graph, preview.Layout, reset: false, adjustment.Boundary, positions, sizes);
        DrawMapDrawing(preview.Graph, drawing, boundaryPreview: true);
    }

    private void EndBoundaryPreview()
    {
        _boundaryFrames.Stop();
        // 確定処理と中断時の描き直しはプレビューでなく元の配置を基準にする。
        if (_boundaryPreview is { } preview)
        {
            _lastDrawing = preview.Original;
        }
        _boundaryPreview = null;
    }

    private static (int Boundary, int Offset) BoundaryAdjustment(MapDrawing original, int requested) =>
        CommunicationRoutes.AdjustInternalBoundary(original.Boxes.Where(pair => !IsExternalKey(pair.Key))
            .Select(pair => pair.Value).ToArray(), original.ExternalZoneStart, requested);
}
