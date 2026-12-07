using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using TrafficLab;

namespace ShareFileWatch;

/// <summary>メッセージまたは共通型から、参照先の共通型へ向かう直接参照。</summary>
internal sealed record MessageReferenceEdge(string Source, string Target, IReadOnlyList<string> Fields);

internal sealed record MessageReferenceNode(string Name, MessageFormat? Definition, int Column);

internal sealed record MessageReferenceLayout(IReadOnlyList<MessageReferenceNode> Nodes, IReadOnlyList<MessageReferenceEdge> Edges)
{
    internal static MessageReferenceLayout Build(IReadOnlyList<MessageFormat> definitions, string? relatedTo = null)
    {
        var byName = definitions.Where(item => !string.IsNullOrWhiteSpace(item.Name))
            .GroupBy(item => item.Name, StringComparer.Ordinal)
            .ToDictionary(items => items.Key, items => items.First(), StringComparer.Ordinal);
        var edges = byName.Values.SelectMany(item => item.Fields
                .Select(field => (field.Name, Target: ReferenceTarget(field)))
                .Where(field => !string.IsNullOrWhiteSpace(field.Target))
                .GroupBy(field => field.Target, StringComparer.Ordinal)
                .Select(fields => new MessageReferenceEdge(item.Name, fields.Key!, fields.Select(field => field.Name).ToArray())))
            .ToArray();
        var names = byName.Keys.Concat(edges.Select(edge => edge.Target)).Distinct(StringComparer.Ordinal).ToArray();
        if (relatedTo is not null && byName.ContainsKey(relatedTo))
        {
            var related = Reach(relatedTo, edges, ancestors: false);
            related.UnionWith(Reach(relatedTo, edges, ancestors: true));
            names = names.Where(related.Contains).ToArray();
            edges = edges.Where(edge => related.Contains(edge.Source) && related.Contains(edge.Target)).ToArray();
        }

        // 非循環の参照は左から右に並べる。保存前の循環参照は残して、同じ列でも矢印を描く。
        var incoming = names.ToDictionary(name => name, _ => 0, StringComparer.Ordinal);
        var outgoing = edges.ToLookup(edge => edge.Source, StringComparer.Ordinal);
        foreach (var edge in edges) incoming[edge.Target]++;
        var columns = names.ToDictionary(name => name, _ => 0, StringComparer.Ordinal);
        var pending = new Queue<string>(names.Where(name => incoming[name] == 0));
        while (pending.TryDequeue(out string? from))
        {
            foreach (var edge in outgoing[from])
            {
                columns[edge.Target] = Math.Max(columns[edge.Target], columns[from] + 1);
                if (--incoming[edge.Target] == 0) pending.Enqueue(edge.Target);
            }
        }
        int cycleColumn = columns.Values.DefaultIfEmpty(0).Max();
        return new(names.Select(name => new MessageReferenceNode(name,
            byName.GetValueOrDefault(name) is { } definition && (definition.IsStructure || !edges.Any(edge => edge.Target == name))
                ? definition : null,
            incoming[name] == 0 ? columns[name] : cycleColumn)).ToArray(), edges);
    }

    internal static string? ReferenceTarget(MessageField field) => field.Kind switch
    {
        "UInt" => field.EnumType,
        "Struct" or "Repeat" => field.Structure,
        _ => null
    };

    private static HashSet<string> Reach(string start, IEnumerable<MessageReferenceEdge> edges, bool ancestors)
    {
        var links = edges.ToLookup(edge => ancestors ? edge.Target : edge.Source, StringComparer.Ordinal);
        var found = new HashSet<string>(StringComparer.Ordinal) { start };
        var pending = new Queue<string>();
        pending.Enqueue(start);
        while (pending.TryDequeue(out string? source))
        {
            foreach (var edge in links[source])
            {
                string target = ancestors ? edge.Source : edge.Target;
                if (found.Add(target)) pending.Enqueue(target);
            }
        }
        return found;
    }
}

/// <summary>定義間の直接参照を矢印で示し、ノードから定義へ移動できる部品。</summary>
internal sealed class MessageReferenceGraph : UserControl
{
    private const double BoxWidth = 152, BoxHeight = 52, ColumnPitch = 250, RowPitch = 70, Inset = 18;
    private static readonly IBrush EdgeBrush = Brushes.SlateGray, AccentBrush = Brushes.DodgerBlue;
    private static readonly IBrush SelectedFill = new SolidColorBrush(Color.FromArgb(0x40, 0x1E, 0x90, 0xFF));
    private readonly Canvas _graph = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _related = new() { Content = "選択中の定義と関係する型だけ", IsChecked = true };
    private readonly Action<MessageFormat> _openDefinition;
    private readonly Action<MessageFormat, MessageField>? _forkReference;
    private IReadOnlyList<MessageFormat> _definitions = [];
    private MessageFormat? _selected;
    private string? _signature;
    private MessageFormat[] _drawn = [];
    private MessageFormat? _drawnSelection;
    private string? _drawnCenter;

