using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 図で編集。項目を「1 行 = 4 バイト」の図に並べ、部品のドラッグ・並べ替え・右端のドラッグで形を作る。
/// 表（「項目」のタブ）と同じ項目を書き換えるため、どちらで編集しても、もう一方に反映する。
internal sealed partial class MessageDefinitionView
{
    private const double DiagramGutter = 56, DiagramRuler = 38, DiagramRowHeight = 42, DiagramBranchHeight = 26, DiagramBranchGap = 8;
    private const double MinCell = 14, MaxCell = 26, DefaultCell = 18;
    private static readonly IBrush DiagramSelectedBrush = Brushes.DodgerBlue;
    private static readonly IBrush RowBrush = new SolidColorBrush(Color.FromArgb(0x16, 0x80, 0x80, 0x80));
    private static readonly IBrush RowLineBrush = new SolidColorBrush(Color.FromArgb(0x50, 0x80, 0x80, 0x80));
    private static readonly IBrush BranchFillBrush = new SolidColorBrush(Color.FromArgb(0x38, 0x9A, 0x7B, 0xFF));
    private static readonly Cursor ResizeCursor = new(StandardCursorType.SizeWestEast);
    // 末尾の「＋」を見分けるための目印。
    private static readonly object AddTag = new();

    /// @brief ブロックの右端のつまみ。ドラッグで大きさを変える。
    private sealed record ResizeGrip(MessageField Field);

    // 表示領域より小さいときも、左上から描く（中央に寄せると、項目を足すたびに図が動いて見える）。
    private readonly Canvas _diagram = new()
    {
        Background = Brushes.Transparent, Focusable = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
    };
    private readonly ScrollViewer _diagramScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly Canvas _diagramScale = new() { Height = DiagramRuler };
    private readonly TranslateTransform _diagramScaleOffset = new();
    private readonly Panel _diagramRoot = new();
    private readonly Canvas _diagramOverlay = new() { IsHitTestVisible = false };
    private readonly StackPanel _palette = new() { Spacing = 4 };
    private DockPanel? _diagramPalette;
    private Button? _diagramPaletteButton;

    private void ShowDiagramPalette(bool visible)
    {
        if (_diagramPalette is null || _diagramPaletteButton is null) return;
        _diagramPalette.IsVisible = visible;
        _diagramPaletteButton.Content = visible ? "部品を隠す" : "部品を表示";
    }
    private readonly TextBlock _diagramTotal = new() { Opacity = 0.8, TextWrapping = TextWrapping.Wrap };
    private readonly Border _dropMarker = new() { Width = 3, Background = DiagramSelectedBrush, IsVisible = false, IsHitTestVisible = false };
    private readonly TextBlock _stripHint = new()
    {
        Text = "ブロックを選ぶと、ここで名前・和名・大きさを変えられます。", Opacity = 0.75, TextWrapping = TextWrapping.Wrap
    };
    private readonly WrapPanel _stripPanel = new() { IsVisible = false };
    private readonly TextBlock _stripInfo = new() { Opacity = 0.8, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBox _stripName = new() { Width = 150, MaxLength = 40 };
    private readonly TextBox _stripJapanese = new() { Width = 150, MaxLength = 120, PlaceholderText = "任意" };
    private readonly TextBox _stripSize = new() { Width = 80 };
    private readonly TextBlock _stripSizeLabel = Label("大きさ"), _stripUnit = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _stripHeader = new() { Content = "ヘッダ" }, _stripLittle = new() { Content = "LE" };
    private readonly Dictionary<MessageField, List<Border>> _diagramBlocks = [];
    private MessageDiagram? _diagramLayout;
    private MessageFormat? _diagramFor;
    private MessageField? _diagramSelected;
    private double[] _diagramTops = [], _diagramHeights = [];
    private double _cell = DefaultCell;
    private string _diagramDrawn = "", _paletteDrawn = "";
    private bool _stripBinding;
    private StackPanel? _stripSizeGroup;
    private TextBox? _inline;
    private Action<string>? _inlineCommit;

    private Control BuildDiagram()
    {
        AutomationProperties.SetAutomationId(_diagram, "MessageDiagram");
        AutomationProperties.SetAutomationId(_palette, "MessageDiagramParts");
        AutomationProperties.SetAutomationId(_diagramTotal, "MessageDiagramTotal");
        _diagramScroll.Content = _diagram;
        _diagramScale.RenderTransform = _diagramScaleOffset;
        AutomationProperties.SetAutomationId(_diagramScale, "MessageDiagramBitScale");
        _diagramScroll.ScrollChanged += (_, _) => _diagramScaleOffset.X = -_diagramScroll.Offset.X;
        _diagramScroll.SizeChanged += (_, e) => FitDiagram(e.NewSize.Width);
        _diagram.PointerPressed += OnDiagramPressed;
        _diagram.KeyDown += OnDiagramKey;

        var paletteTitle = Heading("部品");
        paletteTitle.Margin = default;
        // 図に高さを回すため、説明は短くし、詳しい内容はツールチップで示す。
        var paletteHint = Hint("ドラッグで図へ／クリックで追加");
        paletteHint.FontSize = 12;
        paletteHint.TextWrapping = TextWrapping.NoWrap;
        paletteHint.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(paletteHint, "部品を図へドラッグすると、放した場所に入ります。クリックすると、選んだ項目の後ろ（選択がなければ末尾）に入ります。");
        var palette = new DockPanel { Width = 184, Margin = new Thickness(4, 8, 10, 8) };
        _diagramPalette = palette;
        DockPanel.SetDock(paletteTitle, PanelDock.Top);
        DockPanel.SetDock(paletteHint, PanelDock.Top);
        palette.Children.Add(paletteTitle);
        palette.Children.Add(paletteHint);
        palette.Children.Add(new ScrollViewer { Margin = new Thickness(0, 6, 0, 0), Content = _palette });

        var hint = Hint("1 行 = 4 バイト。ドラッグ：並べ替え　右端をドラッグ：大きさ　ダブルクリック：共通型／中身　Ctrl/Shift+クリック：複数選択");
        hint.TextWrapping = TextWrapping.NoWrap;
        hint.TextTrimming = TextTrimming.CharacterEllipsis;
        hint.Margin = new Thickness(14, 0, 0, 0);
        ToolTip.SetTip(hint, "1 行が 4 バイトです。ブロックをドラッグして並べ替え、右端をドラッグして大きさを変えます。ダブルクリックで参照先の共通型を別ウィンドウで開き、それ以外は中身を開きます。Enter は中身を開きます。"
            + "中身では、種類・初期値・長さや回数の決め方、埋め込んだ共通型の中の値を変えられます。名前だけを変えるときは F2 です。"
            + "右クリックで分岐や削除ができます。矢印キーで選択、Alt+矢印で並べ替え、Shift+←／→ で大きさ、Delete で削除もできます。"
            + "ブロックを選ぶと、長さ・回数・分岐でつながっている項目を橙色の枠で示します。"
            + "「項目」の表と同じ内容で、どちらで編集しても反映します。");
        _diagramTotal.TextWrapping = TextWrapping.NoWrap;
        var top = new DockPanel();
        var showPalette = Command("部品を隠す", "MessageDiagramShowPalette",
            () => ShowDiagramPalette(!_diagramPalette!.IsVisible), "部品の一覧を折りたたみ、図を広く表示します。");
        _diagramPaletteButton = showPalette;
        DockPanel.SetDock(showPalette, PanelDock.Right);
        top.Children.Add(showPalette);
        DockPanel.SetDock(_diagramTotal, PanelDock.Left);
        top.Children.Add(_diagramTotal);
        top.Children.Add(hint);
        var strip = BuildDiagramStrip();
        // バイト・ビットの目盛りは縦スクロールの外に置く。横スクロールだけ図と足並みをそろえる。
        var scaleFrame = new Border
        {
            ClipToBounds = true, Child = _diagramScale, BorderBrush = RowLineBrush, BorderThickness = new Thickness(0, 0, 0, 1)
        };
        DockPanel.SetDock(scaleFrame, PanelDock.Top);
        var diagramFrame = new DockPanel { Children = { scaleFrame, _diagramScroll } };
        var frame = new Border
        {
            BorderBrush = RowLineBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 6), Child = diagramFrame
        };
        var area = new DockPanel { Margin = new Thickness(0, 8, 8, 8) };
        DockPanel.SetDock(top, PanelDock.Top);
        DockPanel.SetDock(strip, PanelDock.Bottom);
        area.Children.Add(top);
        area.Children.Add(strip);
        area.Children.Add(frame);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(area, 1);
        grid.Children.Add(palette);
        grid.Children.Add(area);
        _diagramOverlay.Children.Add(_dragGhost);
        _diagramRoot.Children.Add(grid);
        _diagramRoot.Children.Add(_detailLayer);
        _diagramRoot.Children.Add(_diagramOverlay);
        InstallDetail();
        InstallDiagramDrag();
        return _diagramRoot;
    }

