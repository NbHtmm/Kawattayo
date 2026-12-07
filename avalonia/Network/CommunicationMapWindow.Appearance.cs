using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private const string Surface = "Map.Surface";
    private const string CanvasSurface = "Map.Canvas";
    private const string Divider = "Map.Divider";
    private const string Muted = "Map.Muted";
    private const string AccentSurface = "Map.AccentSurface";
    private const string AccentText = "Map.AccentText";
    private const string GridDot = "Map.GridDot";
    private const string PulseRim = "Map.PulseRim";
    private const string TcpColor = "Map.Tcp";
    private const string UdpColor = "Map.Udp";
    private const string SelectionColor = "Map.Selection";
    private const string LocalNodeSurface = "Map.LocalNodeSurface";
    private const string SelectedSurface = "Map.SelectedSurface";
    private const string LocalNodeBorder = "Map.LocalNodeBorder";
    private const string RemoteNodeBorder = "Map.RemoteNodeBorder";
    private const string LocalScopeColor = "Map.LocalScope";
    private const string RemoteScopeColor = "Map.RemoteScope";
    private const string ObserveActiveColor = "Map.ObserveActive";
    private const string ObserveWarningColor = "Map.ObserveWarning";
    private const string LocalZone = "Map.LocalZone";
    private const string RemoteZone = "Map.RemoteZone";
    private const string RemoteSurface = "Map.RemoteSurface";
    private readonly TextBlock _mapCount = Label("プロセス未選択"); //!< 現在の図に表示している件数

    /// @brief 通信マップだけで配色を上書きし、共通設定のテーマに追従する。
    private void InstallMapAppearance()
    {
        Resources.ThemeDictionaries[ThemeVariant.Light] = MapPalette(false);
        Resources.ThemeDictionaries[ThemeVariant.Dark] = MapPalette(true);
        Styles.Add(new Style(s => s.Is<Border>().Class("map-card"))
        {
            Setters = { new Setter(Border.BackgroundProperty, DesktopAppearance.Resource(Surface)),
                new Setter(Border.BorderBrushProperty, DesktopAppearance.Resource(Divider)) }
        });
        Styles.Add(new Style(s => s.Is<Border>().Class("map-table-header"))
        {
            Setters = { new Setter(Border.BackgroundProperty, DesktopAppearance.Resource(CanvasSurface)) }
        });
        Styles.Add(new Style(s => s.Is<Border>().Class("map-table-row"))
        {
            Setters = { new Setter(Border.BorderBrushProperty, DesktopAppearance.Resource(Divider)) }
        });
        Styles.Add(new Style(s => s.Is<TextBlock>().Class("map-muted"))
        {
            Setters = { new Setter(TextBlock.ForegroundProperty, DesktopAppearance.Resource(Muted)) }
        });
        Styles.Add(new Style(s => s.Is<Button>().Class("map-mock-action"))
        {
            Setters = { new Setter(Button.BackgroundProperty, DesktopAppearance.Resource(Surface)),
                new Setter(Button.ForegroundProperty, DesktopAppearance.Resource(Muted)) }
        });
        Styles.Add(new Style(s => s.Is<Button>().Class("map-mock-action").Class(":disabled")
            .Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, DesktopAppearance.Resource(CanvasSurface)),
                new Setter(ContentPresenter.ForegroundProperty, DesktopAppearance.Resource(Muted)),
                new Setter(ContentPresenter.OpacityProperty, 0.72) }
        });
        Styles.Add(new Style(s => s.Is<Button>().Class("map-accent"))
        {
            Setters = { new Setter(Button.BackgroundProperty, DesktopAppearance.Resource(AccentSurface)),
                new Setter(Button.ForegroundProperty, DesktopAppearance.Resource(AccentText)) }
        });
        ActualThemeVariantChanged += (_, _) =>
        {
            // 共通設定でテーマが変わっても、観測状態そのものは変えない。
            if (_observationButton is not null)
            {
                UpdateObservationStatus();
            }
            if (_showingReplay) RefreshReplayTopology(force: true);
            else Render(true);
        };
    }

    /// @brief 意味別に色を持たせ、選択色とTCP・UDPの識別を分ける。
    private static ResourceDictionary MapPalette(bool dark) => new()
    {
        ["Map.MockOutline"] = Brush.Parse(dark ? "#D1A5FF" : "#61369E"),
        [Surface] = Brush.Parse(dark ? "#1D2633" : "#FFFFFF"),
        [CanvasSurface] = Brush.Parse(dark ? "#11151C" : "#F7F8FA"),
        [Divider] = Brush.Parse(dark ? "#374557" : "#D6E0EC"),
        [Muted] = Brush.Parse(dark ? "#AEC0D5" : "#52657A"),
        [AccentSurface] = Brush.Parse(dark ? "#244361" : "#DCEEFF"),
        [AccentText] = Brush.Parse(dark ? "#D2EBFF" : "#164D7C"),
        [GridDot] = Brush.Parse(dark ? "#202A36" : "#E1E7ED"),
        [PulseRim] = Brush.Parse(dark ? "#FFFFFF" : "#202731"),
        [TcpColor] = Brush.Parse(dark ? "#63CBFF" : "#075CAB"),
        [UdpColor] = Brush.Parse(dark ? "#FFB354" : "#9C4200"),
        [SelectionColor] = Brush.Parse(dark ? "#54DFC4" : "#0A766D"),
        [LocalNodeSurface] = Brush.Parse(dark ? "#293746" : "#E8EFF7"),
        [SelectedSurface] = Brush.Parse(dark ? "#1F3B3D" : "#DBF2EE"),
        [LocalNodeBorder] = Brush.Parse(dark ? "#829197" : "#67737B"),
        [RemoteNodeBorder] = Brush.Parse(dark ? "#C5A6DA" : "#88679C"),
        [LocalScopeColor] = Brush.Parse(dark ? "#8BCBF9" : "#275B89"),
        [RemoteScopeColor] = Brush.Parse(dark ? "#D3B8FF" : "#654389"),
        [ObserveActiveColor] = Brush.Parse(dark ? "#70E0A4" : "#176A42"),
        [ObserveWarningColor] = Brush.Parse(dark ? "#FFC978" : "#8C4409"),
        [LocalZone] = Brush.Parse(dark ? "#152331" : "#EAF3FD"),
        [RemoteZone] = Brush.Parse(dark ? "#281D33" : "#F3E9FA"),
        [RemoteSurface] = Brush.Parse(dark ? "#39294B" : "#E5D8F2")
    };

    /// @brief 描画準備と色見本で同じテーマのブラシを使う。
    private IBrush MapBrush(string key) => Resources.TryGetResource(key, ActualThemeVariant, out var value)
        && value is IBrush brush ? brush : Brushes.Transparent;

    /// @brief プロトコル色は選択中も配線上に残す。
    private IBrush ProtocolBrush(string protocol) => MapBrush(protocol == "UDP" ? UdpColor : TcpColor);

    /// @brief ペイン間の余白と境界を統一する。
    internal static Border Card(Control child) => new()
    {
        Classes = { "map-card" }, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
        ClipToBounds = true, Child = child
    };

    /// @brief カードを分けず、各ペインの冒頭に短い見出しを置く。
    private static TextBlock SectionTitle(string title) => new()
    {
        Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
    };

    /// @brief 補足文の強さを見出しより落とす。
    private static TextBlock Hint(string text)
    {
        var label = Label(text);
        label.Classes.Add("map-muted");
        return label;
    }

    /// @brief 左側にプロセス名とPIDを分けて表示し、一覧自体は伸縮させる。
    private Control ProcessPane()
    {
        _processList.Background = Brushes.Transparent;
        _processList.ItemTemplate = new FuncDataTemplate<MapProcessItem>((item, _) => item is null ? null :
            new StackPanel { Spacing = 2, Children = {
                new TextBlock { Text = item.DisplayName, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                Hint($"PID {item.Process.Pid}") } });
        var pane = new Grid { RowDefinitions = new("Auto,Auto,Auto,Auto,*,Auto"), Margin = new Thickness(10) };
        SetRow(pane, BuildSetControls(), 0);
        var processes = SectionTitle("プロセス");
        processes.Margin = new Thickness(0, 12, 0, 0);
        SetRow(pane, processes, 1);
        _search.Width = double.NaN;
        _search.Margin = new Thickness(0, 4, 0, 6);
        SetRow(pane, _search, 2);
        var filters = new WrapPanel { ItemSpacing = 5, Children = { _udpToggle, _externalToggle } };
        AutomationProperties.SetAutomationId(_udpToggle, "MapIncludeUdp");
        AutomationProperties.SetAutomationId(_externalToggle, "MapIncludeExternal");
        SetRow(pane, filters, 3);
        SetRow(pane, _processList, 4);
        _dropTarget.Classes.Add("map-muted");
        _dropTarget.Margin = new Thickness(0, 6, 0, 0);
        SetRow(pane, _dropTarget, 5);
        return Card(pane);
    }

    /// @brief 図の背景を描画と分離し、スクロール範囲に関係なく閲覧領域を覆う。
    private Control GraphPane()
    {
        // 見出し・境界・ノードを同じ座標でスクロールさせる。
        var scope = new Grid { ColumnDefinitions = { _localScopeColumn, new ColumnDefinition(GridLength.Star) } };
        var local = MapScopeHeading("内部（このPC）", LocalScopeColor, LocalZone);
        var remote = MapScopeHeading("外部（別ホスト）", RemoteScopeColor, RemoteZone);
        remote.BorderThickness = new Thickness(1, 0, 0, 1);
        Grid.SetColumn(remote, 1);
        scope.Children.Add(local);
        scope.Children.Add(remote);

        var backdrop = new MapDotGrid(this) { IsHitTestVisible = false };
        _scopeBackdrop = backdrop;
        void UpdateScopes()
        {
            bool showRemote = ShowExternalZone;
            if (local.Child is TextBlock label) label.Text = _showingReplay ? "記録した端点" : "内部（このPC）";
            remote.IsVisible = showRemote;
            scope.ColumnDefinitions[1].Width = showRemote ? GridLength.Star : new GridLength(0);
            UpdateScopeLayout(_externalZoneStart);
        }
        _externalToggle.IsCheckedChanged += (_, _) => UpdateScopes();
        UpdateScopes();

        var content = new Grid { RowDefinitions = new("Auto,*") };
        SetRow(content, scope, 0);
        // 余白のあるウィンドウでも、図と背景は同じ左上原点を使う。
        _canvas.HorizontalAlignment = HorizontalAlignment.Left;
        _canvas.VerticalAlignment = VerticalAlignment.Top;
        SetRow(content, new Grid { Children = { backdrop, _canvas } }, 1);
        var divider = CreateBoundaryGrip();
        Grid.SetRowSpan(divider, 2);
        content.Children.Add(divider);
        UpdateBoundaryGrip();
        var view = new ScrollViewer
        {
            // スクロールバーが箱やハンドルに重なってクリックを奪わないよう、専用の領域を取る。
            AllowAutoHide = false,
            Content = _zoomLayer, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _zoomLayer.Child = content;
        InstallMapInteractions(view);
        var legend = new WrapPanel { Margin = new Thickness(10, 5), Orientation = Orientation.Horizontal };
        AddLegend(legend, "● TCP", TcpColor);
        AddLegend(legend, "◆ UDP", UdpColor);
        AddLegend(legend, "→ 観測した向き", Muted);
        AddLegend(legend, "灰色＝通信休止・過去の接続", Muted);
        AddLegend(legend, "S / C 推定した役割", Muted);
        AddLegend(legend, "紫枠＝別ホスト", RemoteScopeColor);
        var replayLegend = new WrapPanel { Margin = new Thickness(10, 5), Orientation = Orientation.Horizontal, IsVisible = false };
        AddLegend(replayLegend, "強調線・矢印＝選択したパケットとその向き", SelectionColor);
        AddLegend(replayLegend, "ほかの線＝ここまでに記録された通信", Muted);
        AddLegend(replayLegend, "紫枠＝別ホスト（記録した PC の外）", RemoteScopeColor);
        AddLegend(legend, "空白をドラッグ：箱の範囲選択　右ドラッグ：表示の移動", Muted);
        AddLegend(replayLegend, "空白をドラッグ：箱の範囲選択　右ドラッグ：表示の移動", Muted);
        replayLegend.Children.Add(ReplayParticipantsSwitch());
        _updateScopeHeadings = () =>
        {
            UpdateScopes();
            // 再生トポロジーではライブの手動配置を変更しない。
            if (_replaySensitiveArrangement is { } arrange)
            {
                arrange.IsVisible = !_showingReplay;
            }
            legend.IsVisible = !_showingReplay;
            replayLegend.IsVisible = _showingReplay;
        };
        var panel = new Grid { RowDefinitions = new("*,Auto,Auto") };
        _mapCount.Classes.Add("map-muted");
        _mapCount.Margin = new Thickness(10, 0, 10, 2);
        var information = new StackPanel { Children = { _mapCount, new Grid { Children = { legend, replayLegend } } } };
        var controls = BuildGraphCornerControls();
        Grid.SetColumn(controls, 1);
        // 凡例と同じ下端に置き、箱・ピン・スクロールバーの当たり判定には重ねない。
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), Children = { information, controls } };
        SetRow(panel, view, 0);
        SetRow(panel, _traceStrip, 1);
        SetRow(panel, footer, 2);
        return Card(panel);
    }

    /// @brief 図の右下に小さな操作欄を置き、図の上端に操作用の行を設けない。
    private Control BuildGraphCornerControls()
    {
        var zoomOut = ActionButton("−", () => SetZoom(_zoom / 1.15));
        var zoomIn = ActionButton("＋", () => SetZoom(_zoom * 1.15));
        AutomationProperties.SetAutomationId(zoomOut, "MapZoomOut");
        AutomationProperties.SetAutomationId(zoomIn, "MapZoomIn");
        AutomationProperties.SetAutomationId(_zoomLabel, "MapZoomPercent");
        ToolTip.SetTip(zoomOut, "縮小（Ctrl＋ホイール）");
        ToolTip.SetTip(zoomIn, "拡大（Ctrl＋ホイール）");
        var actual = ActionButton("等倍", () => SetZoom(1));
        AutomationProperties.SetAutomationId(actual, "MapZoomActual");
        var fit = ActionButton("全体表示", FitMap);
        AutomationProperties.SetAutomationId(fit, "MapZoomFit");
        var arrange = ActionButton("再整列", ResetMapArrangement);
        _replaySensitiveArrangement = arrange;
        foreach (var button in new[] { zoomOut, zoomIn, actual, fit, arrange })
        {
            button.MinWidth = 22;
            button.MinHeight = 23;
            button.FontSize = 11;
            button.Padding = new Thickness(4, 1);
        }
        _zoomLabel.FontSize = 11;
        _zoomLabel.VerticalAlignment = VerticalAlignment.Center;
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 3,
            Children = { zoomOut, _zoomLabel, zoomIn, actual, fit, arrange }
        };
        var overlay = new Border
        {
            Child = controls, Padding = new Thickness(4), CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1), Margin = new Thickness(0, 1, 5, 3),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom
        };
        overlay.Bind(Border.BackgroundProperty, DesktopAppearance.Resource(Surface));
        overlay.Bind(Border.BorderBrushProperty, DesktopAppearance.Resource(Divider));
        AutomationProperties.SetAutomationId(overlay, "MapGraphCornerControls");
        return overlay;
    }

    private Control? _replaySensitiveArrangement;
    private readonly ColumnDefinition _localScopeColumn = new(GridLength.Star);
    private MapDotGrid? _scopeBackdrop;
    private int _externalZoneStart;

    private void UpdateScopeLayout(int boundary)
    {
        _externalZoneStart = boundary;
        _localScopeColumn.Width = ShowExternalZone ? new GridLength(boundary) : GridLength.Star;
        _scopeBackdrop?.InvalidateVisual();
        UpdateBoundaryGrip();
    }

    private static Border MapScopeHeading(string title, string accent, string background)
    {
        var label = SectionTitle(title);
        label.Bind(TextBlock.ForegroundProperty, DesktopAppearance.Resource(accent));
        var heading = new Border { Child = label, Padding = new Thickness(12, 6),
            BorderThickness = new Thickness(0, 0, 0, 1), IsHitTestVisible = false };
        heading.Bind(Border.BackgroundProperty, DesktopAppearance.Resource(background));
        heading.Bind(Border.BorderBrushProperty, DesktopAppearance.Resource(accent));
        return heading;
    }

    /// @brief 色と記号を併記し、色だけに意味を持たせない。
    private void AddLegend(WrapPanel panel, string text, string resource)
    {
        var label = Label(text);
        label.Margin = new Thickness(0, 0, 12, 2);
        label.Foreground = MapBrush(resource);
        ActualThemeVariantChanged += (_, _) => label.Foreground = MapBrush(resource);
        panel.Children.Add(label);
    }

    /// @brief 右の詳細欄は、見出しを残したまま中身だけをスクロールする。
    private Control DetailPane()
    {
        var header = SectionTitle("インスペクター");
        header.Margin = new Thickness(10, 8, 10, 0);
        var pane = new Grid { RowDefinitions = new("Auto,*") };
        SetRow(pane, header, 0);
        SetRow(pane, new ScrollViewer { Content = _details }, 1);
        return Card(pane);
    }

    /// @brief ボタンを追加する際に各行のサイズ指定を重複させない。
    private static void SetRow(Grid grid, Control control, int row)
    {
        Grid.SetRow(control, row);
        grid.Children.Add(control);
    }

    /// @brief 枠に収まる点だけ描き、点を個別のUI要素にしない。
    private sealed class MapDotGrid : Control
    {
        private readonly CommunicationMapWindow _owner;
        internal MapDotGrid(CommunicationMapWindow owner)
        {
            _owner = owner;
            ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var area = new Rect(Bounds.Size);
            context.FillRectangle(_owner.MapBrush(LocalZone), area);
            int boundary = _owner._externalZoneStart;
            if (_owner.ShowExternalZone && boundary > 0 && area.Width > boundary)
            {
                context.FillRectangle(_owner.MapBrush(RemoteZone), new Rect(boundary, 0, area.Width - boundary, area.Height));
                context.DrawLine(new Pen(_owner.MapBrush(RemoteScopeColor)), new Point(boundary + .5, 0), new Point(boundary + .5, area.Height));
            }
            var dot = _owner.MapBrush(GridDot);
            // 大きな手動配置でも、表示領域に入る点だけを描画する。
            var view = _owner._mapViewport;
            var scroll = view?.Offset ?? default;
            var viewport = view?.Viewport ?? area.Size;
            var zoom = _owner._zoom;
            double x0 = Math.Max(0, scroll.X / zoom - 36), y0 = Math.Max(0, scroll.Y / zoom - 58);
            double x1 = Math.Min(area.Width, (scroll.X + Math.Max(300, viewport.Width)) / zoom + 36);
            double y1 = Math.Min(area.Height, (scroll.Y + Math.Max(300, viewport.Height)) / zoom + 36);
            for (double y = 12 + 18 * Math.Floor(y0 / 18); y < y1; y += 18)
            {
                for (double x = 12 + 18 * Math.Floor(x0 / 18); x < x1; x += 18)
                {
                    context.DrawEllipse(dot, null, new Point(x, y), 0.8, 0.8);
                }
            }
        }
    }
}