    internal MessageReferenceGraph(Action<MessageFormat> openDefinition, Action<MessageFormat, MessageField>? forkReference = null)
    {
        _graph.Bind(BackgroundProperty, DesktopAppearance.Resource("Kw.WindowBackground"));
        _openDefinition = openDefinition;
        _forkReference = forkReference;
        var controls = new StackPanel
        {
            Margin = new Thickness(8), Spacing = 4,
            Children = { new TextBlock { Text = "参照元 → 参照先（共通型）　ノードをダブルクリックして定義へ移動", TextWrapping = TextWrapping.Wrap },
                _related, _summary }
        };
        _related.IsCheckedChanged += (_, _) => RenderGraph();
        var panel = new DockPanel();
        DockPanel.SetDock(controls, Avalonia.Controls.Dock.Top);
        panel.Children.Add(controls);
        panel.Children.Add(new ScrollViewer
        {
            Content = _graph, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        });
        AutomationProperties.SetAutomationId(_graph, "MessageDefinitionReferenceGraph");
        Content = panel;
    }

    internal void Refresh(IReadOnlyList<MessageFormat> definitions, MessageFormat? selected = null)
    {
        _definitions = definitions;
        _selected = selected;
        RenderGraph();
    }

    private void RenderGraph()
    {
        string? center = _related.IsChecked == true ? _selected?.Name : null;
        _related.IsEnabled = _selected is not null;
        // フィールドの幅など、参照関係に影響しない変更では UI を作り直さない。
        string signature = string.Join("\n", _definitions.Select(item =>
            string.Join("\t", item.Name, item.Names?.Japanese, item.IsStructure, item.IsEnum,
                string.Join("\t", item.Fields.Where(field => MessageReferenceLayout.ReferenceTarget(field) is not null)
                    .Select(field => $"{field.Name}={MessageReferenceLayout.ReferenceTarget(field)}")))));
        if (signature == _signature && _drawn.SequenceEqual(_definitions) && ReferenceEquals(_drawnSelection, _selected)
            && _drawnCenter == center) return;
        _signature = signature;
        _drawn = _definitions.ToArray();
        _drawnSelection = _selected;
        _drawnCenter = center;

        var layout = MessageReferenceLayout.Build(_definitions, center);
        _summary.Text = layout.Nodes.Count == 0 ? "表示する定義がありません。" :
            $"定義 {layout.Nodes.Count} 件・参照 {layout.Edges.Count} 本　青：表示中　赤：未定義の参照先";
        _graph.Children.Clear();
        var boxes = new Dictionary<string, Rect>(StringComparer.Ordinal);
        foreach (var group in layout.Nodes.GroupBy(node => node.Column))
        {
            int row = 0;
            foreach (var node in group)
            {
                boxes.Add(node.Name, new Rect(Inset + group.Key * ColumnPitch, Inset + (group.Key % 2) * 14 + row++ * RowPitch, BoxWidth, BoxHeight));
            }
        }
        _graph.Width = boxes.Values.Select(box => box.Right).DefaultIfEmpty(1).Max() + Inset + 36;
        _graph.Height = boxes.Values.Select(box => box.Bottom).DefaultIfEmpty(1).Max() + Inset;
        var wires = MessageReferenceWires.Arrange(layout.Edges, boxes, (int)_graph.Width, (int)_graph.Height,
            ColumnPitch, Inset / 2);
        var wireOrder = wires.OrderBy(wire => IsHighlighted(wire.Edge)).ToArray();
        foreach (var wire in wireOrder) DrawStroke(wire.Path.Points, WireBrush(wire.Edge));
        // 通常線をすべて描いてから、交差箇所の下の線だけを背景色で短く隠す。
        foreach (var wire in wireOrder)
        {
            foreach (var bridge in wire.Path.Bridges)
            {
                var mask = DrawStroke(bridge[1..^1], null, width: 7);
                mask.Bind(Shape.StrokeProperty, new Binding(nameof(Background)) { Source = _graph });
                var arch = DrawStroke(bridge, WireBrush(wire.Edge));
                AutomationProperties.SetAutomationId(arch, "MessageDefinitionReferenceBridge");
            }
        }
        // 矢印の先端は線の交差判定に含めない。
        foreach (var wire in wireOrder)
        {
            var end = wire.Path.Points[^1];
            int arrowX = end.X + (wire.EnterFromRight ? 7 : -7);
            DrawStroke([new(arrowX, end.Y - 5), end, new(arrowX, end.Y + 5)], WireBrush(wire.Edge));
        }
        foreach (var node in layout.Nodes) DrawNode(node, boxes[node.Name], layout.Edges);
    }