    /// @brief 選んだブロックの名前・和名・大きさなどを、図の下で直せるようにする。
    private Control BuildDiagramStrip()
    {
        AutomationProperties.SetName(_stripName, "図の項目名");
        AutomationProperties.SetName(_stripJapanese, "図の項目の和名");
        AutomationProperties.SetName(_stripSize, "図の項目の大きさ");
        AutomationProperties.SetAutomationId(_stripInfo, "MessageDiagramSelection");
        ToolTip.SetTip(_stripHeader, "通信マップの一覧に表示し、識別条件に使えるようにします。");
        ToolTip.SetTip(_stripLittle, "数値を下位バイトから送ります（リトルエンディアン）。");
        // 入力の途中では反映せず、Enter か欄を離れたときに確定する。
        void Commit(TextBox box, Action apply)
        {
            box.LostFocus += (_, _) => apply();
            box.KeyDown += (_, e) =>
            {
                // Enter で確定する。
                if (e.Key == Key.Enter)
                {
                    apply();
                    e.Handled = true;
                }
            };
        }
        Commit(_stripName, CommitStripName);
        Commit(_stripJapanese, CommitStripJapanese);
        Commit(_stripSize, CommitStripSize);
        _stripHeader.IsCheckedChanged += (_, _) => EditSelected(field => field.IsHeader = _stripHeader.IsChecked == true);
        _stripLittle.IsCheckedChanged += (_, _) => EditSelected(field => field.LittleEndian = _stripLittle.IsChecked == true);
        var table = Command("表で開く", "MessageDiagramOpenTable", () =>
        {
            // 選んでいる項目があるときだけ、表のその行へ移る。
            if (_diagramSelected is { } field)
            {
                ShowInTable(field);
            }
        }, "「項目」の表でこの項目の行を開きます。");
        var detail = Command("中身を開く", "MessageDiagramOpenDetail", () =>
        {
            // 選んでいる項目があるときだけ開く。
            if (_diagramSelected is { } field)
            {
                OpenDetail(field);
            }
        }, "種類・初期値・長さや回数の決め方、埋め込んだ共通型の中の値を、図の上で開いて変えます（Enter でも開きます）。");
        var copy = Command("コピー", "MessageDiagramCopy", CopyDiagramSelection, "選んだ項目をコピーします（Ctrl+C）。Ctrl+クリックで追加、Shift+クリックで範囲を選びます。");
        var paste = Command("貼り付け", "MessageDiagramPaste", PasteDiagramSelection, "コピーした項目を、選択の後ろ（選択がなければ末尾）へ貼り付けます（Ctrl+V）。");
        var remove = Command("削除", "MessageDiagramRemove", DeleteDiagramSelection, "選んだ項目をまとめて削除します（Delete）。");
        // 幅が足りずに折り返すときも、見出しと入力欄が離れないように組にする。
        static StackPanel Group(params Control[] parts)
        {
            var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 14, 2) };
            foreach (var part in parts)
            {
                part.Margin = default;
                part.VerticalAlignment = VerticalAlignment.Center;
                group.Children.Add(part);
            }
            return group;
        }
        _stripSizeGroup = Group(_stripSizeLabel, _stripSize, _stripUnit);
        _stripPanel.Children.Add(Group(Label("名前"), _stripName));
        _stripPanel.Children.Add(Group(Label("和名"), _stripJapanese));
        _stripPanel.Children.Add(_stripSizeGroup);
        _stripPanel.Children.Add(Group(_stripHeader, _stripLittle));
        _stripPanel.Children.Add(Group(detail, table));
        var actions = Group(copy, paste, remove);
        return new StackPanel { Spacing = 2, Children = { _stripHint, _stripPanel, _stripInfo, actions } };
    }

    /// @brief 名前から定義を引く表。名前が空や重複の定義は、先に見つかったものだけを使う。
    private Dictionary<string, MessageFormat> DefinitionMap()
    {
        var map = new Dictionary<string, MessageFormat>(StringComparer.Ordinal);
        foreach (var item in _definitions)
        {
            // 名前を入力している途中の定義は、参照先として扱わない。
            if (!string.IsNullOrEmpty(item.Name))
            {
                map.TryAdd(item.Name, item);
            }
        }
        return map;
    }

    /// @brief 表示領域の幅に合わせて 1 ビットの幅を決める。狭いときは横スクロールで見せる。
    private void FitDiagram(double width)
    {
        double cell = Math.Clamp(Math.Floor((width - DiagramGutter - 28) / MessageDiagramLayout.RowBits), MinCell, MaxCell);
        // 幅が変わらなければ描き直さない。
        if (cell == _cell)
        {
            return;
        }
        _cell = cell;
        RefreshDiagram();
    }

    /// @brief 部品の一覧を作る。共通型が増減したときだけ作り直す。
    private void RefreshPalette()
    {
        var parts = MessageDiagramParts.For(_definitions, _current);
        string signature = string.Join("\n", parts.Select(part => part.Id));
        // 並ぶ部品が同じなら、そのまま使う。
        if (signature == _paletteDrawn)
        {
            return;
        }
        _paletteDrawn = signature;
        _palette.Children.Clear();
        bool structures = false;
        string group = "";
        foreach (var part in parts)
        {
            string heading = part.Structure is not null ? "共通型"
                : MessageDiagramParts.Branch.Contains(part) ? "条件で変わる項目"
                : MessageDiagramParts.Header.Contains(part) ? "ヘッダ用"
                : part.Align > 0 ? "区切りをそろえる" : "";
            structures |= part.Structure is not null;
            // 部品のまとまりが変わるところに見出しを入れる。
            if (heading != group)
            {
                group = heading;
                _palette.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            }
            var button = new Button
            {
                Content = new TextBlock { Text = part.Label, TextTrimming = TextTrimming.CharacterEllipsis },
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 4)
            };
            AutomationProperties.SetAutomationId(button, "MessageDiagramPart_" + part.Id);
            AutomationProperties.SetName(button, "部品 " + part.Label);
            ToolTip.SetTip(button, part.Tip);
            button.Click += (_, _) => InsertPartAtSelection(part);
            // ボタンは押下を自分で処理するため、ドラッグの開始は先に受け取る。
            button.AddHandler(PointerPressedEvent, (_, e) => ArmDiagramDrag(new DiagramDrag { Kind = DiagramDragKind.Part, Part = part }, e),
                Avalonia.Interactivity.RoutingStrategies.Tunnel);
            _palette.Children.Add(button);
        }
        // 共通型がまだないときは、作ると部品になることを伝える。
        if (!structures)
        {
            var none = Hint("「＋共通型」で作った共通型は、ここに部品として並びます。");
            none.FontSize = 12;
            none.Margin = new Thickness(0, 8, 0, 0);
            _palette.Children.Add(none);
        }
    }

    /// @brief いまの項目から図を描き直す。内容が変わっていなければ何もしない。
    private void RefreshDiagram()
    {
        RefreshPalette();
        // 選択がないときは、図を空にする。
        if (_current is null || _current.IsEnum)
        {
            EndInlineEdit(commit: false);
            _diagram.Children.Clear();
            _diagramScale.Children.Clear();
            _diagramBlocks.Clear();
            _diagramLayout = null;
            _diagramFor = null;
            _diagramDrawn = "";
            PruneDiagramSelection();
            _diagramTotal.Text = "";
            BindDiagramStrip();
            return;
        }
        // 定義の切り替えや編集で消えた項目を選んだままにしない。
        PruneDiagramSelection();
        var definitions = DefinitionMap();
        var sizes = _current.Fields.Select(field => MessageDiagramLayout.FixedBits(field, definitions)).ToArray();
        var variableExtents = DiagramVariableExtents(definitions);
        string signature = Fingerprint(_current) + "|" + string.Join(",", sizes) + "|" + string.Join(",", variableExtents)
            + "|" + _cell.ToString(CultureInfo.InvariantCulture);
        // 同じ定義で内容も幅も同じなら、描き直さない（入力中の欄やドラッグ中の表示を保つ）。
        if (ReferenceEquals(_diagramFor, _current) && signature == _diagramDrawn)
        {
            return;
        }
        _diagramFor = _current;
        _diagramDrawn = signature;
        EndInlineEdit(commit: false);
        DrawDiagram(MessageDiagramLayout.Arrange(_current.Fields, definitions, variableExtents), sizes, definitions);
        ShowDiagramSelection();
        BindDiagramStrip();
    }

    private void DrawDiagram(MessageDiagram layout, int?[] sizes, Dictionary<string, MessageFormat> definitions)
    {
        _diagramLayout = layout;
        _diagram.Children.Clear();
        _diagramBlocks.Clear();
        var branchEnds = layout.Branches.Select(branch => branch.LastRow).ToHashSet();
        _diagramTops = new double[layout.Rows.Count];
        _diagramHeights = new double[layout.Rows.Count];
        double y = 0;
        for (int i = 0; i < layout.Rows.Count; i++)
        {
            _diagramTops[i] = y;
            _diagramHeights[i] = layout.Rows[i].Kind == DiagramRowKind.Branch ? DiagramBranchHeight : DiagramRowHeight;
            // 分岐の枠の下には、次の行との間を少し空ける。
            y += _diagramHeights[i] + (branchEnds.Contains(i) ? DiagramBranchGap : 0);
        }
        double rowWidth = MessageDiagramLayout.RowBits * _cell;
        _diagram.Width = DiagramGutter + rowWidth + 16;
        _diagram.Height = y + 10;
        DrawRuler();
        var upperBoundRows = layout.Pieces.Where(piece => piece.Variable is { OffsetBits: > 0, OmittedBits: 0 })
            .Select(piece => piece.Row).ToHashSet();
        for (int i = 0; i < layout.Rows.Count; i++)
        {
            DrawRow(layout.Rows[i], i, rowWidth, upperBoundRows.Contains(i));
        }
        foreach (var branch in layout.Branches)
        {
            DrawBranch(branch, rowWidth);
        }
        var fields = _current!.Fields;
        var fieldStarts = new int[fields.Count];
        foreach (var piece in layout.Pieces)
        {
            var field = fields[piece.Field];
            var row = layout.Rows[piece.Row];
            int start = row.OffsetBits + piece.Start;
            if (piece.First)
            {
                fieldStarts[piece.Field] = start;
            }
            DrawPiece(field, piece, row, sizes[piece.Field], MessageDiagramParts.CanResize(field, definitions), start - fieldStarts[piece.Field]);
        }
        DrawAddSlot(layout.End);
        _dropMarker.IsVisible = false;
        _diagram.Children.Add(_dropMarker);
        _diagramTotal.Text = TotalText(layout);
    }

    private string TotalText(MessageDiagram layout)
    {
        static string Size(int bits) => bits % 8 == 0 ? $"{bits / 8} バイト" : $"{bits / 8} バイト {bits % 8} ビット";
        // 可変長の項目や、大きさの違う分岐があるときは、先頭の決まっている部分だけを示す。
        if (layout.TotalBits is not { } total)
        {
            return $"先頭の固定部分 {Size(layout.FixedBits)} ＋ 可変長の部分";
        }
        // メッセージはバイト単位で送るため、端数があるときは知らせる。
        bool partial = total % 8 != 0 && _current is { IsStructure: false };
        return $"合計 {Size(total)}" + (partial ? "（バイトの区切りで終わっていません。部品の「予備　バイト境界まで」でそろえられます）" : "");
    }

    private void Put(Control control, double x, double y)
    {
        Canvas.SetLeft(control, x);
        Canvas.SetTop(control, y);
        _diagram.Children.Add(control);
    }

    /// @brief 各行の相対バイト位置とビット位置を、固定の見出しに描く。
    private void DrawRuler()
    {
        _diagramScale.Children.Clear();
        void Item(Control control, double x, double y)
        {
            Canvas.SetLeft(control, x);
            Canvas.SetTop(control, y);
            _diagramScale.Children.Add(control);
        }
        var corner = new TextBlock { Text = "バイト", FontSize = 11, Opacity = 0.7, Width = DiagramGutter - 8, TextAlignment = TextAlignment.Right };
        ToolTip.SetTip(corner, "下の左端は行の先頭のバイト位置、上の目盛りは各行の中のバイト・ビット位置です。");
        Item(corner, 0, 3);
        Item(new TextBlock { Text = "ビット", FontSize = 11, Opacity = 0.75, Width = DiagramGutter - 8, TextAlignment = TextAlignment.Right }, 0, 19);
        for (int bit = 0; bit < MessageDiagramLayout.RowBits; bit++)
        {
            double x = DiagramGutter + bit * _cell;
            if (bit % 8 == 0)
            {
                Item(new Border { Width = 1, Height = DiagramRuler - 1, Background = RowLineBrush, IsHitTestVisible = false }, x, 0);
                Item(new TextBlock
                {
                    Text = "+" + (bit / 8).ToString(CultureInfo.InvariantCulture), FontSize = 11, Opacity = 0.75,
                    Width = 8 * _cell, TextAlignment = TextAlignment.Center, IsHitTestVisible = false
                }, x, 3);
            }
            // 枠線は 1 ビットごと、下から数ビット分の高さだけにして文字と重ねない。
            Item(new Border { Width = 1, Height = 3, Background = RowLineBrush, IsHitTestVisible = false }, x, DiagramRuler - 4);
            Item(new TextBlock
            {
                Text = bit.ToString(CultureInfo.InvariantCulture), FontSize = 10, Width = _cell,
                FontFamily = new FontFamily("Consolas"), TextAlignment = TextAlignment.Center, IsHitTestVisible = false
            }, x, 19);
        }
    }

    /// @brief 行の左にバイト位置を、升目の行には下地とバイトの区切りを描く。
    private void DrawRow(DiagramRow row, int index, double rowWidth, bool upperBoundOnly)
    {
        double top = _diagramTops[index];
        string position = row.Kind switch
        {
            DiagramRowKind.Branch => "",
            DiagramRowKind.Folded => "⋮",
            _ => (row.Relative ? "…+" : "") + (row.OffsetBits / 8).ToString(CultureInfo.InvariantCulture)
        };
        if (upperBoundOnly)
        {
            position = "";
        }
        var label = new TextBlock
        {
            Text = position, FontSize = 12, Opacity = 0.7, Width = DiagramGutter - 8, TextAlignment = TextAlignment.Right,
            FontFamily = new FontFamily("Consolas")
        };
        // 手前の大きさが決まらない行は、先頭からの位置を示せない。
        if (row.Relative && position.Length > 1)
        {
            ToolTip.SetTip(label, "手前に大きさが決まらない項目があるため、その後ろから数えた位置を示しています。");
        }
        Put(label, 0, top + (_diagramHeights[index] - 16) / 2);
        // 升目の下地は、項目を置く行だけに描く。
        if (row.Kind != DiagramRowKind.Cells)
        {
            return;
        }
        Put(new Border
        {
            Width = rowWidth, Height = DiagramRowHeight - 4, Background = RowBrush, BorderBrush = RowLineBrush,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), IsHitTestVisible = false
        }, DiagramGutter, top + 2);
        for (int i = 1; i < MessageDiagramLayout.RowBits / 8; i++)
        {
            Put(new Border { Width = 1, Height = DiagramRowHeight - 4, Background = RowLineBrush, IsHitTestVisible = false },
                DiagramGutter + i * 8 * _cell, top + 2);
        }
    }

    /// @brief 分岐の見出しと、分岐の範囲を囲む枠を描く。
    private void DrawBranch(DiagramBranch branch, double rowWidth)
    {
        double top = _diagramTops[branch.HeaderRow];
        double bottom = _diagramTops[branch.LastRow] + _diagramHeights[branch.LastRow];
        Put(new Border
        {
            Width = rowWidth + 12, Height = bottom - top + 4, BorderBrush = BranchBrush, BorderThickness = new Thickness(3, 1, 1, 1),
            CornerRadius = new CornerRadius(4), IsHitTestVisible = false
        }, DiagramGutter - 7, top - 1);
        var items = BranchFields(branch);
        var header = new Border
        {
            Width = rowWidth, Height = DiagramBranchHeight - 4, Background = BranchFillBrush, CornerRadius = new CornerRadius(3), Tag = branch,
            Child = new TextBlock
            {
                Text = $"▼「{branch.Selector}」が {branch.Value} の場合に送る項目", FontWeight = FontWeight.SemiBold, FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), TextTrimming = TextTrimming.CharacterEllipsis
            },
            ContextFlyout = RowMenu(
                ("値を変える", () => BeginBranchValueEdit(branch)),
                ("分岐を解除（常に送る項目に戻す）", () => ReleaseBranch(items)),
                (null, null),
                ("分岐ごと削除", () => RemoveBranch(items)))
        };
        AutomationProperties.SetName(header, $"図の分岐 {branch.Selector}={branch.Value}");
        ToolTip.SetTip(header, "ドラッグ：分岐ごと移動　ダブルクリック：値を変える　部品や項目をこの枠へ入れると、この場合だけ送る項目になります。");
        Put(header, DiagramGutter, top + 2);
    }

    private List<MessageField> BranchFields(DiagramBranch branch) =>
        _current!.Fields.GetRange(branch.FirstField, branch.LastField - branch.FirstField + 1);

    private void DrawPiece(MessageField field, DiagramPiece piece, DiagramRow row, int? bits, bool resizable, int fieldOffset)
    {
        double width = piece.Bits * _cell - 1;
        double height = _diagramHeights[piece.Row] - 4;
        bool narrow = width < 46;
        string name = field.Name ?? "";
        string detail = MessageDiagramLayout.Describe(field, bits);
        // バイト列・文字列がバイトの途中から始まるときは、前の項目に続けて詰めて送ることを添える。
        if (piece.First && field.Kind is "Hex" or "Text" && row.Kind is DiagramRowKind.Cells or DiagramRowKind.Band && (row.OffsetBits + piece.Start) % 8 != 0)
        {
            detail += "・バイトの途中から（ビットを詰めて送る）";
        }
        string titleText = piece.Folded > 0 ? $"⋮ {name}：途中の {piece.Folded} 行（{piece.Folded * 4} バイト）を省略" : piece.First ? name : "… " + name;
        string? foldedRepeat = null;
        if (field.Kind == "Repeat" && piece.Folded > 0 && bits is > 0)
        {
            int elementBits = bits.Value / field.Count;
            int first = fieldOffset / elementBits + 1;
            int last = (fieldOffset + piece.Folded * MessageDiagramLayout.RowBits - 1) / elementBits + 1;
            titleText = $"⋮ {name}（全 {field.Count} 個）";
            foldedRepeat = $"要素 {first}～{last} の区間を省略（{piece.Folded * 4} バイト）";
        }
        string? variableText = VariableDiagramLabel(piece);
        if (piece.Variable is { OmittedBits: > 0 })
        {
            titleText = $"⋮ {name}：上限までの途中を省略";
        }
        var content = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(narrow ? 1 : 6, 0, narrow ? 1 : 4, 0),
            Children =
            {
                new TextBlock
                {
                    Text = titleText, FontWeight = piece.First ? FontWeight.SemiBold : FontWeight.Normal, FontSize = narrow ? 11 : 13,
                    Opacity = piece.First ? 1 : 0.7, TextTrimming = TextTrimming.CharacterEllipsis
                }
            }
        };
        // 繰り返しは、説明の代わりに枠の中へ要素を並べる。省略行には従来どおり省略した量を表示する。
        if (field.Kind == "Repeat" && piece.Folded == 0 && (piece.Variable is null || piece.First))
        {
            if (piece.First && !narrow)
            {
                var title = (TextBlock)content.Children[0];
                title.Text = string.IsNullOrEmpty(field.CountFrom) ? $"×{field.Count}  {name}" :
                    $"回数可変  {name}" + (variableText is null ? "" : $"　{variableText}");
            }
            content.Children.Add(DrawRepeatElements(field, piece, fieldOffset, bits, resizable));
        }
        else if ((piece.First || foldedRepeat is not null || variableText is not null) && !narrow)
        {
            content.Children.Add(new TextBlock { Text = foldedRepeat ?? variableText ?? detail, FontSize = 11, Opacity = 0.85, TextTrimming = TextTrimming.CharacterEllipsis });
        }
        int index = piece.Field;
        var block = new Border();
        block.Width = width;
        block.Height = height;
        block.Background = FieldColors[index % FieldColors.Length];
        block.BorderBrush = Brushes.Gray;
        block.BorderThickness = new Thickness(1);
        block.CornerRadius = new CornerRadius(3);
        block.ClipToBounds = true;
        block.Child = piece.Variable is { } span
            ? new Panel { Children = { new DiagramHatch(VariableHatchStart(piece, span)) { IsHitTestVisible = false }, content } }
            : content;
        block.Tag = field;
        block.ContextFlyout = DiagramMenu(field);
        string japanese = string.IsNullOrWhiteSpace(field.Names?.Japanese) ? "" : $"（{field.Names.Japanese}）";
        AutomationProperties.SetName(block, "図の項目 " + name + (piece.First ? "" : "（つづき）"));
        string position = piece.Variable is { OffsetBits: > 0 } continued
            ? $"「{name}」の上限を図示したときの +{continued.OffsetBits:N0} ビット位置"
            : PositionText(piece, row);
        ToolTip.SetTip(block, $"{name}{japanese}\n{detail}\n{position}\n"
            + (foldedRepeat is null ? "" : foldedRepeat + "\n")
            + (variableText is null ? "" : variableText + "。斜線は長さが変わる部分です。\n")
            + "ドラッグ：並べ替え　右端をドラッグ：大きさ　ダブルクリック：共通型／中身　Enter：中身　F2：名前");
        double left = DiagramGutter + piece.Start * _cell;
        double top = _diagramTops[piece.Row] + 2;
        Put(block, left, top);
        // 1 つの項目が複数の行にまたがるときも、まとめて選べるように覚えておく。
        if (!_diagramBlocks.TryGetValue(field, out var blocks))
        {
            _diagramBlocks[field] = blocks = [];
        }
        blocks.Add(block);
        // 大きさを変えるつまみは、項目の終わりのブロックの右端に置く。
        if (piece.Last && row.Kind == DiagramRowKind.Cells && resizable && bits is not null)
        {
            // 1 ビットの細いブロックでも本体をつかんで並べ替えられるように、つまみは幅の 3 分の 1 までにする。
            double gripWidth = Math.Clamp(width / 3, 4, 9);
            var grip = new Border { Width = gripWidth, Height = height, Background = Brushes.Transparent, Cursor = ResizeCursor, Tag = new ResizeGrip(field) };
            AutomationProperties.SetName(grip, "図の項目 " + name + " の大きさ");
            ToolTip.SetTip(grip, "ドラッグして大きさを変えます（Shift+←／→ でも変えられます）。");
            Put(grip, left + width - gripWidth + 2, top);
        }
    }

    private static string? VariableDiagramLabel(DiagramPiece piece)
    {
        if (piece.Variable is not { } span) return null;
        if (span.OmittedBits > 0) return $"{span.OmittedBits:N0} ビット分を省略（斜線は可変部分）";
        if (!piece.First) return piece.Last ? "上限の端（実際の終端は長さで変動）" : "上限までの表示";
        if (span.Extent is not { } extent) return "上限未確定（幅は目安）";
        string maximum = extent.Estimated ? "上限目安" : "最大";
        if (extent.MaxBits == 0) return "最大 0 ビット（表示枠のみ）";
        return extent.MinBits > 0 ? $"{extent.MinBits:N0}～{extent.MaxBits:N0} ビット（斜線は可変部分）"
            : $"{maximum} {extent.MaxBits:N0} ビット（斜線は可変部分）";
    }

    private static double VariableHatchStart(DiagramPiece piece, DiagramVariableSpan span)
    {
        if (span.Extent is not { } extent) return 0;
        if (extent.MaxBits == 0) return 1;
        long represented = span.OmittedBits > 0 ? span.OmittedBits : piece.Bits;
        return Math.Clamp((double)(extent.MinBits - span.OffsetBits) / represented, 0, 1);
    }

    /// @brief 子の文字や枠線を上に保ったまま、可変部分だけ斜線を描く。1本ずつのコントロールは作らない。
    private sealed class DiagramHatch(double start) : Control
    {
        private static readonly Pen DarkHatch = new(new SolidColorBrush(Color.FromArgb(0x62, 0xDC, 0xE8, 0xF2)), 1);
        private static readonly Pen LightHatch = new(new SolidColorBrush(Color.FromArgb(0x58, 0x21, 0x2B, 0x39)), 1);

        public override void Render(DrawingContext context)
        {
            double inset = 1;
            double width = Bounds.Width - 2 * inset;
            double height = Bounds.Height - 2 * inset;
            if (width <= 0 || height <= 0 || start >= 1) return;
            var area = new Rect(inset + width * start, inset, width * (1 - start), height);
            var pen = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? DarkHatch : LightHatch;
            using (context.PushClip(area))
            {
                for (double x = area.Left - area.Height; x < area.Right; x += 9)
                    context.DrawLine(pen, new Point(x, area.Bottom), new Point(x + area.Height, area.Top));
            }
        }
    }

    /// @brief 固定回数ではビット幅に合わせて要素を並べ、可変長では要素の型だけを例示する。
    /// 要素は表示専用。クリックやドラッグは外側の繰り返し項目が受け取る。
    private static Grid DrawRepeatElements(MessageField field, DiagramPiece piece, int fieldOffset, int? totalBits, bool resizable)
    {
        var elements = new Grid { IsHitTestVisible = false, Height = 17, Margin = new Thickness(0, 1, 0, 0) };
        string type = string.IsNullOrEmpty(field.Structure) ? $"数値 {field.Bits} bit" : field.Structure;
        bool fixedSize = totalBits > 0 && field.Count > 0;
        int elementBits = fixedSize ? totalBits!.Value / field.Count : piece.Bits;
        int position = fieldOffset;
        int remaining = piece.Bits;
        while (remaining > 0)
        {
            int within = position % elementBits;
            int visibleBits = Math.Min(remaining, elementBits - within);
            int index = position / elementBits + 1;
            string label = fixedSize ? (within == 0 ? $"[{index}] {type}" : $"… [{index}] {type}") : $"要素: {type} …";
            int column = elements.ColumnDefinitions.Count;
            elements.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(visibleBits, GridUnitType.Star)));
            var tile = new Border
            {
                Margin = new Thickness(0, 0, piece.Last && resizable && visibleBits == remaining ? 5 : 1, 0),
                Background = RowLineBrush, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2), ClipToBounds = true,
                Child = new TextBlock
                {
                    Text = label, FontSize = 10, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(3, 0), TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            AutomationProperties.SetName(tile, label);
            Grid.SetColumn(tile, column);
            elements.Children.Add(tile);
            position += visibleBits;
            remaining -= visibleBits;
        }
        return elements;
    }

    /// @brief ブロックの位置を「先頭から 2 バイト目」のように言葉で示す。
    internal static string PositionText(DiagramPiece piece, DiagramRow row)
    {
        int bits = row.Kind is DiagramRowKind.Cells or DiagramRowKind.Band ? row.OffsetBits + piece.Start : row.OffsetBits;
        string from = row.Relative ? "手前の可変長の項目の後ろから" : "先頭から";
        return bits % 8 == 0 ? $"{from} {bits / 8} バイト目" : $"{from} {bits / 8} バイト目の {bits % 8} ビット目";
    }

    /// @brief 末尾の空いている場所に、項目を足す「＋」を置く。
    private void DrawAddSlot(DiagramGap end)
    {
        int bits = Math.Min(8, MessageDiagramLayout.RowBits - end.Bit);
        var slot = new Border
        {
            Width = bits * _cell - 1, Height = DiagramRowHeight - 4, Background = Brushes.Transparent, BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Opacity = 0.7, Tag = AddTag,
            Child = new TextBlock { Text = "＋", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        AutomationProperties.SetAutomationId(slot, "MessageDiagramAdd");
        AutomationProperties.SetName(slot, "図の末尾に項目を追加");
        ToolTip.SetTip(slot, "クリックすると、8 ビットの数値を末尾に追加します。左の部品をドラッグしても追加できます。");
        Put(slot, DiagramGutter + end.Bit * _cell, _diagramTops[end.Row] + 2);
    }

    private MenuFlyout DiagramMenu(MessageField field)
    {
        var entries = new List<(string? Header, Action? Action)>
        {
            ("中身を開く（Enter）", () => OpenDetail(field)),
            ("名前を変える（F2）", () => BeginDiagramRename(field))
        };
        // 役割のある項目は常にヘッダとして扱うため、切り替えを出さない。
        if (string.IsNullOrEmpty(field.Role))
        {
            entries.Add((field.IsHeader ? "ヘッダを外す" : "ヘッダにする（通信マップの一覧に出す）", () => EditDiagram(() => field.IsHeader = !field.IsHeader)));
        }
        // 条件のない数値の項目だけを、分岐の選択項目にできる（自動で入るメッセージサイズは使えない）。
        if (string.IsNullOrEmpty(field.WhenField) && field.Kind == "UInt" && field.Role != "Size")
        {
            entries.Add(("この値で分岐する（値ごとに送る項目を変える）", () => AddBranch(field)));
        }
        if (field.Kind == "Repeat" && _diagramLayout!.Pieces.Any(piece => piece.Folded > 0 &&
            ReferenceEquals(_current!.Fields[piece.Field], field)))
        {
            entries.Add(("省略した要素をお試し入力で見る", () =>
            {
                _tabs.SelectedItem = _trialTab;
                ShowPreview();
            }));
        }
        // 共通型を埋め込む・並べる項目からは、その共通型の定義へ移れるようにする。
        if (field.Kind is "Struct" or "Repeat" && !string.IsNullOrEmpty(field.Structure))
        {
            entries.Add(("参照している共通型を開く", () => OpenStructure(field)));
            entries.Add(("参照している共通型を別ウィンドウで開く", () => OpenStructure(field, detached: true)));
            entries.Add(("参照している共通型を右側に並べる", () => OpenStructureBeside(field)));
            entries.Add(("この項目専用の共通型に複製", () => ForkReferencedStructure(field)));
        }
        entries.Add(("表で開く", () => ShowInTable(field)));
        entries.Add((null, null));
        void SelectIfNeeded()
        {
            if (!_diagramSelection.Contains(field)) SelectDiagramField(field);
        }
        entries.Add(("選択した項目をコピー（Ctrl+C）", () => { SelectIfNeeded(); CopyDiagramSelection(); }));
        entries.Add(("選択の後ろに貼り付け（Ctrl+V）", () => { SelectIfNeeded(); PasteDiagramSelection(); }));
        entries.Add(("選択した項目を削除（Delete）", () => { SelectIfNeeded(); DeleteDiagramSelection(); }));
        return RowMenu([.. entries]);
    }

    /// @brief 図での編集を定義に反映する。内容が変わったときだけ、表を作り直して未保存にする。
    private void EditDiagram(Action apply)
    {
        // 選択がないときは編集する対象がない。
        if (_current is null)
        {
            return;
        }
        string before = Fingerprint(_current);
        apply();
        // 同じ場所へ戻したときなど、内容が変わらなければ何もしない。
        if (Fingerprint(_current) == before)
        {
            return;
        }
        RebuildFields();
        RebuildRules();
        MarkChanged();
    }

    private void EditSelected(Action<MessageField> apply)
    {
        // 画面へ値を流し込んでいる間の通知や、選択がないときは、利用者の編集として扱わない。
        if (_stripBinding || _diagramSelected is not { } field)
        {
            return;
        }
        EditDiagram(() => apply(field));
    }

    /// @brief 図で項目を選ぶ。null なら選択を外す。
    private void SelectDiagramField(MessageField? field)
    {
        _diagramSelection.Clear();
        _diagramAnchor = _diagramSelected = field;
        if (field is not null) _diagramSelection.Add(field);
        RefreshDiagramSelection();
    }

    /// @brief 選んだ項目を青、長さ・回数・分岐でつながっている項目を橙色の枠で示す。
    private void ShowDiagramSelection()
    {
        var related = _current is null ? [] : MessageFieldLinks.Related(_current.Fields, _diagramSelected);
        foreach (var (field, blocks) in _diagramBlocks)
        {
            bool selected = _diagramSelection.Contains(field) || ReferenceEquals(field, _diagramSelected);
            bool linked = !selected && related.Contains(field);
            foreach (var block in blocks)
            {
                block.BorderBrush = selected ? DiagramSelectedBrush : linked ? RelatedBrush : Brushes.Gray;
                block.BorderThickness = new Thickness(selected ? 2 : linked ? 3 : 1);
            }
        }
    }

    /// @brief 選んだ項目の値を、図の下の入力欄に表示する。
    private void BindDiagramStrip()
    {
        var field = _diagramSelected;
        bool multi = _diagramSelection.Count > 1;
        _stripHint.IsVisible = field is null;
        _stripPanel.IsVisible = field is not null && !multi;
        _stripInfo.IsVisible = field is not null;
        if (multi)
        {
            _stripInfo.Text = $"{_diagramSelection.Count} 件選択中　Ctrl+C：コピー　Ctrl+V：貼り付け　Delete：削除";
            return;
        }
        // 選択がないときは、案内だけを出す。
        if (field is null)
        {
            return;
        }
        var definitions = DefinitionMap();
        _stripBinding = true;
        try
        {
            _stripName.Text = field.Name ?? "";
            _stripJapanese.Text = field.Names?.Japanese ?? "";
            bool resizable = MessageDiagramParts.CanResize(field, definitions);
            _stripSizeGroup!.IsVisible = resizable;
            _stripSizeLabel.Text = field.Kind == "Repeat" ? "回数" : "大きさ";
            _stripSize.Text = (field.Kind switch { "UInt" => field.Bits, "Repeat" => field.Count, _ => field.Bytes }).ToString(CultureInfo.InvariantCulture);
            _stripUnit.Text = field.Kind switch { "UInt" => "ビット", "Repeat" => "回", _ => "バイト" };
            // 役割のある項目は常にヘッダとして扱うため、外せないようにする。
            bool role = !string.IsNullOrEmpty(field.Role);
            _stripHeader.IsChecked = field.IsHeader || role;
            _stripHeader.IsEnabled = !role;
            _stripLittle.IsVisible = field.Kind == "UInt" || (field.Kind == "Repeat" && string.IsNullOrEmpty(field.Structure));
            _stripLittle.IsChecked = field.LittleEndian;
            string links = _current is null ? "" : MessageFieldLinks.Describe(_current.Fields, field);
            _stripInfo.Text = "選択中：" + MessageDiagramLayout.Describe(field, MessageDiagramLayout.FixedBits(field, definitions)) + FieldPosition(field)
                + (links.Length == 0 ? "" : "　" + links + "（つながっている項目は橙色の枠）");
        }
        finally
        {
            _stripBinding = false;
        }
    }

    private void CommitStripName()
    {
        // 画面へ値を流し込んでいる間や、選択がないときは確定するものがない。
        if (_stripBinding || _diagramSelected is not { } field)
        {
            return;
        }
        // 受け付けられない名前は、元の名前に戻す。
        if (!RenameFromDiagram(field, _stripName.Text ?? ""))
        {
            BindDiagramStrip();
        }
    }

    private void CommitStripJapanese()
    {
        string text = _stripJapanese.Text ?? "";
        EditSelected(field => field.Names = ProtocolNames.Create(text, field.Names?.English, field.Names?.Code, field.Names?.Description));
        _ = AutoTranslate();
    }

    private void CommitStripSize()
    {
        // 画面へ値を流し込んでいる間や、選択がないときは確定するものがない。
        if (_stripBinding || _diagramSelected is not { } field)
        {
            return;
        }
        // 数字として読めない値は反映せず、元の値に戻す。
        if (!int.TryParse(_stripSize.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < 1)
        {
            SetStatus("大きさは 1 以上の数字で入力してください。");
            BindDiagramStrip();
            return;
        }
        EditDiagram(() =>
        {
            // 数値はビット数、繰り返しは回数、バイト列・文字列はバイト数として使う。範囲外は検証で知らせる。
            switch (field.Kind)
            {
                case "UInt":
                    field.Bits = value;
                    break;
                case "Repeat":
                    field.Count = value;
                    break;
                default:
                    field.Bytes = value;
                    break;
            }
        });
    }

    /// @brief 図から項目名を変え、長さ参照・条件・回数・識別条件を新しい名前に合わせる。
    /// @return 名前を受け付けたとき true。
    private bool RenameFromDiagram(MessageField field, string text)
    {
        string next = text.Trim();
        string previous = field.Name ?? "";
        // 選択がない、または変わっていないときは何もしない。
        if (_current is null || next == previous)
        {
            return true;
        }
        // 空の名前や同じ定義にある名前は、参照の付け替え先が決まらなくなるため受け付けない。
        if (next.Length == 0 || _current.Fields.Any(other => !ReferenceEquals(other, field) && other.Name == next))
        {
            SetStatus(next.Length == 0 ? "項目名は空にできません。" : $"項目名「{next}」はすでに使われています。別の名前にしてください。");
            return false;
        }
        EditDiagram(() =>
        {
            field.Name = next;
            FollowFieldRename(previous, next);
        });
        return true;
    }

    /// @brief ブロックの上に入力欄を出して、名前をその場で変える。
    private void BeginDiagramRename(MessageField field)
    {
        // 図に描かれていない項目は、その場では変えられない。
        if (!_diagramBlocks.TryGetValue(field, out var blocks) || blocks.Count == 0)
        {
            return;
        }
        SelectDiagramField(field);
        var block = blocks[0];
        BeginInlineEdit(new Rect(Canvas.GetLeft(block), Canvas.GetTop(block), Math.Max(block.Width, 160), block.Height), field.Name ?? "", 40,
            "図の項目名の入力", text => RenameFromDiagram(field, text));
    }

    /// @brief 分岐の見出しの上に入力欄を出して、分岐の値を変える。
    private void BeginBranchValueEdit(DiagramBranch branch)
    {
        // 描き直しの前の分岐は、いまの図にはない。
        if (_diagramLayout?.Branches.Contains(branch) != true)
        {
            return;
        }
        var items = BranchFields(branch);
        BeginInlineEdit(new Rect(DiagramGutter + 8, _diagramTops[branch.HeaderRow] + 1, 140, DiagramBranchHeight - 2), branch.Value, 24,
            "図の分岐の値の入力", text => EditDiagram(() =>
            {
                foreach (var field in items)
                {
                    field.WhenEquals = text.Trim();
                }
            }));
    }

    private void BeginInlineEdit(Rect bounds, string text, int maxLength, string name, Action<string> commit)
    {
        EndInlineEdit(commit: true);
        var box = new TextBox
        {
            Text = text, MaxLength = maxLength, Width = bounds.Width, MinHeight = bounds.Height, Height = bounds.Height,
            Padding = new Thickness(6, 2), VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(box, name);
        box.Classes.Add(LocalUndoClass);
        _inline = box;
        _inlineCommit = commit;
        box.LostFocus += (_, _) =>
        {
            // ほかの場所を押したときは、その時点の入力で確定する。
            if (ReferenceEquals(_inline, box))
            {
                EndInlineEdit(commit: true);
            }
        };
        box.KeyDown += (_, e) =>
        {
            // Enter で確定、Esc で取り消して、図の操作に戻る。
            if (e.Key is Key.Enter or Key.Escape)
            {
                EndInlineEdit(commit: e.Key == Key.Enter);
                _diagram.Focus();
                e.Handled = true;
            }
        };
        Put(box, bounds.X, bounds.Y);
        box.Focus();
        box.SelectAll();
        Dispatcher.UIThread.Post(() =>
        {
            // ドラッグで足した行は、レイアウトを計算してから表示に入れる。
            if (!ReferenceEquals(_inline, box)) return;
            box.BringIntoView();
            if (!box.IsFocused) box.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void EndInlineEdit(bool commit)
    {
        var box = _inline;
        // 入力中でなければ何もしない。
        if (box is null)
        {
            return;
        }
        var apply = _inlineCommit;
        _inline = null;
        _inlineCommit = null;
        string text = box.Text ?? "";
        _diagram.Children.Remove(box);
        // 取り消しのときは、入力を捨てる。
        if (commit)
        {
            apply?.Invoke(text);
        }
    }

    /// @brief 部品を、選んでいる項目の後ろ（選択がなければ末尾）に入れる。
    private void InsertPartAtSelection(DiagramPart part)
    {
        // 選択がないときは追加先がない。
        if (_current is null)
        {
            return;
        }
        // 予備の部品は、区切りがずれている場所を探して入れる。
        if (part.Align > 0)
        {
            AddPadding(part.Align);
            return;
        }
        int index = _diagramSelected is { } selected ? _current.Fields.IndexOf(selected) + 1 : _current.Fields.Count;
        InsertPart(part, index, _diagramSelected?.WhenField, _diagramSelected?.WhenEquals);
    }

    /// @brief 部品から項目を作って指定の位置に入れ、すぐ名前を付けられるようにする。
    private void InsertPart(DiagramPart part, int index, string? whenField, string? whenEquals)
    {
        // 選択がないときは追加先がない。
        if (_current is null)
        {
            return;
        }
        // 予備の部品は、入れた場所から区切りまでの大きさで作る（名前は付けたままにする）。
        if (part.Align > 0)
        {
            InsertPadding(index, whenField, whenEquals, part.Align);
            return;
        }
        // 分岐の中に別の分岐は作れないため、条件分岐の部品は、続いている分岐の後ろ（分岐の外）へ入れる。
        bool branch = MessageDiagramParts.IsBranch(part);
        if (branch)
        {
            index = MessageDiagramParts.AfterBranches(_current.Fields, index);
            whenField = whenEquals = null;
        }
        var added = MessageDiagramParts.Create(part, _current.Fields.Select(field => field.Name ?? ""));
        EditDiagram(() => MessageDiagramParts.Insert(_current.Fields, added, index, whenField, whenEquals, keepOwnConditions: branch));
        AppLog.Debug("message_definitions.diagram_part", $"part={(part.Structure is null ? part.Id : "struct")} count={_current.Fields.Count}");
        // 条件分岐では種別（先頭）に、ほかの部品では本体（最後）に、すぐ名前を付けられるようにする。
        var named = branch ? added[0] : added[^1];
        SelectDiagramField(named);
        Dispatcher.UIThread.Post(() =>
        {
            // ドラッグ終了後のフォーカス移動・再配置が済んでから、追加した項目名を編集する。
            if (ReferenceEquals(_diagramSelected, named) && _current?.Fields.Contains(named) == true)
                BeginDiagramRename(named);
        }, DispatcherPriority.Background);
        // 分岐の中へ入れようとしたときは、外へ入れたことを伝える。
        if (branch)
        {
            SetStatus($"「{added[0].Name}」の値が 1・2 のときだけ送る項目を入れました。場合を増やすときは「{added[0].Name}」を右クリックして「この値で分岐する」を選びます。");
        }
    }

    /// @brief 選んだ項目の大きさを 1 段階変える（数値は 1 ビット、バイト列・文字列は 1 バイト、繰り返しは 1 回）。
    private void ResizeSelected(int steps)
    {
        // 選択がないときは変える対象がない。
        if (_diagramSelected is not { } field)
        {
            return;
        }
        var definitions = DefinitionMap();
        // 大きさが決まっていない項目は、図からは変えられない。
        if (MessageDiagramLayout.FixedBits(field, definitions) is not { } bits)
        {
            return;
        }
        EditDiagram(() => MessageDiagramParts.Resize(field, bits + steps * MessageDiagramParts.StepBits(field, definitions), definitions));
    }

    /// @brief 表の行から、図の同じ項目を選んで見せる。
    private void ShowInDiagram(MessageField field)
    {
        _tabs.SelectedItem = _diagramTab;
        SelectDiagramField(field);
        Dispatcher.UIThread.Post(() =>
        {
            // タブを開いたあとで、選んだブロックが見える位置まで動かす。
            if (_diagramBlocks.TryGetValue(field, out var blocks) && blocks.Count > 0)
            {
                blocks[0].BringIntoView();
            }
            _diagram.Focus();
        }, DispatcherPriority.Loaded);
    }

    /// @brief 図の項目を、表の同じ行で開く。
    private void ShowInTable(MessageField field)
    {
        _tabs.SelectedItem = _fieldsTab;
        Dispatcher.UIThread.Post(() => FocusRow(field), DispatcherPriority.Loaded);
    }

    /// @brief 押された場所の部品（項目・つまみ・分岐の見出し・「＋」）を返す。背景なら null。
    private object? DiagramTagAt(object? source)
    {
        for (var visual = source as Visual; visual is not null && !ReferenceEquals(visual, _diagram); visual = visual.GetVisualParent())
        {
            // 目印を持つ最初の部品が、押された対象。
            if (visual is Control { Tag: { } tag })
            {
                return tag;
            }
        }
        return null;
    }

    private void OnDiagramPressed(object? sender, PointerPressedEventArgs e)
    {
        // 選択がないときは図に何もない。
        if (_current is null)
        {
            return;
        }
        var properties = e.GetCurrentPoint(_diagram).Properties;
        bool left = properties.IsLeftButtonPressed;
        object? target = DiagramTagAt(e.Source);
        // 下の入力欄で入力中の値を確定させてから、選択を変える。
        _diagram.Focus();
        switch (target)
        {
            case MessageField field:
                // Ctrl/Shift のクリックは選択だけ。右クリックで既存の複数選択を解除しない。
                if (left && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0)
                {
                    ChangeDiagramSelection(field, e.KeyModifiers);
                    break;
                }
                if (left || !_diagramSelection.Contains(field)) SelectDiagramField(field);
                if (left && e.ClickCount >= 2)
                {
                    if (!OpenReferencedDefinition(field)) OpenDetail(field);
                }
                else if (left)
                {
                    ArmDiagramDrag(new DiagramDrag { Kind = DiagramDragKind.Block, Field = field }, e);
                }
                break;
            case ResizeGrip grip:
                if (left && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0)
                {
                    ChangeDiagramSelection(grip.Field, e.KeyModifiers);
                    break;
                }
                SelectDiagramField(grip.Field);
                // 左ボタンだけで大きさを変える。
                if (left)
                {
                    ArmDiagramDrag(new DiagramDrag { Kind = DiagramDragKind.Resize, Field = grip.Field }, e);
                }
                break;
            case DiagramBranch branch:
                SelectDiagramField(null);
                // 左のダブルクリックは値の変更、1 回なら分岐ごとのドラッグに備える。
                if (left && e.ClickCount >= 2)
                {
                    BeginBranchValueEdit(branch);
                }
                else if (left)
                {
                    ArmDiagramDrag(new DiagramDrag { Kind = DiagramDragKind.Group, Branch = branch }, e);
                }
                break;
            default:
                // 「＋」は末尾への追加、何もない場所は選択の解除。
                if (left && ReferenceEquals(target, AddTag))
                {
                    InsertPart(MessageDiagramParts.Basic[0], _current.Fields.Count, null, null);
                }
                else if (target is null)
                {
                    SelectDiagramField(null);
                }
                break;
        }
        // 右ボタンは、部品ごとの右クリックメニューに任せる。
        e.Handled = left;
    }

    private void OnDiagramKey(object? sender, KeyEventArgs e)
    {
        // 名前の入力中のキーは入力欄に任せ、図そのものにフォーカスがあるときだけ扱う。
        if (!ReferenceEquals(e.Source, _diagram) || _current is null)
        {
            return;
        }
        if (HandleDiagramClipboardKey(e))
        {
            e.Handled = true;
            return;
        }
        if (_current.Fields.Count == 0) return;
        var field = _diagramSelected;
        int step = e.Key switch { Key.Left or Key.Up => -1, Key.Right or Key.Down => 1, _ => 0 };
        // 矢印キー：そのままなら選択の移動、Alt なら並べ替え、Shift なら大きさの変更。
        if (step != 0)
        {
            // Alt と Shift の操作は、選んでいる項目に対して行う。
            if (e.KeyModifiers == KeyModifiers.Alt && field is not null)
            {
                MoveField(field, step);
            }
            else if (e.KeyModifiers == KeyModifiers.Shift && field is not null)
            {
                ResizeSelected(step);
            }
            else if (e.KeyModifiers == KeyModifiers.None)
            {
                int index = field is null ? (step > 0 ? -1 : _current.Fields.Count) : _current.Fields.IndexOf(field);
                SelectDiagramField(_current.Fields[Math.Clamp(index + step, 0, _current.Fields.Count - 1)]);
            }
            e.Handled = true;
            return;
        }
        // 残りのキーは、選んでいる項目があるときだけ使う。
        if (field is null)
        {
            return;
        }
        // Enter で中身を開く、F2 で名前の変更、Delete で削除。
        if (e.Key == Key.Enter)
        {
            OpenDetail(field);
            e.Handled = true;
        }
        else if (e.Key == Key.F2)
        {
            BeginDiagramRename(field);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            DeleteDiagramSelection();
            e.Handled = true;
        }
    }
}
