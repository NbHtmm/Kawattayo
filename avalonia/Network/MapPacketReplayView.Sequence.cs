using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace ShareFileWatch;

internal sealed partial class MapPacketReplayView
{
    private Button BuildSequenceButton()
    {
        var button = new Button { Content = "シーケンス図…" };
        AutomationProperties.SetAutomationId(button, "MapReplaySequence");
        button.Click += (_, _) => ShowSequenceDiagram("現在の再生対象");
        return button;
    }

    /// @brief 開いている再生フィルターを基準に、記録済みパケットだけで図を作る。
    internal Window? ShowSequenceDiagram(string title, string? nodeKey = null, string? pinKey = null, string? flowKey = null)
    {
        if (_closed || _recording is null)
        {
            return null;
        }
        Pause();
        var positions = MapReplaySequence.FindPositions(_filtered, _topology, nodeKey, pinKey, flowKey);
        var catalog = _messageCatalog;
        var dialog = new SequenceDialog(title, _filtered, positions, _index,
            packet => IdentifyPacket(packet).Label, packet => IdentifyExportPacket(catalog, packet),
            SeekFromSequence, _owner.ActualThemeVariant, _snapshotHostNames());
        _ = dialog.ShowDialog(_owner);
        return dialog;
    }

    private void SeekFromSequence(int index)
    {
        Pause();
        Seek(index);
    }

    /// @brief 時系列をページ化し、表示中のパケットだけをデコード・描画する。
    private sealed partial class SequenceDialog : Window
    {
        private const double TimeWidth = 146;
        private const double LaneWidth = 188;
        private const double HeaderHeight = 56;
        private const double RowHeight = 44;
        private readonly MapReplayRow[] _rows;
        private readonly int[] _positions;
        private readonly int _current;
        private readonly Func<MapReplayPacket, string> _identify;
        private readonly Action<int> _seek;
        private readonly IReadOnlyDictionary<string, string> _hostNames;
        private readonly IBrush _arrowTint;
        private readonly IBrush _laneTint;
        private readonly ScrollViewer _scroll = new()
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top
        };
        private readonly TextBlock _pageStatus = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly Button _back = new() { Content = "前のページ" };
        private readonly Button _next = new() { Content = "次のページ" };
        private int _page;

        internal SequenceDialog(string scope, MapReplayRow[] rows, int[] positions, int current,
            Func<MapReplayPacket, string> identify, Func<MapReplayPacket, string> identifyExport, Action<int> seek,
            ThemeVariant variant, IReadOnlyDictionary<string, string> hostNames)
        {
            _rows = rows;
            _positions = positions;
            _current = current;
            _identify = identify;
            _seek = seek;
            _hostNames = hostNames;
            _identifyExport = identifyExport;
            _scope = scope;
            RequestedThemeVariant = variant;
            bool dark = variant == ThemeVariant.Dark;
            _laneTint = new SolidColorBrush(Color.Parse(dark ? "#74819B" : "#66748A"));
            _arrowTint = new SolidColorBrush(Color.Parse(dark ? "#A6C7FF" : "#305A96"));
            _page = MapReplaySequence.PageNear(positions, current);
            Title = "通信シーケンス図";
            Width = 1050;
            Height = 720;
            MinWidth = 620;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            AutomationProperties.SetAutomationId(this, "MapReplaySequenceWindow");
            AutomationProperties.SetAutomationId(_back, "MapReplaySequencePrevious");
            AutomationProperties.SetAutomationId(_next, "MapReplaySequenceNext");
            AutomationProperties.SetAutomationId(_pageStatus, "MapReplaySequenceStatus");
            ApplySequenceAppearance(dark);
            Content = BuildContent(scope);
            _back.Click += (_, _) => ChangePage(_page - 1);
            _next.Click += (_, _) => ChangePage(_page + 1);
            ChangePage(_page);
        }

