using System.ComponentModel;
using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    // 角丸の本体、アンテナ2本と状態灯。通信方向の矢印とは違うシルエットにする。
    private static readonly Geometry RouterGlyph = Geometry.Parse(
        "M2,8 H22 Q23,8 23,9 V15 Q23,16 22,16 H2 Q1,16 1,15 V9 Q1,8 2,8 Z " +
        "M5,8 V2 M19,8 V2 M5,12 H7 M10,12 H12 M16,12 H20");
    private readonly StackPanel _traceStrip = new() { IsVisible = false, Spacing = 4, Margin = new Thickness(10, 4) };
    private const int TraceStartGapMillis = 10_000;
    private readonly Dictionary<IPAddress, (MapTraceResult Result, long Completed)> _traceResults = [];
    private readonly List<Control> _traceMarkers = [];
    private CancellationTokenSource? _traceWork;
    private IPAddress? _traceActive;
    private long _nextTraceTick;

    /// @brief 表示中の別ホストだけを、利用者が有効にした場合に1件ずつ調べる。
    private async Task QueueTrace()
    {
        long now = Environment.TickCount64;
        if (_closed || _showingReplay || _paused || !_preferences.Display.TraceVisibleHosts || _graph is not { } graph || _traceWork is not null ||
            _externalToggle.IsChecked != true || now < _nextTraceTick)
        {
            return;
        }
        var target = MapRouteTrace.NextTarget(graph.Edges.Where(edge => !edge.IsHistorical).Select(edge => ExternalAddress(edge.RightNode)).OfType<IPAddress>(),
            ip => _traceResults.TryGetValue(ip, out var previous) ? previous.Completed : null,
            now, _preferences.Display.TraceRefreshSeconds);
        // 対象が一つもなければプローブを送信しない。
        if (target is null)
        {
            return;
        }
        using var cancel = new CancellationTokenSource();
        _traceWork = cancel;
        _traceActive = target;
        UpdateTraceOverlay();
        try
        {
            var result = await WindowsMapTrace.Probe(target, cancel.Token);
            if (!_closed && !cancel.IsCancellationRequested)
            {
                _traceResults[target] = (result, Environment.TickCount64);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // 閉じる、設定を変更する、または「別ホスト」を隠す操作で停止する。
        }
        catch (Exception e) when (e is Win32Exception or IOException or TimeoutException or InvalidOperationException)
        {
            if (!_closed && !cancel.IsCancellationRequested)
            {
                _traceResults[target] = (new(DateTimeOffset.Now, [], false, Failed: true), Environment.TickCount64);
                AppLog.Warning("map.trace.failed", e);
            }
        }
        finally
        {
            _traceWork = null;
            _traceActive = null;
            _nextTraceTick = Environment.TickCount64 + TraceStartGapMillis;
            if (!_closed)
            {
                UpdateTraceOverlay();
            }
        }
    }

    /// @brief 設定変更では過去の結果と未完了の調査を引き継がない。
    private void ResetTraces()
    {
        _traceWork?.Cancel();
        _traceActive = null;
        _traceResults.Clear();
        UpdateTraceOverlay();
    }

    private static IPAddress? ExternalAddress(string key)
    {
        if (key.StartsWith("remote:", StringComparison.Ordinal) && IPAddress.TryParse(key.AsSpan(7), out var address))
        {
            return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        }
        return null;
    }

    /// @brief 選択した線を優先する。未選択時も完了済みの線を一本だけプレビューする。
    private (MapEdge? Edge, IPAddress? Target) TraceSelection()
    {
        if (_graph is not { } graph)
        {
            return (null, null);
        }
        var selectedEdge = graph.Edges.FirstOrDefault(e => e.Key == _selected);
        if (selectedEdge is not null)
        {
            return (selectedEdge, ExternalAddress(selectedEdge.RightNode));
        }
        var node = graph.Nodes.FirstOrDefault(n => IsExternal(n) && (n.Key == _selected ||
            _selected?.StartsWith(n.Key + "/", StringComparison.Ordinal) == true));
        if (node is not null)
        {
            return (graph.Edges.FirstOrDefault(e => e.RightNode == node.Key), ExternalAddress(node.Key));
        }
        if (_selected is not null)
        {
            return (null, null);
        }
        var preview = graph.Edges.FirstOrDefault(e => ExternalAddress(e.RightNode) is { } ip &&
            (_traceResults.ContainsKey(ip) || ip.Equals(_traceActive)));
        return preview is null ? (null, null) : (preview, ExternalAddress(preview.RightNode));
    }

    /// @brief 調査のホップを選択中の通信線に重ねる。点の座標は地理的位置ではない。
    private void UpdateTraceOverlay()
    {
        foreach (var item in _traceMarkers)
        {
            _canvas.Children.Remove(item);
        }
        _traceMarkers.Clear();
        _traceStrip.Children.Clear();
        _traceStrip.IsVisible = false;
        if (_showingReplay) return;
        var (edge, target) = TraceSelection();
        if (!_preferences.Display.TraceVisibleHosts || target is null)
        {
            return;
        }
        if (_traceResults.TryGetValue(target, out var previous))
        {
            _traceStrip.IsVisible = true;
            var result = previous.Result;
            var status = result.Failed ? "調査失敗・結果不完全" : result.Reached ? "宛先応答あり" : "宛先応答なし／上限";
            var label = target.Equals(_traceActive) ? "経路を再調査中（前回結果）" : "経路調査（ICMP・参考）";
            _traceStrip.Children.Add(SectionTitle($"{label}   {target}   {result.At:HH:mm:ss}   {status}"));
            AddTraceStrip(result);
            if (edge is not null && _displayRoutes.TryGetValue(edge.Key, out var route))
            {
                AddTraceMarkers(route, result);
            }
        }
        else if (target.Equals(_traceActive))
        {
            _traceStrip.IsVisible = true;
            _traceStrip.Children.Add(SectionTitle($"経路調査中（ICMP）   {target}"));
        }
    }

    private void AddTraceStrip(MapTraceResult result)
    {
        var rows = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        rows.Children.Add(Label("この PC  →"));
        foreach (var hop in result.Hops)
        {
            var label = Label($"{hop.Number:D2}  {hop.Address?.ToString() ?? "応答なし"}");
            label.TextWrapping = TextWrapping.NoWrap;
            rows.Children.Add(new Border { Padding = new Thickness(6, 3), CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1), BorderBrush = MapBrush(RemoteScopeColor),
                Child = TraceHopCaption(hop, result, label) });
        }
        _traceStrip.Children.Add(new ScrollViewer { Content = rows,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
    }

    private Control TraceHopCaption(MapTraceHop hop, MapTraceResult result, TextBlock label)
    {
        bool destination = result.Reached && hop.Number == result.Hops.Length;
        var icon = destination ? Label("◎") : hop.Address is null ? Label("?") : null;
        Control glyph = icon is not null ? icon : new Avalonia.Controls.Shapes.Path { Data = RouterGlyph,
            Width = 22, Height = 14, Stretch = Stretch.Uniform, Stroke = MapBrush(RemoteScopeColor),
            StrokeThickness = 1, VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { glyph, label } };
        ToolTip.SetTip(content, destination ? "宛先" : hop.Address is null ? "応答なし" : "応答した中継点（ルーター）");
        return content;
    }

    private void AddTraceMarkers(MapPoint[] route, MapTraceResult result)
    {
        double length = 0;
        for (int i = 1; i < route.Length; i++)
        {
            length += MapFlowMotion.Distance(route[i - 1], route[i]);
        }
        // 宛先の箱は既に図にあるので、線上には中継点だけを追加する。
        int hopCount = Math.Max(0, result.Hops.Length - (result.Reached ? 1 : 0));
        int visible = Math.Min(hopCount, Math.Max(0, (int)(length / 51) - 1));
        for (int i = 0; i < visible; i++)
        {
            // 短い線では点の重なりを避け、すべてのホップは下の横スクロール欄に残す。
            int index = (i + 1) * hopCount / visible - 1;
            var hop = result.Hops[index];
            var point = MapFlowMotion.Sample(route, (i + 1.0) / (visible + 1), reverse: false);
            IBrush color = MapBrush(hop.Address is null ? Muted : RemoteScopeColor);
            var caption = new TextBlock { Text = hop.Number.ToString(), Foreground = color, FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            double markerWidth = hop.Address is null ? 30 : 43;
            var marker = new Border { Width = markerWidth, Height = 25, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1.5),
                BorderBrush = color, Background = MapBrush(CanvasSurface), Child = TraceHopCaption(hop, result, caption), IsHitTestVisible = false };
            AddAt(new Point(point.X - markerWidth / 2, point.Y - 12.5), marker);
            _traceMarkers.Add(marker);
        }
    }
}