    private bool IsHighlighted(MessageReferenceEdge edge) => edge.Source == _selected?.Name || edge.Target == _selected?.Name;

    private IBrush WireBrush(MessageReferenceEdge edge) => IsHighlighted(edge) ? AccentBrush : EdgeBrush;

    private Polyline DrawStroke(MapPoint[] path, IBrush? brush, double width = 1.5)
    {
        var stroke = new Polyline
        {
            Points = path.Select(point => new Point(point.X, point.Y)).ToArray(), Stroke = brush,
            StrokeThickness = width, StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round, IsHitTestVisible = false
        };
        _graph.Children.Add(stroke);
        return stroke;
    }

    /// <summary>矢印のどちら側からでも、参照元と項目を指定して 1 つだけ参照先を分離できる。</summary>
    private ContextMenu? ReferenceMenu(MessageReferenceNode node, IReadOnlyList<MessageReferenceEdge> edges)
    {
        if (_forkReference is null) return null;
        var menu = new ContextMenu();
        var split = new MenuItem { Header = "別の共通型に分離" };
        foreach (var edge in edges.Where(edge => edge.Source == node.Name || edge.Target == node.Name))
        {
            var owner = _definitions.FirstOrDefault(item => item.Name == edge.Source);
            if (owner is null || !_definitions.Any(item => item.IsStructure && item.Name == edge.Target)) continue;

            foreach (var field in owner.Fields.Where(field => field.Kind is "Struct" or "Repeat" && field.Structure == edge.Target))
            {
                var option = new MenuItem { Header = $"{owner.Name}.{field.Name} → {edge.Target}" };
                option.Click += (_, _) => _forkReference(owner, field);
                split.Items.Add(option);
            }
        }
        if (split.Items.Count == 0) return null;
        menu.Items.Add(split);
        return menu;
    }

    private void DrawNode(MessageReferenceNode node, Rect box, IReadOnlyList<MessageReferenceEdge> edges)
    {
        var item = node.Definition;
        string kind = item is null ? "未定義" : item.IsEnum ? "列挙型" : item.IsStructure ? "共通型" : "メッセージ";
        string title = string.IsNullOrWhiteSpace(item?.Names?.Japanese) ? node.Name : item.Names.Japanese;
        bool selected = ReferenceEquals(item, _selected) && item is not null;
        var lines = new StackPanel
        {
            Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = selected ? kind + "・表示中" : kind, FontSize = 11, Opacity = 0.85 } }
        };
        var button = new Button
        {
            Width = box.Width, Height = box.Height, Content = lines, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center, IsEnabled = item is not null,
            BorderBrush = item is null ? Brushes.IndianRed : selected ? AccentBrush : EdgeBrush,
            BorderThickness = new Thickness(selected || item is null ? 2 : 1)
        };
        if (selected) button.Background = SelectedFill;
        AutomationProperties.SetName(button, $"{kind} {node.Name}");
        AutomationProperties.SetHelpText(button, selected ? "表示中の定義" : "ダブルクリックまたは Enter で定義を表示");
        var outgoing = edges.Where(edge => edge.Source == node.Name)
            .Select(edge => $"→ {edge.Target}（{string.Join("、", edge.Fields)}）");
        var incoming = edges.Where(edge => edge.Target == node.Name).Select(edge => $"← {edge.Source}");
        ToolTip.SetTip(button, string.Join("\n", new[] { $"{kind}：{node.Name}" }.Concat(outgoing).Concat(incoming)));
        if (item is not null)
        {
            button.AddHandler(DoubleTappedEvent, (_, e) =>
            {
                _openDefinition(item);
                e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            button.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Avalonia.Input.Key.Enter || e.KeyModifiers != Avalonia.Input.KeyModifiers.None) return;
                _openDefinition(item);
                e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            button.ContextMenu = ReferenceMenu(node, edges);
        }
        Canvas.SetLeft(button, box.X);
        Canvas.SetTop(button, box.Y);
        _graph.Children.Add(button);
    }
}