        private void ApplySequenceAppearance(bool dark)
        {
            Background = Brush.Parse(dark ? "#20242B" : "#F5F6F8");
            Foreground = Brush.Parse(dark ? "#E4ECF6" : "#202731");
            _scroll.Background = Brush.Parse(dark ? "#11151C" : "#FFFFFF");
            var buttonSurface = Brush.Parse(dark ? "#273648" : "#E5EDF5");
            var hoverSurface = Brush.Parse(dark ? "#354B64" : "#D4E6FA");
            var border = Brush.Parse(dark ? "#4E6179" : "#B7C8DC");
            var muted = Brush.Parse(dark ? "#A0B2C6" : "#52657A");
            Styles.Add(new Style(selector => selector.Is<Button>())
            {
                Setters = { new Setter(Button.BackgroundProperty, buttonSurface),
                    new Setter(Button.ForegroundProperty, Foreground),
                    new Setter(Button.BorderBrushProperty, border) }
            });
            Styles.Add(new Style(selector => selector.Is<Button>().Class(":pointerover")
                .Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, hoverSurface),
                    new Setter(ContentPresenter.ForegroundProperty, Foreground) }
            });
            Styles.Add(new Style(selector => selector.Is<Button>().Class(":disabled")
                .Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, buttonSurface),
                    new Setter(ContentPresenter.ForegroundProperty, muted) }
            });
        }

        private Control BuildContent(string scope)
        {
            var close = new Button { Content = "閉じる" };
            close.Click += (_, _) => Close();
            var header = new WrapPanel { ItemSpacing = 8, LineSpacing = 4,
                Children = { _back, _next, _pageStatus, BuildExportButton(), close } };
            var layout = new DockPanel { Margin = new Thickness(14) };
            var heading = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 10), Children =
            {
                new TextBlock { Text = scope, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = "記録されたパケットを時刻順に表示します。時刻を押すと、そのパケットへ移動します。", TextWrapping = TextWrapping.Wrap },
                header, _exportStatus
            } };
            DockPanel.SetDock(heading, PanelDock.Top);
            layout.Children.Add(heading);
            layout.Children.Add(_scroll);
            return layout;
        }

        private void ChangePage(int page)
        {
            int pages = (_positions.Length + MapReplaySequence.PageSize - 1) / MapReplaySequence.PageSize;
            _page = Math.Clamp(page, 0, Math.Max(0, pages - 1));
            _back.IsEnabled = _page > 0;
            _next.IsEnabled = _page + 1 < pages;
            if (pages == 0)
            {
                _scroll.Content = new TextBlock { Text = "この対象に表示できる通信はありません。", Margin = new Thickness(8) };
                return;
            }
            _pageStatus.Text = $"{_page + 1:N0} / {pages:N0} ページ（{_positions.Length:N0} パケット）";
            int begin = _page * MapReplaySequence.PageSize;
            int[] visible = _positions.Skip(begin).Take(MapReplaySequence.PageSize).ToArray();
            _scroll.Content = BuildChart(visible);
            _scroll.Offset = Vector.Zero;
        }

        private Canvas BuildChart(int[] visible)
        {
            var lanes = new Dictionary<string, (int Column, string Label)>(StringComparer.Ordinal);
            foreach (int position in visible)
            {
                var row = _rows[position];
                lanes.TryAdd(row.SourceKey, (lanes.Count, MapReplaySequence.DisplayEndpoint(row.SourceKey, row.SourceLabel, _hostNames)));
                lanes.TryAdd(row.DestinationKey, (lanes.Count, MapReplaySequence.DisplayEndpoint(row.DestinationKey, row.DestinationLabel, _hostNames)));
            }
            double height = HeaderHeight + visible.Length * RowHeight + 16;
            var chart = new Canvas { Width = TimeWidth + lanes.Count * LaneWidth + 30, Height = height,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8) };
            foreach (var lane in lanes.Values)
            {
                double x = LaneX(lane.Column);
                DrawLine(chart, x, HeaderHeight - 14, x, height, _laneTint, .7);
                var label = new TextBlock { Text = lane.Label, Width = LaneWidth - 12, Height = 36,
                    TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center,
                    FontWeight = FontWeight.SemiBold };
                ToolTip.SetTip(label, lane.Label);
                Place(chart, label, x - (LaneWidth - 12) / 2, 3);
            }
            for (int index = 0; index < visible.Length; index++)
            {
                int position = visible[index];
                var row = _rows[position];
                DrawPacket(chart, position, index, LaneX(lanes[row.SourceKey].Column), LaneX(lanes[row.DestinationKey].Column));
            }
            return chart;
        }

        private void DrawPacket(Canvas chart, int position, int rowNumber, double source, double destination)
        {
            var row = _rows[position];
            var packet = row.Packet;
            double y = HeaderHeight + rowNumber * RowHeight;
            bool current = position == _current;
            string time = packet.Time?.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "時刻不明";
            string tooltip = $"{row.SourceLabel} ({packet.Source}) → {row.DestinationLabel} ({packet.Destination})";
            var button = new Button { Content = (current ? "▶ " : "") + $"#{position + 1}  {time}", Height = 28, FontSize = 12 };
            AutomationProperties.SetAutomationId(button, "MapReplaySequenceJump" + position.ToString(CultureInfo.InvariantCulture));
            AutomationProperties.SetName(button, $"パケット {position + 1} {time} {tooltip}");
            ToolTip.SetTip(button, row.File + " #" + packet.Number);
            button.Click += (_, _) => { _seek(position); Close(); };
            Place(chart, button, 0, y - 8);

            bool self = source == destination;
            DrawArrow(chart, source, destination, y + 16, _arrowTint, self, current);
            string? message = _identify(packet);
            var label = new TextBlock
            {
                Text = message is "" or "—" ? packet.Protocol : $"{packet.Protocol} · {message}",
                Width = self ? LaneWidth - 18 : Math.Max(LaneWidth - 18, Math.Abs(destination - source) - 10),
                FontSize = 12, TextAlignment = self ? TextAlignment.Left : TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = current ? FontWeight.Bold : FontWeight.Normal
            };
            ToolTip.SetTip(label, $"{label.Text}\n{tooltip}");
            Place(chart, label, self ? source + 6 : Math.Min(source, destination) + 5, y - 4);
        }

        private static void DrawArrow(Canvas chart, double source, double destination, double y, IBrush tint, bool self, bool current)
        {
            double weight = current ? 2.6 : 1.4;
            if (self)
            {
                DrawLine(chart, source, y, source + 32, y, tint, weight);
                DrawLine(chart, source + 32, y, source + 32, y + 10, tint, weight);
                DrawLine(chart, source + 32, y + 10, source, y + 10, tint, weight);
                source += 32;
                y += 10;
            }
            else
            {
                DrawLine(chart, source, y, destination, y, tint, weight);
            }
            double tail = destination + (source < destination ? -7 : 7);
            DrawLine(chart, tail, y - 4, destination, y, tint, weight);
            DrawLine(chart, tail, y + 4, destination, y, tint, weight);
        }

        private static double LaneX(int column) => TimeWidth + LaneWidth * (column + 0.5);

        private static void DrawLine(Canvas chart, double x1, double y1, double x2, double y2, IBrush brush, double thickness)
        {
            chart.Children.Add(new Line { StartPoint = new Point(x1,y1), EndPoint = new Point(x2,y2),
                Stroke = brush, StrokeThickness = thickness, IsHitTestVisible = false });
        }

        private static void Place(Canvas chart, Control control, double x, double y)
        {
            Canvas.SetLeft(control, x);
            Canvas.SetTop(control, y);
            chart.Children.Add(control);
        }
    }
}
