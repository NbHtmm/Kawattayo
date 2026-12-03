using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private sealed record SelfWire(string Protocol, string Key, Point[] Path);
    private sealed record SelfPin(MapPoint Center, List<SelfWire> Wires);
    private readonly Canvas _selfOverlay = new() { IsHitTestVisible = false };
    private readonly Dictionary<string, SelfPin> _selfPins = new(StringComparer.Ordinal);
    private Point? _selfPointer;
    private readonly HashSet<string> _idleSelfWires = new(StringComparer.Ordinal);

    private static MapGraph WithoutSelfLinks(MapGraph graph) =>
        graph with { Edges = graph.Edges.Where(edge => edge.LeftNode != edge.RightNode).ToArray() };

    private void InstallSelfHover(ScrollViewer view)
    {
        // ピンのコントロールは観測更新で差し替わるため、ホバーは画面座標で管理する。
        view.AddHandler(PointerMovedEvent, (_, e) =>
        {
            _selfPointer = e.Pointer.Type == PointerType.Mouse ? e.GetPosition(this) : null;
            UpdateSelfHover();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        view.PointerExited += (_, _) =>
        {
            _selfPointer = null;
            UpdateSelfHover();
        };
        view.ScrollChanged += (_, _) => UpdateSelfHover();
    }

    private IEnumerable<MapEdge> SelfEdges(MapGraph graph) =>
        graph.Edges.Where(edge => edge.LeftNode == edge.RightNode).SelectMany(_bundles.Members);

    private void BuildSelfPinGeometry(MapGraph graph, MapDrawing drawing)
    {
        _selfOverlay.Width = drawing.Width;
        _selfOverlay.Height = drawing.Height;
        foreach (var edge in SelfEdges(graph))
        {
            var box = drawing.Boxes[edge.LeftNode];
            // 自己通信専用として集約したピンには、ホバー配線を作らない。
            if (!box.Pins.ContainsKey(edge.LeftPin) || !box.Pins.ContainsKey(edge.RightPin))
            {
                continue;
            }
            var wire = new SelfWire(edge.Protocol, edge.Key, ToCanvasPoints(CommunicationRoutes.SelfLinkRoute(box, edge.LeftPin, edge.RightPin)));
            Add(edge.LeftPin);
            if (edge.RightPin != edge.LeftPin) Add(edge.RightPin);

            void Add(string pin)
            {
                string key = edge.LeftNode + "/" + pin;
                if (!_selfPins.TryGetValue(key, out var hint))
                    _selfPins.Add(key, hint = new(box.Pins[pin].Point, []));
                hint.Wires.Add(wire);
            }
        }
    }

    private void RefreshSelfWireActivity(MapGraph graph)
    {
        _idleSelfWires.Clear();
        _idleSelfWires.UnionWith(SelfEdges(graph).Where(edge => edge.IsIdle).Select(edge => edge.Key));
        UpdateSelfHover();
    }

    private void UpdateSelfHover()
    {
        var pointed = _mapDrag is null && _selfPointer is { } pointer && this.TranslatePoint(pointer, _canvas) is { } point
            ? _selfPins.Values.FirstOrDefault(pin => Math.Abs(pin.Center.X - point.X) <= 6 &&
                Math.Abs(pin.Center.Y - point.Y) <= 6) : null;
        IReadOnlyList<SelfWire> wires;
        if (_showingReplay)
            wires = _selfPins.Values.SelectMany(pin => pin.Wires)
                .Where(wire => wire.Key == _replaySelected).DistinctBy(wire => wire.Key).ToArray();
        else
            wires = pointed is null ? [] : pointed.Wires;
        if (_selfOverlay.Children.Count == wires.Count && wires.Select((wire, i) => (wire, i)).All(item =>
                _selfOverlay.Children[item.i] is Polyline line && line.Points.SequenceEqual(item.wire.Path) &&
                Equals(line.Stroke, SelfWireBrush(item.wire))))
            return;

        _selfOverlay.Children.Clear();
        foreach (var wire in wires)
            _selfOverlay.Children.Add(new Polyline { Points = wire.Path, Stroke = SelfWireBrush(wire), StrokeThickness = _showingReplay ? 4 : 2.35,
                StrokeJoin = PenLineJoin.Round, IsHitTestVisible = false });
    }

    private IBrush SelfWireBrush(SelfWire wire)
    {
        if (_showingReplay && wire.Key == _replaySelected) return MapBrush(SelectionColor);
        return _idleSelfWires.Contains(wire.Key) ? MapBrush(Muted) : ProtocolBrush(wire.Protocol);
    }
}
