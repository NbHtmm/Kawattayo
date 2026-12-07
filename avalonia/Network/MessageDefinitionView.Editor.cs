using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    /// @brief 一覧や選択肢に出す値と表示名の組。
    private sealed record Choice(string? Value, string Label)
    {
        public override string ToString() => Label;
    }

    /// @brief 項目 1 件分の入力欄。モデルの MessageField を直接書き換える。表の行と、図の「中身」の両方で使う。
    private sealed class FieldRow
    {
        internal FieldRow(MessageField field, bool detail, double scale)
        {
            Field = field;
            Detail = detail;
            // 幅を決めている入力欄は、文字サイズの設定に合わせて広げる（文字が欄からはみ出さないように）。
            Element.MinWidth = Length.MinWidth = 110 * scale;
            Size.Width = 80 * scale;
            Structure.MinWidth = 200 * scale;
            CountMode.MinWidth = 130 * scale;
            Count.Width = 64 * scale;
            if (detail)
            {
                MaxByteCount.Width = MinByteCount.Width = 120 * scale;
            }
            Terminator.Width = 120 * scale;
            Alignment.MinWidth = 112 * scale;
            SizeScope.MinWidth = 150 * scale;
            SizeUnit.MinWidth = 118 * scale;
            SizeLine = Line(ElementLabel, Element, Length, Size, Unit, Structure);
            var countLabel = Label("回数");
            // 2 行の入力欄の左端がそろうように、見出しの幅を合わせる。
            ElementLabel.Width = countLabel.Width = 44 * scale;
            CountLine = Line(countLabel, CountMode, Count, CountUnit);
            ScopeLine = Line(Label("範囲"), SizeScope, SizeUnit);
            MaxByteLine = detail ? Line(Label("値域"), MinByteCount, Label("～"), MaxByteCount) : Line();
            RangeCell = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), ColumnSpacing = 4 };
            if (!detail)
            {
                Place(RangeCell, MinByteCount, 0, 0);
                Place(RangeCell, Label("～"), 0, 1);
                Place(RangeCell, MaxByteCount, 0, 2);
            }
            TerminatorLine = Line(Label("終端 (16進)"), Terminator);
            AlignmentLine = Line(Label("境界"), Alignment, AlignmentCount, Label("バイト"));
            EnumLine = Line(Label("列挙型"), EnumType);
            SizePanel = new StackPanel { Spacing = 3, Children = { SizeLine } };
            if (detail)
            {
                foreach (var section in new[] { CountLine, ScopeLine, MaxByteLine, TerminatorLine, AlignmentLine, EnumLine })
                {
                    SizePanel.Children.Add(section);
                }
            }
            else
            {
                // 項目表は1行のまま。種類ごとの補足設定は、ボタンを押したときだけ開く。
                Element.MaxWidth = 152 * scale;
                Length.MaxWidth = 200 * scale;
                Structure.MaxWidth = 300 * scale;
                Unit.MaxWidth = 90 * scale;
                Unit.TextTrimming = TextTrimming.CharacterEllipsis;
                Settings.Flyout = new Flyout
                {
                    Content = new StackPanel { Spacing = 6, Children = { CountLine, ScopeLine, TerminatorLine, AlignmentLine, EnumLine } }
                };
            }
            DefaultCell = new Panel { Children = { Default, Auto } };
            IdentifyCell.Children.Add(Identify);
            Cells = [Name, Japanese, English, Kind, Element, Length, Size, Structure, CountMode, Count, MinByteCount, MaxByteCount, EnumType, Terminator, Alignment, AlignmentCount, SizeScope, SizeUnit, Default, Little, Identify];
        }

        internal MessageField Field { get; }
        // 図の「中身」に出す入力欄のとき true。
        internal bool Detail { get; }
        internal TextBox Name { get; } = new() { MaxLength = 40 };
        internal TextBox Japanese { get; } = new() { MaxLength = 120, PlaceholderText = "任意" };
        internal TextBox English { get; } = new() { MaxLength = 120, PlaceholderText = "任意" };
        internal ComboBox Kind { get; } = new() { ItemsSource = Kinds, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 5, 0, 7) };
        internal TextBlock ElementLabel { get; } = Label("1 回分");
        internal ComboBox Element { get; } = new();
        internal ComboBox Length { get; } = new();
        internal TextBox Size { get; } = new();
        internal TextBlock Unit { get; } = new() { VerticalAlignment = VerticalAlignment.Center };
        internal ComboBox Structure { get; } = new();
        internal ComboBox CountMode { get; } = new();
        // 桁数で切り詰めず、固定回数・最大回数とも定義全体の検証で範囲を確認する。
        internal TextBox Count { get; } = new();
        internal TextBox MaxByteCount { get; } = new() { PlaceholderText = "必須" };
        internal TextBox MinByteCount { get; } = new() { PlaceholderText = "必須" };
        internal TextBox Terminator { get; } = new() { PlaceholderText = "00" };
        internal ComboBox EnumType { get; } = new() { MinWidth = 160, MaxWidth = 280 };
        internal ComboBox Alignment { get; } = new() { ItemsSource = AlignmentChoices };
        internal TextBox AlignmentCount { get; } = new() { Width = 85 };
        internal TextBlock CountUnit { get; } = new() { VerticalAlignment = VerticalAlignment.Center };
        internal ComboBox SizeScope { get; } = new();
        internal ComboBox SizeUnit { get; } = new() { ItemsSource = SizeUnits };
        internal TextBox Default { get; } = new() { MaxLength = 2400 };
        internal TextBlock Auto { get; } = new() { Text = "自動で入ります", Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 6, 0, 0) };
        internal Button Inner { get; } = new()
        {
            Background = Brushes.Transparent, BorderThickness = default, Padding = new Thickness(0),
            MinWidth = 0, MinHeight = 28, HorizontalContentAlignment = HorizontalAlignment.Center
        };
        internal CheckBox Little { get; } = new();

        internal CheckBox Identify { get; } = new();
        internal Panel IdentifyCell { get; } = new();
        internal Button Settings { get; } = new() { Content = "設定…", Padding = new Thickness(7, 4) };
        // 詳細フォームと表で同じ入力欄を使い、置き場所だけを変える。
        internal StackPanel SizeLine { get; }
        internal StackPanel CountLine { get; }
        internal StackPanel ScopeLine { get; }
        internal StackPanel MaxByteLine { get; }
        internal Grid RangeCell { get; }
        internal StackPanel TerminatorLine { get; }
        internal StackPanel AlignmentLine { get; }
        internal StackPanel EnumLine { get; }
        internal StackPanel SizePanel { get; }
        internal Panel DefaultCell { get; }
        // 埋め込んだ共通型の中の項目と、メッセージごとの値。
        internal Border InnerHost { get; } = new()
        {
            IsVisible = false, Margin = new Thickness(44, 4, 0, 2), Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(4),
            Background = RowBrush, BorderBrush = RowLineBrush, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left
        };
        // 表の行の枠。選択と、つながっている項目の色を付ける。
        internal Border? Frame { get; set; }
        // 図の「中身」に出す説明と、初期値の見出し。
        internal TextBlock? Info { get; set; }
        internal TextBlock? DefaultLabel { get; set; }
        // フォーカスを戻すときに使う、入力欄の並び。
        internal Control[] Cells { get; }
        internal string NameBeforeEdit { get; set; } = "";

        private static StackPanel Line(params Control[] parts)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            foreach (var part in parts)
            {
                part.Margin = default;
                line.Children.Add(part);
            }
            return line;
        }
    }

    /// @brief 通信マップの識別条件の入力途中の値。保存・検証のときに CaptureMessageRule へ変換する。
    private sealed class RuleDraft
    {
        internal string Message { get; set; } = "";
        internal string? Protocol { get; set; }
        internal string Port { get; set; } = "";
        internal string Prefix { get; set; } = "";
        internal Dictionary<string, string> Fields { get; } = new(StringComparer.Ordinal);

        internal static RuleDraft From(CaptureMessageRule rule)
        {
            var draft = new RuleDraft
            {
                Message = rule.Message ?? "", Protocol = rule.Protocol,
                Port = rule.Port?.ToString(CultureInfo.InvariantCulture) ?? "", Prefix = rule.Prefix ?? ""
            };
            foreach (var field in rule.Fields ?? [])
            {
                draft.Fields[field.Field] = field.Value;
            }
            return draft;
        }

        private IEnumerable<KeyValuePair<string, string>> UsedFields =>
            Fields.Where(pair => !string.IsNullOrWhiteSpace(pair.Value)).OrderBy(pair => pair.Key, StringComparer.Ordinal);

        internal RuleDraft Clone()
        {
            var copy = new RuleDraft { Message = Message, Protocol = Protocol, Port = Port, Prefix = Prefix };
            foreach (var pair in Fields)
            {
                copy.Fields[pair.Key] = pair.Value;
            }
            return copy;
        }

        internal string Key => string.Join("|", Message, Protocol ?? "", Port.Trim(), Prefix.Replace(" ", "").ToUpperInvariant(),
            string.Join(",", UsedFields.Select(pair => pair.Key + "=" + pair.Value.Trim())));

        internal CaptureMessageRule ToRule()
        {
            int? port = null;
            string text = Port.Trim();
            // 空欄のポートは「どのポートでも」を表す。
            if (text.Length > 0)
            {
                // 数字以外のポートは検証で利用者に直してもらう。
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
                {
                    throw new InvalidDataException($"「{Message}」の識別条件のポートは 1～65535 の数字で入力してください。");
                }
                port = value;
            }
            var fields = UsedFields.Select(pair => new CaptureFieldMatch(pair.Key, pair.Value.Trim())).ToArray();
            string prefix = Prefix.Replace(" ", "", StringComparison.Ordinal).Trim();
            return new(Message, Protocol, port, prefix.Length == 0 ? null : prefix, fields.Length == 0 ? null : fields);
        }
    }

    // 役割のある数値（プロトコルID・メッセージID・メッセージサイズ）も、種類として選べるようにする。値は「種類:役割」。
    private static readonly Choice[] Kinds =
    [
        new("UInt", "数値"), new("Hex", "バイト列"), new("Text", "文字列"),
        new("Struct", "共通型"), new("Repeat", "繰り返し"), new("Padding", "自動予備（境界合わせ）"),
        new("UInt:ProtocolId", "プロトコルID"), new("UInt:MessageId", "メッセージID"), new("UInt:Size", "メッセージサイズ")
    ];
    // 項目名として使えない値で、長さ参照と終端方式を区別する。
    private const string TerminatedLength = "\u0001";
    private static readonly Choice[] AlignmentChoices =
        [new("1", "1 バイト"), new("2", "2 バイト"), new("4", "4 バイト"), new(null, "指定バイト")];
    private static readonly Choice[] SizeUnits = [new("1", "バイト単位"), new("2", "2 バイト単位"), new("4", "4 バイト単位")];
    private static readonly Choice[] Protocols = [new(null, "TCP・UDP どちらも"), new("TCP", "TCP"), new("UDP", "UDP")];
    private static readonly IBrush[] FieldColors =
    [
        new SolidColorBrush(Color.FromArgb(0x70, 0x4C, 0x9A, 0xFF)), new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xA9, 0x3A)),
        new SolidColorBrush(Color.FromArgb(0x70, 0x3C, 0xC8, 0x7A)), new SolidColorBrush(Color.FromArgb(0x70, 0xE0, 0x5C, 0xB0)),
        new SolidColorBrush(Color.FromArgb(0x70, 0x9A, 0x7B, 0xFF)), new SolidColorBrush(Color.FromArgb(0x70, 0x30, 0xC0, 0xC8))
    ];
    // 未入力の必須欄だけを赤で示す。入力済みの欄は通常の色に戻す。
    private static readonly IBrush MissingBrush = new SolidColorBrush(Color.FromArgb(0x60, 0xE0, 0x40, 0x40));
    private static readonly IBrush BranchBrush = new SolidColorBrush(Color.FromArgb(0x90, 0x9A, 0x7B, 0xFF));

    private readonly TextBlock _kindLabel = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _name = new() { MaxLength = 40, PlaceholderText = "例: status_request" };
    private readonly TextBox _maxWireBytes = new() { PlaceholderText = "空欄：1 MiB", Width = 162, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _maxWireLabel = Label("上限（バイト）");
    private readonly TextBox _japanese = new() { MaxLength = 120, PlaceholderText = "例: 状態要求" };
    private readonly TextBox _english = new() { MaxLength = 120, PlaceholderText = "例: Status request" };
    private readonly TextBox _description = new() { MaxLength = 500, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, PlaceholderText = "任意（用途や送るタイミングなど）" };
    private readonly TextBlock _usage = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
    private readonly StackPanel _fieldRows = new() { Spacing = 4 };
    private readonly StackPanel _ruleRows = new() { Spacing = 6 };
    private readonly StackPanel _ruleSection = new() { Spacing = 8, Margin = new Thickness(4, 8, 8, 12) };
    private readonly TabControl _tabs = new() { Margin = new Thickness(6, 0, 6, 0) };
    private readonly TabItem _fieldsTab = Tab("項目"), _diagramTab = Tab("図で編集"), _trialTab = Tab("お試し入力とプレビュー"), _rulesTab = Tab("通信マップでの識別");
    private readonly List<FieldRow> _rows = [];
    private readonly Button _popOut = new() { Content = "別ウィンドウで開く", Padding = new Thickness(8, 2), HorizontalAlignment = HorizontalAlignment.Right };
    private string _nameBeforeEdit = "";
    private bool _rebuildingFields, _rebuildPending;

    private static long? ParseWireLimit(string? input)
    {
        string text = input?.Trim() ?? "";
        if (text.Length == 0) return null;
        long factor = 1;
        foreach (var (suffix, multiplier) in new (string, long)[]
        {
            ("GiB", 1024L * 1024 * 1024), ("MiB", 1024L * 1024), ("KiB", 1024L), ("B", 1L)
        })
        {
            if (!text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            text = text[..^suffix.Length].TrimEnd();
            factor = multiplier;
            break;
        }
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long size) &&
            size >= 1 && size <= Format.MaxConfiguredMessageBytes / factor ? size * factor : 0;
    }

    private Control BuildEditor()
    {
        AutomationProperties.SetAutomationId(_popOut, "MessageDefinitionPopOut");
        ToolTip.SetTip(_popOut, "この定義だけのウィンドウを開きます。共通型とメッセージを並べて編集できます。一覧のダブルクリックでも開けます。");
        _popOut.Click += (_, _) =>
        {
            // 定義を開いているときだけ、別ウィンドウに出せる。
            if (_current is { } shown)
            {
                OpenDetached(shown);
            }
        };
        AutomationProperties.SetAutomationId(_name, "MessageDefinitionName");
        AutomationProperties.SetAutomationId(_japanese, "MessageDefinitionJapanese");
        AutomationProperties.SetAutomationId(_maxWireBytes, "MessageDefinitionMaxWireBytes");
        AutomationProperties.SetName(_maxWireBytes, "最大メッセージサイズ（バイト）");
        ToolTip.SetTip(_maxWireBytes, "ヘッダを含む通信データの上限です。1 バイト～16 GiB。「16 GiB」のように単位付きでも入力できます（空欄は 1 MiB）。一括変換や UDP の上限とは別です。");
        _maxWireBytes.TextChanged += (_, _) => OnDefinitionEdited(() =>
        {
            if (_current!.IsStructure) return;
            _current.MaxWireBytes = ParseWireLimit(_maxWireBytes.Text);
        });
        AutomationProperties.SetAutomationId(_english, "MessageDefinitionEnglish");
        AutomationProperties.SetAutomationId(_hex, "MessageDefinitionPreview");
        AutomationProperties.SetAutomationId(_fieldRows, "MessageDefinitionFields");
        AutomationProperties.SetAutomationId(_ruleRows, "MessageDefinitionRules");
        ToolTip.SetTip(_name, "通信模擬のノードや通信マップは、この名前で定義を参照します。変えると参照元も追従します。");
        Required(_name);
        _name.GotFocus += (_, _) => _nameBeforeEdit = _current?.Name ?? "";
        _name.LostFocus += (_, _) => CommitDefinitionName();
        _name.KeyDown += (_, e) =>
        {
            // Enter で名前の変更を確定する。
            if (e.Key == Key.Enter)
            {
                CommitDefinitionName();
            }
        };
        _japanese.TextChanged += (_, _) => UpdateNames();
        _english.TextChanged += (_, _) => UpdateNames();
        _description.TextChanged += (_, _) => UpdateNames();
        _japanese.LostFocus += (_, _) => _ = AutoTranslate();
        _english.LostFocus += (_, _) => _ = AutoTranslate();

        var translate = Command("空欄を翻訳で補う", "MessageDefinitionTranslate", () => _ = TranslateMissing(explicitRequest: true),
            "和名・英名の片方だけが入力されている名前を、共通設定の翻訳AIでもう片方に訳します。名前だけを送信します。");
        var basics = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto"), };
        Place(basics, _kindLabel, 0, 0, span: 4);
        // 開いている定義だけを、別のウィンドウに出して並べて見られるようにする（別ウィンドウの中には出さない）。
        _popOut.IsVisible = _owner is null;
        Place(basics, _popOut, 0, 4);
        Place(basics, Label("名前（参照キー）＊"), 1, 0);
        Place(basics, _name, 1, 1, span: 4);
        Place(basics, Label("和名"), 2, 0);
        Place(basics, _japanese, 2, 1);
        Place(basics, Label("英名"), 2, 2);
        Place(basics, _english, 2, 3);
        Place(basics, translate, 2, 4);
        Place(basics, Label("説明"), 3, 0);
        Place(basics, _description, 3, 1, span: 4);
        Place(basics, _maxWireLabel, 4, 0);
        Place(basics, _maxWireBytes, 4, 1, span: 4);

        var addField = Command("＋項目を末尾に追加", "MessageDefinitionAddField", AddField, "末尾に項目を追加します。途中に入れるときは各行の「⋯」から挿入します。");
        var addPadding = Command("＋予備を入れてバイト境界にそろえる", "MessageDefinitionAddPadding", () => AddPadding(8),
            "ビット単位の項目がバイトの区切りで終わっていない場所に、残りのビットを埋める予備の項目（reserved）を入れます。"
            + "行を選んでいて、その後ろがずれているときは、そこへ入れます。");
        _fieldPaddingButton = addPadding;
        _fieldAddButton = addField;
        var fields = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = _fieldRows
        };
        var fieldsHint = Hint("上から順に送受信します。「＊」の欄は必須です。行の「⋯」または右クリックで、移動・挿入・分岐・削除ができます。「図で編集」のタブでも同じ項目を編集できます。");
        ToolTip.SetTip(fieldsHint, "「ヘッダ」にした数値は、通信マップの一覧に表示され、識別条件にも使えます。"
            + "可変長のバイト列・文字列は、前にある数値項目を「長さ」として選びます。値によって送る項目を変えるときは、数値項目の「⋯」→「この値で分岐する」を選びます。");
        var addRule = Command("＋識別条件を追加", "MessageDefinitionAddRule", AddRule, "通信マップで、このメッセージと判定する条件を追加します。");
        _ruleSection.Children.Add(Hint("記録したパケットのペイロード全体がこのメッセージの形に合い、さらに次の条件をすべて満たすと、通信マップの一覧にメッセージ名を表示します。"
            + "ポート・先頭バイト・ヘッダの値のうち、少なくとも1つを指定してください。"));
        _ruleSection.Children.Add(_ruleRows);
        _ruleSection.Children.Add(addRule);

        AutomationProperties.SetAutomationId(_linkInfo, "MessageDefinitionLinks");
        AutomationProperties.SetAutomationId(_numericRangeToggle, "MessageDefinitionToggleNumericRanges");
        _numericRangeToggle.IsCheckedChanged += (_, _) => SetNumericRangesVisible(_numericRangeToggle.IsChecked == true);
        var fieldButtons = new WrapPanel { Children = { addField, addPadding } };
        addField.Margin = new Thickness(0, 0, 8, 4);
        _fieldsTab.Content = TabPage(new StackPanel { Spacing = 8, Margin = new Thickness(4, 8, 8, 12), Children = { fieldsHint, _numericRangeToggle, _linkInfo, fields, fieldButtons } });
        // タブを切り替えたら、図の「中身」は閉じる（表と同時には出さない）。
        _tabs.SelectionChanged += (_, e) =>
        {
            // 中の入力欄の選択の通知も届くため、タブ自身の切り替えだけを扱う。
            if (ReferenceEquals(e.Source, _tabs) && !ReferenceEquals(_tabs.SelectedItem, _diagramTab))
            {
                CloseDetail();
            }
        };
        _diagramTab.Content = BuildDiagram();
        _trialTab.Content = TabPage(BuildTrial());
        _rulesTab.Content = TabPage(_ruleSection);
        _checkTab.Content = TabPage(BuildCheck());
        AutomationProperties.SetAutomationId(_tabs, "MessageDefinitionTabs");
        AutomationProperties.SetAutomationId(_fieldsTab, "MessageDefinitionFieldsTab");
        AutomationProperties.SetAutomationId(_diagramTab, "MessageDefinitionDiagramTab");
        AutomationProperties.SetAutomationId(_trialTab, "MessageDefinitionTrialTab");
        AutomationProperties.SetAutomationId(_rulesTab, "MessageDefinitionRulesTab");
        _tabs.Items.Add(_fieldsTab);
        _tabs.Items.Add(_diagramTab);
        _tabs.Items.Add(_trialTab);
        // 旧登録は読み込んだまま保持する。識別指定は項目表で編集する。
        _tabs.Items.Add(_checkTab);

        // 名前などの基本情報は上に固定し、項目（表）・図・お試し入力・識別条件はタブで切り替える。表と図は同じ項目を編集する。
        var top = new StackPanel { Margin = new Thickness(12, 10, 14, 6), Spacing = 6, Children = { basics, _usage } };
        var editor = new DockPanel();
        DockPanel.SetDock(top, PanelDock.Top);
        editor.Children.Add(top);
        editor.Children.Add(_tabs);
        return editor;
    }

    /// @brief 本文と同じ程度の文字の大きさのタブ。既定の大きな見出しにしない。
    private static TabItem Tab(string header) =>
        new() { Header = new TextBlock { Text = header, FontSize = 14 }, MinHeight = 34, Padding = new Thickness(12, 4) };

    private static void SetTabHeader(TabItem tab, string header)
    {
        var text = (TextBlock)tab.Header!;
        // 同じ見出しなら、並べ直さない。
        if (text.Text == header)
        {
            return;
        }
        text.Text = header;
        // 見出しが長くなっても、タブの並びが前の幅のまま残って文字が切れることがあるため、並びの測り直しを頼む。
        (Avalonia.VisualTree.VisualExtensions.GetVisualParent(tab) as Layoutable)?.InvalidateMeasure();
    }

    /// @brief タブの中身を縦にスクロールできるようにする。
    private static ScrollViewer TabPage(Control content) => new() { Content = content, Padding = new Thickness(6, 0, 0, 0) };

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) };

    /// @brief 項目の表の列幅。英名の列は「表示」で出したときだけ幅を取る。
    private ColumnDefinitions FieldColumns() => new(FieldColumnsText(_showEnglish, DesktopAppearance.TextScale(), _showNumericRanges));

    /// @brief 項目の表の列幅を、文字サイズの倍率に合わせて返す。色の目印の列（2 列目）だけは、文字を出さないので広げない。
    internal static string FieldColumnsText(bool english, double scale, bool ranges = false)
    {
        int[] widths = [60, 10, 120, 104, english ? 104 : 0, 152, 306, 78, ranges ? 232 : 0, 124, 32, 62];
        return string.Join(",", widths.Select((width, index) => index == 1 ? width : (int)Math.Round(width * scale)));
    }
    private const int EnglishColumn = 4, RangeColumn = 8;
    private readonly CheckBox _numericRangeToggle = new() { Content = "値域の列を表示" };

    private void SetNumericRangesVisible(bool show)
    {
        if (_showNumericRanges == show)
        {
            return;
        }
        _showNumericRanges = show;
        _numericRangeToggle.IsChecked = show;
        RebuildFields();
    }

    /// @brief 行の操作をまとめた「⋯」ボタン。右クリックと同じメニューを開く。
    private static Button MoreButton(string name, MenuFlyout menu)
    {
        var button = new Button { Content = "⋯", Padding = new Thickness(8, 2), Flyout = menu };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, "移動・挿入・分岐・削除");
        return button;
    }

    /// @brief 見出しと操作の組からメニューを作る。見出しが null の組は区切り線にする。
    private static MenuFlyout RowMenu(params (string? Header, Action? Action)[] entries)
    {
        var menu = new MenuFlyout();
        foreach (var (header, action) in entries)
        {
            // 見出しのない組は区切り線。
            if (header is null || action is null)
            {
                menu.Items.Add(new Separator());
                continue;
            }
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        return menu;
    }

    private static TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };

    private static void Place(Grid grid, Control control, int row, int column, int span = 1)
    {
        control.Margin = new Thickness(control.Margin.Left, 3, 6, 3);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        Grid.SetColumnSpan(control, span);
        grid.Children.Add(control);
    }

    /// @brief 必須の入力欄が空の間だけ赤で示し、入力されたら通常の色に戻す。
    private static void Required(TextBox box)
    {
        void Paint()
        {
            // 入力済みなら、テーマの通常の色に戻す。
            if (!string.IsNullOrWhiteSpace(box.Text))
            {
                box.ClearValue(TemplatedControl.BackgroundProperty);
                return;
            }
            box.Background = MissingBrush;
        }
        Paint();
        // TextChanged は遅れて届くことがあるため、値の変更そのものを見て塗り直す。
        box.PropertyChanged += (_, e) =>
        {
            // 文字以外の変更では塗り直さない。
            if (e.Property == TextBox.TextProperty)
            {
                Paint();
            }
        };
    }

    /// @brief 選択が必須のコンボボックスが未選択の間だけ赤で示し、選ばれたら通常の色に戻す。
    private static void Required(ComboBox box)
    {
        void Paint()
        {
            // 選択済みなら、テーマの通常の色に戻す。
            if (box.SelectedItem is not null)
            {
                box.ClearValue(TemplatedControl.BackgroundProperty);
                return;
            }
            box.Background = MissingBrush;
        }
        Paint();
        box.SelectionChanged += (_, _) => Paint();
    }

    /// @brief 選んだ定義を編集欄に表示する。null なら編集欄を隠す。
    private void ShowDefinition(MessageFormat? format)
    {
        CloseDetail();
        _current = format;
        _editor.IsVisible = format is not null;
        _emptyHint.IsVisible = format is null;
        Revalidate();
        // 選択がないときは、隠した編集欄に古い値を残さない。
        if (format is null)
        {
            _rows.Clear();
            _fieldRows.Children.Clear();
            _ruleRows.Children.Clear();
            ShowPreview();
            RefreshDiagram();
            return;
        }
        _binding = true;
        try
        {
            _kindLabel.Text = format.IsEnum
                ? "列挙型：数値に名前を付けて、メッセージIDや分岐の選択肢で使い回せます。"
                : format.IsStructure
                ? "共通型：ヘッダなど、複数のメッセージに埋め込んで使う部品です（単独では送受信しません）。メッセージの項目で種類を「共通型」にして選びます。値がメッセージごとに違う項目は、埋め込み先の「中の値」で決めます。"
                : "メッセージ：送受信する1件分の形です。";
            _name.Text = format.Name;
            _japanese.Text = format.Names?.Japanese ?? "";
            _english.Text = format.Names?.English ?? "";
            _description.Text = format.Names?.Description ?? "";
            _maxWireBytes.IsVisible = _maxWireLabel.IsVisible = !format.IsStructure;
            _maxWireBytes.Text = format.MaxWireBytes?.ToString(CultureInfo.InvariantCulture) ?? "";
        }
        finally
        {
            _binding = false;
        }
        SetEnumEditorMode(format.IsEnum);
        ShowUsage();
        RebuildFields();
        RebuildRules();
        ShowPreview();
        RefreshDiagram();
        _shownKey = ViewKey();
        CaptionChanged?.Invoke();
    }

    private void ShowUsage()
    {
        // 選択がないときは表示するものがない。
        if (_current is null)
        {
            return;
        }
        var users = _definitions.Where(item => item.Fields.Any(field => field.EnumType == _current.Name ||
            field.Kind is "Struct" or "Repeat" && field.Structure == _current.Name))
            .Select(item => item.Name).ToArray();
        _usage.Text = _current.IsEnum
            ? (users.Length == 0 ? "まだどの数値項目にも使われていません。" : "参照している定義：" + string.Join("、", users))
            : _current.IsStructure ? (users.Length == 0 ? "まだどのメッセージにも埋め込まれていません。" : "埋め込んでいる定義：" + string.Join("、", users))
            : "";
        _usage.IsVisible = _usage.Text.Length > 0;
    }

    private void UpdateNames()
    {
        // 値を流し込んでいる間や、選択がないときは書き戻さない。
        if (_binding || _current is null)
        {
            return;
        }
        var names = ProtocolNames.Create(_japanese.Text, _english.Text, _current.Names?.Code, _description.Text);
        // 画面へ流し込んだ値の通知は遅れて届くため、値が変わらない通知は編集として扱わない。
        if (names == _current.Names)
        {
            return;
        }
        _current.Names = names;
        MarkChanged();
        RefreshListLabels();
    }

    /// @brief 一覧の表示名だけを更新する（選択と入力位置を保つ）。
    private void RefreshListLabels() => RefreshList(_current?.Name);

    /// @brief 定義の名前を確定し、共通型の参照元・識別条件を新しい名前へ追従させる。
    private void CommitDefinitionName()
    {
        // 選択がないとき、または値の流し込み中は何もしない。
        if (_current is null || _binding)
        {
            return;
        }
        string next = _name.Text?.Trim() ?? "";
        string previous = _current.Name;
        // 変わっていなければ何もしない。
        if (next == previous)
        {
            return;
        }
        // 空や重複の名前は受け付けず、元の名前に戻す。
        if (next.Length == 0 || _definitions.Any(item => !ReferenceEquals(item, _current) && item.Name == next))
        {
            SetStatus(next.Length == 0 ? "名前は空にできません。" : $"「{next}」はすでに使われています。別の名前にしてください。");
            _binding = true;
            _name.Text = previous;
            _binding = false;
            return;
        }
        _current.Name = next;
        foreach (var field in _definitions.SelectMany(item => item.Fields).Where(field => field.Kind is "Struct" or "Repeat" && field.Structure == previous))
        {
            field.Structure = next;
        }
        foreach (var field in _definitions.SelectMany(item => item.Fields).Where(field => field.EnumType == previous))
        {
            field.EnumType = next;
        }
        foreach (var rule in _rules.Where(rule => rule.Message == previous))
        {
            rule.Message = next;
        }
        AppLog.Debug("message_definitions.renamed", $"structure={_current.IsStructure}");
        RefreshListLabels();
        RebuildFields();
        MarkChanged();
    }

    private string NewFieldName()
    {
        string name = "field1";
        for (int i = 2; _current!.Fields.Any(field => field.Name == name); i++)
        {
            name = "field" + i;
        }
        return name;
    }

    private void AddField()
    {
        if (_current is { IsEnum: true } enumeration)
        {
            AddEnumMember(enumeration);
            return;
        }
        InsertField(after: null, condition: null);
    }

    /// @brief 項目を追加する。after を指定するとその直後に、なければ末尾に入れる。分岐の中では同じ条件を引き継ぐ。
    private void InsertField(MessageField? after, MessageField? condition)
    {
        // 選択がないときは追加先がない。
        if (_current is null)
        {
            return;
        }
        var field = new MessageField { Name = NewFieldName(), Bits = 8, WhenField = condition?.WhenField, WhenEquals = condition?.WhenEquals };
        int index = after is null ? _current.Fields.Count : _current.Fields.IndexOf(after) + 1;
        _current.Fields.Insert(index, field);
        RebuildFields();
        MarkChanged();
        FocusRow(field);
    }

    private void FocusRow(MessageField field)
    {
        var row = _rows.FirstOrDefault(item => ReferenceEquals(item.Field, field));
        row?.Name.Focus();
        row?.Name.SelectAll();
    }

    /// @brief 数値項目の値で切り替わる分岐を追加する。既存の分岐の後ろに、まだ使っていない値で作る。
    private void AddBranch(MessageField selector)
    {
        // 選択がないときは追加先がない。
        if (_current is null)
        {
            return;
        }
        var used = _current.Fields.Where(field => field.WhenField == selector.Name).Select(field => field.WhenEquals).ToHashSet(StringComparer.Ordinal);
        int value = 0;
        while (used.Contains(value.ToString(CultureInfo.InvariantCulture)))
        {
            value++;
        }
        int last = _current.Fields.FindLastIndex(field => field.WhenField == selector.Name);
        int index = (last >= 0 ? last : _current.Fields.IndexOf(selector)) + 1;
        string match = EnumMemberChoices(selector.EnumType).FirstOrDefault(choice => choice.Value is { } name && !used.Contains(name))?.Value ??
            value.ToString(CultureInfo.InvariantCulture);
        var field = new MessageField { Name = NewFieldName(), Bits = 8, WhenField = selector.Name, WhenEquals = match };
        _current.Fields.Insert(index, field);
        RebuildFields();
        MarkChanged();
        FocusRow(field);
    }

    /// @brief 項目を、無条件の1項目または同じ条件が続く分岐ブロックの単位に分ける。
    private List<List<MessageField>> Units()
    {
        var units = new List<List<MessageField>>();
        foreach (var field in _current?.Fields ?? [])
        {
            bool conditional = !string.IsNullOrEmpty(field.WhenField);
            // 直前と同じ条件の項目は、同じ分岐ブロックにまとめる。
            if (conditional && units.Count > 0 && units[^1][0] is var head && head.WhenField == field.WhenField && head.WhenEquals == field.WhenEquals)
            {
                units[^1].Add(field);
            }
            else
            {
                units.Add([field]);
            }
        }
        return units;
    }

    /// @brief 項目を1つ動かす。分岐の中では同じ分岐の中だけで、無条件の項目は分岐ブロックをまたいで動かす。
    private void MoveField(MessageField field, int offset)
    {
        // 選択がないときは並べ替える対象がない。
        if (_current is null)
        {
            return;
        }
        var units = Units();
        int unit = units.FindIndex(items => items.Contains(field));
        // 分岐の中の項目は、同じ分岐の中で入れ替える。
        if (!string.IsNullOrEmpty(field.WhenField))
        {
            var items = units[unit];
            int index = items.IndexOf(field);
            int target = index + offset;
            // 分岐の端からは出さない（条件を変えずに位置だけ動かすと、別の分岐に見えてしまうため）。
            if (target < 0 || target >= items.Count)
            {
                return;
            }
            items.RemoveAt(index);
            items.Insert(target, field);
            ApplyUnits(units);
            return;
        }
        MoveUnit(units, unit, offset);
    }

    /// @brief 無条件の項目や分岐ブロックを、隣の単位と入れ替える。
    private void MoveUnit(List<List<MessageField>> units, int unit, int offset)
    {
        int target = unit + offset;
        // 先頭より前、末尾より後ろへは動かさない。
        if (unit < 0 || target < 0 || target >= units.Count)
        {
            return;
        }
        (units[unit], units[target]) = (units[target], units[unit]);
        ApplyUnits(units);
    }

    private void ApplyUnits(List<List<MessageField>> units)
    {
        _current!.Fields.Clear();
        _current.Fields.AddRange(units.SelectMany(items => items));
        RebuildFields();
        MarkChanged();
    }

    private void RemoveField(MessageField field)
    {
        // 選択がないときは削除する対象がない。
        if (_current is null)
        {
            return;
        }
        _current.Fields.Remove(field);
        // 共通型から消した項目に、埋め込み先で決めた値や識別条件を残さない。
        if (_current.IsStructure && !string.IsNullOrEmpty(field.Name))
        {
            FollowStructureField(field.Name, null);
        }
        RebuildFields();
        RebuildRules();
        MarkChanged();
    }

    /// @brief 項目の入力行を作り直す。構造が変わったとき（追加・削除・並べ替え・種類の変更）だけ呼ぶ。
    private void RebuildFields()
    {
        // 作り直しで入力欄が消えると LostFocus から再び呼ばれるため、途中では重ねず、終わってからもう一度作り直す。
        if (_rebuildingFields)
        {
            _rebuildPending = true;
            return;
        }
        _rebuildingFields = true;
        try
        {
            do
            {
                _rebuildPending = false;
                RebuildFieldsOnce();
            }
            while (_rebuildPending);
        }
        finally
        {
            _rebuildingFields = false;
        }
    }

    private void RebuildFieldsOnce()
    {
        _rows.Clear();
        _fieldRows.Children.Clear();
        // 選択がないときは作る行がない。
        if (_current is null)
        {
            return;
        }
        if (_current.IsEnum)
        {
            SetTabHeader(_fieldsTab, $"項目（{_current.Fields.Count}）");
            BuildEnumRows(_current);
            return;
        }
        // 貼り付けや旧部品の挿入でも、長さの値域を参照先にそろえてから表示する。
        MigrateLengthValueRanges([_current]);
        SetTabHeader(_fieldsTab, $"項目（{_current.Fields.Count}）");
        var header = new Grid { ColumnDefinitions = FieldColumns(), Opacity = 0.75, Margin = new Thickness(0, 0, 0, 2) };
        string[] titles = ["", "", "名前＊", "和名", "英名", "種類", "大きさ", "詳細", "値域", "初期値・固定値", "LE", "識別"];
        for (int i = 0; i < titles.Length; i++)
        {
            var title = new TextBlock { Text = titles[i], Margin = new Thickness(2, 0, 6, 0), IsVisible = i switch { EnglishColumn => _showEnglish, RangeColumn => _showNumericRanges, _ => true } };
            Grid.SetColumn(title, i);
            header.Children.Add(title);
        }
        ToolTip.SetTip(header, "初期値：お試し入力や送信で値を指定しないときに使う値です。LE：数値を下位バイトから送ります。"
            + "識別：通信マップがメッセージの種類を判定する固定値です。");
        _fieldRows.Children.Add(header);
        _binding = true;
        try
        {
            var units = Units();
            for (int i = 0; i < units.Count; i++)
            {
                // 条件付きの項目は、分岐ブロックの枠の中にまとめる。
                if (!string.IsNullOrEmpty(units[i][0].WhenField))
                {
                    _fieldRows.Children.Add(BranchBlock(units, i));
                    continue;
                }
                _fieldRows.Children.Add(CreateFieldRow(units[i][0], inBranch: false));
            }
            foreach (var row in _rows)
            {
                BindRow(row);
            }
        }
        finally
        {
            _binding = false;
        }
        ShowTableSelection();
        SyncDetailAfterRebuild();
    }

    /// @brief 「kind が 1 の場合」のように、選択項目の値ごとに送る項目を枠で囲んで表示する。
    private Control BranchBlock(List<List<MessageField>> units, int unit)
    {
        var items = units[unit];
        var head = items[0];
        var value = new TextBox { Text = head.WhenEquals ?? "", Width = 100 };
        AutomationProperties.SetName(value, $"分岐 {head.WhenField} の値");
        ToolTip.SetTip(value, "この値のときだけ、枠の中の項目を送受信します。10進か 0x 付きの16進で入力します。");
        Required(value);
        value.TextChanged += (_, _) => _ = OnDefinitionEdited(() =>
        {
            foreach (var field in items)
            {
                field.WhenEquals = value.Text?.Trim() ?? "";
            }
        });
        var add = new Button { Content = "＋この場合の項目", Padding = new Thickness(8, 2) };
        add.Click += (_, _) => InsertField(items[^1], head);
        void Release() => ReleaseBranch(items);
        void Remove() => RemoveBranch(items);
        MenuFlyout Menu() => RowMenu(
            ("上へ移動", () => MoveUnit(Units(), Units().FindIndex(entry => entry.Contains(head)), -1)),
            ("下へ移動", () => MoveUnit(Units(), Units().FindIndex(entry => entry.Contains(head)), 1)),
            ("分岐を解除（常に送る項目に戻す）", Release),
            (null, null),
            ("分岐ごと削除", Remove));
        var more = MoreButton($"分岐 {head.WhenField}={head.WhenEquals} の操作", Menu());
        AutomationProperties.SetName(add, $"分岐 {head.WhenField}={head.WhenEquals} に項目を追加");
        var title = new WrapPanel
        {
            Children =
            {
                new TextBlock { Text = $"▼ 「{head.WhenField}」が", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 6, 0) },
                value,
                new TextBlock { Text = "の場合に送る項目", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 12, 0) },
            }
        };
        var selector = _current?.Fields.FirstOrDefault(field => field.Name == head.WhenField);
        if (NewEnumValuePicker(selector?.EnumType, value) is { } enumPicker)
        {
            title.Children.Add(enumPicker);
        }
        foreach (var button in new Control[] { add, more })
        {
            button.Margin = new Thickness(0, 0, 4, 0);
            title.Children.Add(button);
        }
        title.ContextFlyout = Menu();
        var body = new StackPanel { Spacing = 4, Children = { title } };
        foreach (var field in items)
        {
            body.Children.Add(CreateFieldRow(field, inBranch: true));
        }
        return new Border
        {
            BorderBrush = BranchBrush, BorderThickness = new Thickness(3, 1, 1, 1), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(0, 4, 4, 6), Child = body
        };
    }

    /// @brief 分岐を解除し、中の項目を常に送る項目に戻す。
    private void ReleaseBranch(IReadOnlyList<MessageField> items)
    {
        foreach (var field in items)
        {
            field.WhenField = null;
            field.WhenEquals = null;
        }
        RebuildFields();
        MarkChanged();
    }

    /// @brief 分岐と、その中の項目をまとめて削除する。
    private void RemoveBranch(IReadOnlyList<MessageField> items)
    {
        // 選択がないときは削除する対象がない。
        if (_current is null)
        {
            return;
        }
        _current.Fields.RemoveAll(items.Contains);
        RebuildFields();
        RebuildRules();
        MarkChanged();
    }

    /// @brief 項目 1 件分の入力欄を作り、編集を定義へ反映するようにつなぐ。値の流し込み（BindRow）と配置は呼び出し側で行う。
    private FieldRow NewFieldRow(MessageField field, bool detail)
    {
        var row = new FieldRow(field, detail, DesktopAppearance.TextScale());
        AutomationProperties.SetName(row.Name, "項目名");
        AutomationProperties.SetName(row.Japanese, "項目の和名");
        AutomationProperties.SetName(row.English, "項目の英名");
        AutomationProperties.SetName(row.Kind, "項目の種類");
        AutomationProperties.SetName(row.Identify, "メッセージの識別に使用する");
        row.Identify.IsCheckedChanged += (_, _) => OnFieldEdited(row, () =>
        {
            if (CanIdentify(field) || field.Identify && row.Identify.IsChecked == false)
            {
                field.Identify = row.Identify.IsChecked == true;
                RefreshIdentification(row);
            }
        });
        AutomationProperties.SetName(row.EnumType, "参照する列挙型");
        AutomationProperties.SetName(row.Settings, $"{field.Name} の詳細設定");
        AutomationProperties.SetName(row.Size, "項目の大きさ");
        AutomationProperties.SetName(row.Default, "項目の初期値");
        AutomationProperties.SetName(row.Count, "繰り返しの回数");
        AutomationProperties.SetName(row.SizeScope, "メッセージサイズに数える範囲");
        AutomationProperties.SetName(row.SizeUnit, "メッセージサイズの単位");
        AutomationProperties.SetName(row.Inner, $"{field.Name} の中の値");
        ToolTip.SetTip(row.Kind, "数値：ビット単位の数値。バイト列：16進のデータ。文字列：UTF-8 の文字。共通型：ヘッダなどの共通型を埋め込みます。繰り返し：同じ形を並べます。\n"
            + "プロトコルID・メッセージID：メッセージを見分ける数値です。ヘッダとして扱い、通信マップの識別条件に使えます。\n"
            + "メッセージサイズ：メッセージの大きさを表す数値です。送信時に自動で入ります。");
        ToolTip.SetTip(row.Little, "数値を下位バイトから送ります（リトルエンディアン）。");
        ToolTip.SetTip(row.Default, "お試し入力や送信で値を指定しないときの値。数値は10進か 0x 付き16進、バイト列は16進、文字列はそのまま入力します。");
        ToolTip.SetTip(row.Count, $"固定回数は最大 {FormatSchema.MaxFixedRepeat:N0}、数値項目から指定する場合の最大回数は {FormatSchema.MaxRepeat:N0} です。");
        ToolTip.SetTip(row.Auto, "メッセージサイズは、送信時に実際の大きさから自動で入ります。受信したときは、実際の大きさと合うかを確かめます。");
        string sizeTip = "メッセージサイズに数える範囲と単位です。「ヘッダを含む全体」は先頭から末尾までを数えます。"
            + "もう一方は、ヘッダ（この項目を含む共通型。共通型に入れていなければこの項目まで）を除いた後ろだけを数えます。\n"
            + "単位は、数えたバイト数を何バイトずつで数えて入れるかです（2 バイト単位ならワード数）。割り切れないときは送信時に知らせるので、予備の項目でそろえてください。";
        ToolTip.SetTip(row.SizeScope, sizeTip);
        ToolTip.SetTip(row.SizeUnit, sizeTip);
        ToolTip.SetTip(row.Inner, "埋め込んだ共通型の中の項目を開きます。メッセージIDのように、形は共通でも値がメッセージごとに違う項目の値を、ここで決められます。");
        Required(row.Name);
        Required(row.Size);
        Required(row.Count);

        Required(row.Terminator);
        Required(row.AlignmentCount);
        AutomationProperties.SetName(row.MinByteCount, "数値の最小値");
        AutomationProperties.SetName(row.MaxByteCount, "数値の最大値");
        AutomationProperties.SetName(row.Terminator, "終端記号（16進）");
        AutomationProperties.SetName(row.Alignment, "自動予備の境界");
        AutomationProperties.SetName(row.AlignmentCount, "自動予備の指定バイト数");
        ToolTip.SetTip(row.MinByteCount, "10進または 0x 付き16進。長さに使う項目では両端を指定します。");
        ToolTip.SetTip(row.MaxByteCount, "10進または 0x 付き16進。長さに使う項目の値域は、参照するデータ本体のバイト数を制限します。");
        ToolTip.SetTip(row.Terminator, "終端を16進バイト列で入力します。例：ヌル文字は 00、改行は 0D0A。");
        ToolTip.SetTip(row.Alignment, "メッセージ先頭を基準に、次の指定バイト境界まで0ビットを入れます。すでにそろっていれば何も入りません。");
        Required(row.Structure);

        row.Name.GotFocus += (_, _) => row.NameBeforeEdit = field.Name;
        row.Name.TextChanged += (_, _) => OnFieldEdited(row, () => field.Name = row.Name.Text?.Trim() ?? "");
        row.Name.LostFocus += (_, _) => CommitFieldName(row);
        row.Japanese.TextChanged += (_, _) => OnFieldEdited(row, () =>
            field.Names = ProtocolNames.Create(row.Japanese.Text, field.Names?.English, field.Names?.Code, field.Names?.Description));
        row.English.TextChanged += (_, _) => OnFieldEdited(row, () =>
            field.Names = ProtocolNames.Create(field.Names?.Japanese, row.English.Text, field.Names?.Code, field.Names?.Description));
        row.Japanese.LostFocus += (_, _) => _ = AutoTranslate();
        row.English.LostFocus += (_, _) => _ = AutoTranslate();
        row.Kind.SelectionChanged += (_, _) => ChangeKind(row);
        row.EnumType.SelectionChanged += (_, _) => OnFieldEdited(row, () =>
        {
            if (row.EnumType.SelectedItem is Choice option)
            {
                field.EnumType = option.Value;
            }
        });
        row.Size.TextChanged += (_, _) => OnFieldEdited(row, () => ApplySize(row));
        row.Default.TextChanged += (_, _) => OnFieldEdited(row, () =>
        {
            string text = row.Default.Text ?? "";
            // バイト列は区切りの空白を除いて持つ。空欄は「初期値なし」。
            text = field.Kind == "Hex" ? string.Concat(text.Where(c => !char.IsWhiteSpace(c))) : field.Kind == "UInt" ? text.Trim() : text;
            field.Default = text.Length == 0 ? null : text;
            PaintIdentificationInput(row);
        });
        WireLengthEditor(row);
        row.Structure.SelectionChanged += (_, _) => OnFieldEdited(row, () =>
        {
            field.Structure = (row.Structure.SelectedItem as Choice)?.Value;
            // 別の共通型に変えたときは、そこにない項目の値を残さない。
            MessageFieldLinks.PruneValues(field, DefinitionMap());
            RefreshInner(row);
        });
        row.Element.SelectionChanged += (_, _) => OnFieldEdited(row, () =>
        {
            field.Structure = (row.Element.SelectedItem as Choice)?.Value;
            // 共通型を並べるときは、幅と並びを共通型の項目で決める。
            if (field.Structure is null) field.Ranges = null;
            else MessageFieldLinks.PruneValues(field, DefinitionMap());
            RefreshInner(row);
            if (field.Structure is not null)
            {
                field.Bits = 8;
                field.LittleEndian = false;
            }
            UpdateRowVisibility(row);
        });
        row.CountMode.SelectionChanged += (_, _) => OnFieldEdited(row, () =>
        {
            string? from = (row.CountMode.SelectedItem as Choice)?.Value;
            int count = Math.Max(1, Math.Max(field.Count, field.MaxCount));
            field.CountFrom = from;
            // 回数を数値項目で決めるときは、入力欄を最大回数として使う。
            field.Count = from is null ? count : 0;
            field.MaxCount = from is null ? 0 : count;
            UpdateRowVisibility(row);
        });
        row.Count.TextChanged += (_, _) => OnFieldEdited(row, () =>
        {
            int value = int.TryParse(row.Count.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
            // 固定回数か最大回数のどちらかに入れる。範囲外は検証で知らせる。
            if (field.CountFrom is null)
            {
                field.Count = value;
            }
            else
            {
                field.MaxCount = value;
            }
        });
        row.SizeScope.SelectionChanged += (_, _) => OnFieldEdited(row, () =>
        {
            // メッセージサイズの項目だけが、数える範囲を持つ。
            if (field.Role == "Size" && row.SizeScope.SelectedItem is Choice scope)
            {
                field.SizeBody = scope.Value == "body";
            }
        });
        row.SizeUnit.SelectionChanged += (_, _) => OnFieldEdited(row, () =>
        {
            // バイト単位は既定（0）として持ち、2・4 バイト単位だけを値で持つ。
            if (field.Role == "Size" && row.SizeUnit.SelectedItem is Choice unit)
            {
                field.SizeUnit = unit.Value switch { "2" => 2, "4" => 4, _ => 0 };
            }
        });
        row.Little.IsCheckedChanged += (_, _) => OnFieldEdited(row, () =>
        {
            field.LittleEndian = row.Little.IsChecked == true;
        });
        row.Inner.Click += (_, _) =>
        {
            _innerOpen[InnerKey(field)] = !IsInnerOpen(row);
            RefreshInner(row);
        };
        return row;
    }

    /// @brief 表の 1 行を作る。左端の色は、図の同じ項目のブロックと同じ色にする。
    private Control CreateFieldRow(MessageField field, bool inBranch)
    {
        var row = NewFieldRow(field, detail: false);
        // 数値の項目だけを分岐の選択項目にできる（分岐の中の項目は入れ子にしない。自動で入るメッセージサイズも使えない）。
        bool canBranch = !inBranch && field.Kind == "UInt" && field.Role != "Size";
        // 共通型を埋め込む・並べる項目からは、その共通型の定義へ移れるようにする。
        bool usesStructure = field.Kind is "Struct" or "Repeat";
        MenuFlyout Menu() => RowMenu(
            ("上へ移動", () => MoveField(field, -1)),
            ("下へ移動", () => MoveField(field, 1)),
            ("この下に項目を挿入", () => InsertField(field, inBranch ? field : null)),
            (canBranch ? "この値で分岐する（値ごとに送る項目を変える）" : null, canBranch ? () => AddBranch(field) : null),
            (usesStructure ? "参照している共通型を開く" : null, usesStructure ? () => OpenStructure(field) : null),
            (usesStructure ? "参照している共通型を別ウィンドウで開く" : null, usesStructure ? () => OpenStructure(field, detached: true) : null),
            (usesStructure ? "参照している共通型を右側に並べる" : null, usesStructure ? () => OpenStructureBeside(field) : null),
            (usesStructure ? "この項目専用の共通型に複製" : null, usesStructure ? () => ForkReferencedStructure(field) : null),
            ("図で見る", () => ShowInDiagram(field)),
            (null, null),
            ("項目を削除", () => RemoveField(field)));
        var actions = MoreButton($"{field.Name} の操作", Menu());
        int index = Math.Max(0, _current!.Fields.IndexOf(field));
        var chip = new Border { Width = 6, CornerRadius = new CornerRadius(2), Background = FieldColors[index % FieldColors.Length], VerticalAlignment = VerticalAlignment.Stretch };
        ToolTip.SetTip(chip, "「図で編集」の同じ項目のブロックと同じ色です。");
        var grid = new Grid { ColumnDefinitions = FieldColumns() };
        row.English.IsVisible = _showEnglish;
        double scale = DesktopAppearance.TextScale();
        var left = new Grid { ColumnDefinitions = new ColumnDefinitions($"{(int)Math.Round(23 * scale)},*"), ColumnSpacing = 2 };
        Place(left, row.Inner, 0, 0);
        Place(left, actions, 0, 1);
        Control[] cells = [left, chip, row.Name, row.Japanese, row.English, row.Kind, row.SizePanel, row.Settings,
            row.RangeCell, row.DefaultCell, row.Little, row.IdentifyCell];
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i].Margin = new Thickness(0, 0, i == 1 ? 4 : 6, 0);
            // 色の帯以外は、同じ1行の中央にそろえる。
            if (i != 1)
            {
                cells[i].VerticalAlignment = VerticalAlignment.Center;
            }
            Grid.SetColumn(cells[i], i);
            grid.Children.Add(cells[i]);
        }
        var frame = new Border
        {
            Background = Brushes.Transparent, BorderBrush = RowLineBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 3, 0, 4),
            ContextFlyout = Menu(), Child = new StackPanel { Children = { grid, row.InnerHost } }
        };
        // 行のどこかを押すか、入力欄に入ったら、その項目を選ぶ（つながっている項目を色で示す）。
        frame.AddHandler(GotFocusEvent, (_, _) => SelectFromTable(field));
        frame.AddHandler(PointerPressedEvent, (_, _) => SelectFromTable(field), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        row.Frame = frame;
        _rows.Add(row);
        return frame;
    }

    /// @brief 項目が参照している共通型の定義を開く。参照先がないときは理由を表示する。
    private void OpenStructure(MessageField field, bool detached = false)
    {
        // 数値を並べる繰り返しや、参照先を選んでいない項目には開く先がない。
        if (ReferencedStructure(field) is not { } structure)
        {
            SetStatus("この項目は共通型を参照していません。");
            return;
        }
        // 別ウィンドウには一覧がないため、共通型も別のウィンドウに開く。
        if (detached || _owner is not null)
        {
            OpenDetached(structure);
            return;
        }
        bool diagram = InDiagram;
        SelectDefinition(structure.Name);
        _tabs.SelectedItem = diagram ? _diagramTab : _fieldsTab;
    }

    private void OnFieldEdited(FieldRow row, Action apply)
    {
        bool changed = OnDefinitionEdited(() =>
        {
            apply();
            UpdateUnit(row);
        });
        // 表と図の「中身」が同じ項目を出しているときは、もう一方の入力欄も合わせる。
        if (changed)
        {
            SyncPeer(row);
        }
    }

    /// @brief 定義を書き換え、内容が実際に変わったときだけ未保存にする。
    /// @return 内容が変わったとき true。
    private bool OnDefinitionEdited(Action apply)
    {
        // 値を流し込んでいる間の通知や、選択がないときは、利用者の編集として扱わない。
        if (_binding || _current is null)
        {
            return false;
        }
        string before = Fingerprint(_current);
        apply();
        // 入力欄の通知は遅れて届くことがあるため、内容が変わらなければ未保存にしない。
        if (Fingerprint(_current) == before)
        {
            return false;
        }
        MarkChanged();
        return true;
    }

    private static string Fingerprint(MessageFormat format) =>
        System.Text.Json.JsonSerializer.Serialize(format, ScenarioJsonContext.Default.MessageFormat);

    private static bool HasVariableBytes(MessageField field) =>
        field.LengthFrom is not null || field.TerminatorHex is not null;

    private static string DefaultNumericMaximum(MessageField source) =>
        ((BigInteger.One << Math.Clamp(source.Bits, 1, MessageCodec.MaxIntegerBits)) - 1).ToString(CultureInfo.InvariantCulture);

    private bool IsLengthSource(MessageField field) => field.Kind == "UInt" &&
        _current?.Fields.Any(item => item.LengthFrom == field.Name) == true;

    /// @brief 旧定義の可変部にあった最小・最大を、先行する長さ項目へ移す。
    private static void MigrateLengthValueRanges(IEnumerable<MessageFormat> definitions)
    {
        foreach (var format in definitions)
        {
            var prior = new Dictionary<string, MessageField>(StringComparer.Ordinal);
            foreach (var field in format.Fields)
            {
                if (field.LengthFrom is { } reference && prior.TryGetValue(reference, out var source) &&
                    (!format.IsStructure || field.MinBytes.HasValue || field.MaxBytes.HasValue))
                {
                    source.MinValue ??= (field.MinBytes ?? 0).ToString(CultureInfo.InvariantCulture);
                    source.MaxValue ??= field.MaxBytes?.ToString(CultureInfo.InvariantCulture) ?? DefaultNumericMaximum(source);
                    field.MinBytes = field.MaxBytes = null;
                }
                if (field.Kind == "UInt" && !string.IsNullOrEmpty(field.Name))
                {
                    prior.TryAdd(field.Name, field);
                }
            }
        }
    }

    private static long ReadByteBound(TextBox box) =>
        long.TryParse(box.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : -1;

    /// @brief 固定長・長さ参照・終端、範囲と自動予備の編集をモデルにつなぐ。
    private void WireLengthEditor(FieldRow row)
    {
        var field = row.Field;
        row.Length.SelectionChanged += (_, _) => OnFieldEdited(row, () => ChangeLengthMode(row));
        row.MinByteCount.TextChanged += (_, _) => OnFieldEdited(row, () =>
        {
            UpdateNumericEndpoint(row, minimum: true);
        });
        row.MaxByteCount.TextChanged += (_, _) => OnFieldEdited(row, () =>
        {
            UpdateNumericEndpoint(row, minimum: false);
        });
        row.Terminator.TextChanged += (_, _) => OnFieldEdited(row, () =>
        {
            if (field.TerminatorHex is not null)
            {
                field.TerminatorHex = string.Concat((row.Terminator.Text ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
            }
        });
        row.Alignment.SelectionChanged += (_, _) => OnFieldEdited(row, () => ChangeAlignment(row));
        row.AlignmentCount.TextChanged += (_, _) => OnFieldEdited(row, () =>
        {
            if (field.Kind == "Padding" && row.Alignment.SelectedItem is Choice { Value: null })
            {
                long value = ReadByteBound(row.AlignmentCount);
                field.AlignmentBytes = value is > 0 and <= int.MaxValue ? (int)value : 0;
            }
        });
    }

    private void UpdateNumericEndpoint(FieldRow row, bool minimum)
    {
        if (row.Field.Kind != "UInt") return;
        var box = minimum ? row.MinByteCount : row.MaxByteCount;
        string value = box.Text?.Trim() ?? "";
        // 長さ欄を空にした場合は未入力エラーとし、通常の数値では型の端まで許容する。
        string? bound = value.Length == 0 && (_current?.IsStructure == true || !IsLengthSource(row.Field)) ? null : value;
        if (minimum)
        {
            row.Field.MinValue = bound;
        }
        else
        {
            row.Field.MaxValue = bound;
        }
        UpdateNumericRangeAppearance(row);
    }

    private void ChangeAlignment(FieldRow row)
    {
        // 表示対象が予備でない場合や選択肢を更新している間は、モデルを書き換えない。
        if (row.Field.Kind != "Padding" || row.Alignment.SelectedItem is not Choice alignment)
        {
            return;
        }
        row.Field.AlignmentBytes = alignment.Value is null ? 8 : int.Parse(alignment.Value, CultureInfo.InvariantCulture);
        row.AlignmentCount.IsVisible = alignment.Value is null;
        row.AlignmentCount.Text = row.Field.AlignmentBytes.Value.ToString(CultureInfo.InvariantCulture);
    }

    private void ChangeLengthMode(FieldRow row)
    {
        // 値を入れ替える途中の通知は無視する。
        if (row.Length.SelectedItem is not Choice choice)
        {
            return;
        }

        var field = row.Field;
        string? previous = field.LengthFrom;
        bool terminated = choice.Value == TerminatedLength;
        field.LengthFrom = terminated ? null : choice.Value;
        field.TerminatorHex = terminated ? field.TerminatorHex ?? "00" : null;
        if (HasVariableBytes(field))
        {
            field.Bytes = 0;
            field.MinBytes = terminated ? 0 : null;
            field.MaxBytes = terminated ? Format.MaxMessageBytes : null;
            if (field.LengthFrom is not null && _current is { IsStructure: false } &&
                _current.Fields.FirstOrDefault(item => item.Name == field.LengthFrom) is { } source)
            {
                source.MinValue ??= "0";
                source.MaxValue ??= DefaultNumericMaximum(source);
            }
        }
        else
        {
            field.MinBytes = field.MaxBytes = null;
            field.Bytes = Math.Max(4, field.Bytes);
        }
        UpdateRowVisibility(row);
        foreach (var candidate in _rows.Where(item => item.Field.Name == previous || item.Field.Name == field.LengthFrom))
        {
            BindRow(candidate);
        }
        if (_detailRow is { } detail && (detail.Field.Name == previous || detail.Field.Name == field.LengthFrom))
        {
            BindRow(detail);
        }
    }

    private static void ApplySize(FieldRow row)
    {
        var field = row.Field;
        // 数字として読めない大きさは 0 にし、検証で利用者に知らせる。
        int value = int.TryParse(row.Size.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
        // 数値（数値の繰り返しを含む）はビット数、固定長のバイト列・文字列はバイト数として使う。
        if (field.Kind == "UInt" || (field.Kind == "Repeat" && field.Structure is null))
        {
            field.Bits = value;
        }
        else if (field.Kind is "Hex" or "Text" && !HasVariableBytes(field))
        {
            field.Bytes = value;
        }
    }

    /// @brief 大きさの単位と、その大きさで表せる値の範囲を、1 行に収まる長さで示す。
    internal static string RangeText(MessageField field)
    {
        bool number = field.Kind == "UInt" || (field.Kind == "Repeat" && string.IsNullOrEmpty(field.Structure));
        // 数値はビット数から最大値を求める。32 ビットを超える幅は桁が多いため、べき乗で示す。
        if (number)
        {
            return field.Bits switch
            {
                < 1 or > MessageCodec.MaxIntegerBits => "ビット（1～" + MessageCodec.MaxIntegerBits.ToString(CultureInfo.InvariantCulture) + "）",
                <= 32 => $"ビット（0～{((BigInteger.One << field.Bits) - 1).ToString("N0", CultureInfo.InvariantCulture)}）",
                _ => $"ビット（0～2^{field.Bits}−1）"
            };
        }
        return field.Kind switch
        {
            "Hex" => $"バイト（16進 {field.Bytes * 2} 桁）",
            "Text" => "バイト（UTF-8）",
            _ => ""
        };
    }

    /// @brief 大きさの欄に収まらない詳しい説明（値の範囲の全桁、入る文字数）。なければ null。
    internal static string? RangeTip(MessageField field)
    {
        bool number = field.Kind == "UInt" || (field.Kind == "Repeat" && string.IsNullOrEmpty(field.Structure));
        // 33～64 ビットの数値は、欄ではべき乗で示しているため、ここで全桁を示す。
        if (number)
        {
            return field.Bits is > 32 and <= 64
                ? $"0～{((BigInteger.One << field.Bits) - 1).ToString("N0", CultureInfo.InvariantCulture)}"
                : null;
        }
        return field.Kind == "Text" ? $"UTF-8 で {field.Bytes} バイトまで（英数字 {field.Bytes} 文字・全角 約 {field.Bytes / 3} 文字）" : null;
    }

    private void UpdateUnit(FieldRow row)
    {
        row.Unit.Text = RangeText(row.Field);
        ToolTip.SetTip(row.Unit, RangeTip(row.Field));
        row.CountUnit.Text = row.Field.CountFrom is null ? "回" : "回まで";
        // 図の「中身」では、種類と位置の説明も合わせる。
        if (row.Info is not null)
        {
            row.Info.Text = DetailInfo(row.Field);
        }
    }

    /// @brief 種類の選択肢の値。役割のある数値は「UInt:役割」。
    private static string KindKey(MessageField field) => string.IsNullOrEmpty(field.Role) ? field.Kind ?? "" : field.Kind + ":" + field.Role;

    /// @brief 種類を変えたときは、その種類で使わない値を既定に戻してから行を作り直す。
    private void ChangeKind(FieldRow row)
    {
        // 値を流し込んでいる間の通知は、利用者の編集として扱わない。
        if (_binding || row.Kind.SelectedItem is not Choice { Value: { } key })
        {
            return;
        }
        var field = row.Field;
        // 同じ種類を選び直したときは、何も変えない。
        if (key == KindKey(field))
        {
            return;
        }
        string previous = field.Kind;
        int split = key.IndexOf(':');
        string kind = split < 0 ? key : key[..split];
        string? role = split < 0 ? null : key[(split + 1)..];
        field.Kind = kind;
        field.Role = role;
        field.Bits = kind is "UInt" or "Repeat" ? Math.Max(field.Bits, 1) : 8;
        field.LengthFrom = kind is "Hex" or "Text" ? field.LengthFrom : null;
        field.TerminatorHex = kind is "Hex" or "Text" ? field.TerminatorHex : null;
        if (kind != "UInt") field.MinValue = field.MaxValue = null;
        if (kind != "UInt" || role == "Size")
        {
            field.EnumType = null;
            field.Identify = false;
        }
        field.MinBytes = HasVariableBytes(field) ? field.MinBytes : null;
        field.MaxBytes = HasVariableBytes(field) ? field.MaxBytes : null;
        field.AlignmentBytes = kind == "Padding" ? 1 : null;
        field.Bytes = kind is "Hex" or "Text" && !HasVariableBytes(field) ? (field.Bytes > 0 ? field.Bytes : 4) : 0;
        field.LittleEndian = kind is "UInt" or "Repeat" && field.LittleEndian;
        field.Structure = kind == "Struct"
            ? field.Structure ?? _definitions.FirstOrDefault(item => item.IsStructure && !item.IsEnum && !ReferenceEquals(item, _current))?.Name
            : null;
        field.Count = kind == "Repeat" ? 1 : 0;
        field.CountFrom = null;
        field.MaxCount = 0;
        // 数え方はメッセージサイズだけ、メッセージごとの値は共通型の埋め込みだけが持つ。
        field.SizeBody = role == "Size" && field.SizeBody;
        field.SizeUnit = role == "Size" ? field.SizeUnit : 0;
        field.Values = kind == "Struct" ? field.Values : null;
        if (kind is not ("Struct" or "Repeat") || string.IsNullOrEmpty(field.Structure)) field.Ranges = null;
        // 種類が変われば初期値の意味も変わるため、引き継がない。メッセージサイズは自動で入るため、初期値を持たない。
        if (previous != kind || role == "Size")
        {
            field.Default = null;
        }
        RebuildFields();
        RebuildRules();
        MarkChanged();
    }

    /// @brief 項目名を確定し、同じ定義内の長さ参照・条件・回数、識別条件の項目名を追従させる。
    private void CommitFieldName(FieldRow row)
    {
        string previous = row.NameBeforeEdit;
        string next = row.Field.Name;
        row.NameBeforeEdit = next;
        // 変わっていない、または選択がないときは追従させるものがない。
        if (previous == next || previous.Length == 0 || _current is null)
        {
            return;
        }
        FollowFieldRename(previous, next);
        // 分岐の見出しにも項目名が出るため、行を作り直す。
        RebuildFields();
        RebuildRules();
        Revalidate();
        ShowPreview();
        RefreshDiagram();
        SyncUndo();
    }

    /// @brief 項目名を変えたあと、同じ定義内の長さ参照・条件・回数と、識別条件の項目名を新しい名前に合わせる。
    private void FollowFieldRename(string previous, string next)
    {
        // 選択がないときは追従させるものがない。
        if (_current is null)
        {
            return;
        }
        foreach (var field in _current.Fields)
        {
            // 長さ参照・条件・回数は、同じ定義の中の項目名で書かれている。
            if (field.LengthFrom == previous)
            {
                field.LengthFrom = next;
            }
            if (field.WhenField == previous)
            {
                field.WhenField = next;
            }
            if (field.CountFrom == previous)
            {
                field.CountFrom = next;
            }
        }
        // 共通型の項目名は、埋め込み先で決めた値と、埋め込み先のメッセージの識別条件にも使われている。
        if (_current.IsStructure)
        {
            FollowStructureField(previous, next);
        }
        foreach (var rule in _rules.Where(rule => rule.Message == _current.Name))
        {
            foreach (string key in rule.Fields.Keys.Where(key => key == previous || key.StartsWith(previous + ".", StringComparison.Ordinal)).ToArray())
            {
                rule.Fields[next + key[previous.Length..]] = rule.Fields[key];
                rule.Fields.Remove(key);
            }
        }
    }

    /// @brief 編集中の共通型の項目名が変わった（next が null なら消えた）とき、埋め込み先で決めた値と識別条件の項目名を合わせる。
    private void FollowStructureField(string previous, string? next)
    {
        string structure = _current!.Name;
        MessageFieldLinks.RenameValueKeys(_definitions, structure, previous, next);
        foreach (var rule in _rules)
        {
            foreach (string key in rule.Fields.Keys.ToArray())
            {
                string? renamed = MessageFieldLinks.RenamePath(key, rule.Message, _definitions, structure, previous, next);
                // この項目を通らない条件は、そのままにする。
                if (renamed == key)
                {
                    continue;
                }
                string value = rule.Fields[key];
                rule.Fields.Remove(key);
                // 消えた項目の条件は捨て、名前が変わった項目の条件は新しい名前へ移す。
                if (renamed is not null)
                {
                    rule.Fields[renamed] = value;
                }
            }
        }
    }

    /// @brief 長さ参照・共通型・繰り返し・数える範囲の選択肢を、いまの項目の並びから作り直す。
    private void RefreshChoices(FieldRow row)
    {
        var field = row.Field;
        // 自動で入るメッセージサイズは、長さや回数を決める項目には使えない。
        var prior = _current!.Fields.TakeWhile(item => !ReferenceEquals(item, field)).Where(item => item.Kind == "UInt" && item.Role != "Size" && item.EnumType is null)
            .Select(item => item.Name).ToArray();
        var lengths = new List<Choice> { new(null, "固定長") };
        lengths.AddRange(prior.Select(name => new Choice(name, $"長さ：{name}")));
        lengths.Add(new(TerminatedLength, "終端記号"));
        // 参照先が消えた・並べ替えで後ろに回ったときも、いまの値を見えるように残して検証で知らせる。
        if (field.LengthFrom is { } length && lengths.All(item => item.Value != length))
        {
            lengths.Add(new(length, $"「{length}」（前にありません）"));
        }
        row.Length.ItemsSource = lengths;
        row.Length.SelectedItem = lengths.First(item => item.Value == (field.TerminatorHex is null ? field.LengthFrom : TerminatedLength));
        string? alignment = field.AlignmentBytes is 1 or 2 or 4 ? field.AlignmentBytes.Value.ToString(CultureInfo.InvariantCulture) : null;
        row.Alignment.SelectedItem = AlignmentChoices.First(item => item.Value == alignment);

        var structures = _definitions.Where(item => item.IsStructure && !item.IsEnum && !ReferenceEquals(item, _current)).Select(item => new Choice(item.Name, DisplayName(item))).ToList();
        // 参照先の共通型が見つからないときも、値を残して検証で知らせる。
        if (field.Structure is { } structure && structures.All(item => item.Value != structure))
        {
            structures.Add(new(structure, $"{structure}（見つかりません）"));
        }
        var enumerations = new List<Choice> { new(null, "使わない") };
        enumerations.AddRange(_definitions.Where(item => item.IsEnum).Select(item => new Choice(item.Name, DisplayName(item))));
        if (field.EnumType is { } enumName && enumerations.All(item => item.Value != enumName))
        {
            enumerations.Add(new(enumName, $"{enumName}（見つかりません）"));
        }
        row.EnumType.ItemsSource = enumerations;
        row.EnumType.SelectedItem = enumerations.First(item => item.Value == field.EnumType);
        row.Structure.ItemsSource = structures;
        row.Structure.SelectedItem = structures.FirstOrDefault(item => item.Value == field.Structure);
        row.Structure.PlaceholderText = structures.Count == 0 ? "先に「＋共通型」で作成" : "埋め込む共通型";

        var elements = new List<Choice> { new(null, "数値") };
        elements.AddRange(structures);
        row.Element.ItemsSource = elements;
        row.Element.SelectedItem = elements.FirstOrDefault(item => item.Value == field.Structure) ?? elements[0];

        var modes = new List<Choice> { new(null, "固定回数") };
        modes.AddRange(prior.Select(name => new Choice(name, $"「{name}」の値")));
        // 回数の項目が消えたときも、値を残して検証で知らせる。
        if (field.CountFrom is { } from && modes.All(item => item.Value != from))
        {
            modes.Add(new(from, $"「{from}」（前にありません）"));
        }
        row.CountMode.ItemsSource = modes;
        row.CountMode.SelectedItem = modes.First(item => item.Value == field.CountFrom);

        // ヘッダを除くときに数え始める場所は、共通型の中か、メッセージに直接置いたかで変わる。
        Choice[] scopes = [new("all", "ヘッダを含む全体"), new("body", _current.IsStructure ? "この共通型より後ろ" : "この項目より後ろ")];
        row.SizeScope.ItemsSource = scopes;
        row.SizeScope.SelectedItem = scopes[field.SizeBody ? 1 : 0];
        row.SizeUnit.SelectedItem = SizeUnits.First(item => item.Value == (field.SizeUnit is 2 or 4 ? field.SizeUnit : 1).ToString(CultureInfo.InvariantCulture));
        UpdateRowVisibility(row);
    }

    /// @brief 種類に応じて、使う入力欄だけを表示する。
    private void UpdateRowVisibility(FieldRow row)
    {
        var field = row.Field;
        bool repeat = field.Kind == "Repeat";
        bool integer = field.Kind == "UInt" || (repeat && field.Structure is null);
        bool bytes = field.Kind is "Hex" or "Text";
        bool size = field.Role == "Size";
        bool padding = field.Kind == "Padding";
        bool variable = bytes && HasVariableBytes(field);
        row.ElementLabel.IsVisible = row.Detail && repeat;
        row.Element.IsVisible = repeat;
        row.Length.IsVisible = bytes;
        row.Size.IsVisible = integer || (bytes && !variable);
        row.SizeLine.IsVisible = !padding;
        row.Unit.IsVisible = row.Size.IsVisible;
        row.Size.Text = (integer ? field.Bits : field.Bytes).ToString(CultureInfo.InvariantCulture);
        row.Structure.IsVisible = field.Kind == "Struct";
        row.CountLine.IsVisible = repeat;
        row.ScopeLine.IsVisible = size;
        row.MaxByteLine.IsVisible = row.Detail && field.Kind == "UInt";
        row.RangeCell.IsVisible = !row.Detail && _showNumericRanges && field.Kind == "UInt";
        row.MinByteCount.IsVisible = row.MaxByteCount.IsVisible = field.Kind == "UInt" && (row.Detail || _showNumericRanges);
        row.TerminatorLine.IsVisible = bytes && field.TerminatorHex is not null;
        row.Terminator.Text = field.TerminatorHex ?? "";
        row.AlignmentLine.IsVisible = padding;
        row.EnumLine.IsVisible = field.Kind == "UInt" && !size && (field.EnumType is not null || _definitions.Any(item => item.IsEnum));
        row.Settings.IsVisible = !row.Detail && (repeat || size || row.TerminatorLine.IsVisible || padding || row.EnumLine.IsVisible);
        row.Settings.Content = padding ? "境界…" : repeat ? "回数…" : size ? "範囲…" : row.EnumLine.IsVisible ? "列挙型…" : "終端…";
        row.AlignmentCount.IsVisible = padding && row.Alignment.SelectedItem is Choice { Value: null };
        row.AlignmentCount.Text = field.AlignmentBytes?.ToString(CultureInfo.InvariantCulture) ?? "";
        SetText(row.MinByteCount, field.MinValue ?? "");
        SetText(row.MaxByteCount, field.MaxValue ?? "");
        UpdateNumericRangeAppearance(row);
        RefreshIdentification(row);
        row.Count.Text = Math.Max(field.Count, field.MaxCount).ToString(CultureInfo.InvariantCulture);
        // メッセージサイズは自動で入るため初期値を出さず、共通型は中の項目ごとの値を開くボタンを出す。
        row.Default.IsVisible = field.Kind is "UInt" or "Hex" or "Text" && !size;
        row.Auto.IsVisible = size || padding;
        row.Inner.IsVisible = HasInnerFields(field) && !row.Detail;
        row.Default.PlaceholderText = field.Identify ? "固定値（必須）" :
            field.Kind switch { "UInt" => "0", "Hex" => "00 で埋める", _ => "空白で埋める" };
        row.Little.IsVisible = integer;
        // 図の「中身」では、初期値を持たない種類のときに見出しも隠す。
        if (row.DefaultLabel is { } label)
        {
            label.IsVisible = row.Default.IsVisible || row.Auto.IsVisible;
        }
        UpdateUnit(row);
    }

    private void UpdateNumericRangeAppearance(FieldRow row)
    {
        bool required = _current?.IsStructure != true && IsLengthSource(row.Field);
        row.MinByteCount.PlaceholderText = required ? "最小（必須）" : _current?.IsStructure == true ? "最小（未指定可）" : "最小 0";
        row.MaxByteCount.PlaceholderText = required ? "最大（必須）" : _current?.IsStructure == true ? "最大（未指定可）" : "最大 " + DefaultNumericMaximum(row.Field);
        row.MinByteCount.Background = required && string.IsNullOrWhiteSpace(row.MinByteCount.Text) ? MissingBrush : null;
        row.MaxByteCount.Background = required && string.IsNullOrWhiteSpace(row.MaxByteCount.Text) ? MissingBrush : null;
    }

    private void AddRule()
    {
        // 共通型には識別条件を付けられない。
        if (_current is null || _current.IsStructure)
        {
            return;
        }
        var rule = new RuleDraft { Message = _current.Name };
        try
        {
            // プロトコルID・メッセージIDの値が決まっていれば、その値を識別条件の初期値にする。
            foreach (var leaf in new FormatSchema(_definitions).Expand(_current).Format.Fields
                .Where(leaf => leaf.Role is "ProtocolId" or "MessageId" && !string.IsNullOrEmpty(leaf.Default)))
            {
                rule.Fields[leaf.Name] = leaf.Default;
            }
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or FormatException or OverflowException)
        {
            // 項目に誤りがある間は、値を引き継がずに空の条件を追加する。誤りは画面下に表示している。
        }
        _rules.Add(rule);
        RebuildRules();
        MarkChanged();
    }

    /// @brief 選んだメッセージの識別条件を、ヘッダの数値項目ごとの入力欄つきで並べる。
    private void RebuildRules()
    {
        _ruleRows.Children.Clear();
        ShowRulesTab();
        // 共通型や選択なしのときは識別条件を出さない。
        if (_current is not { IsStructure: false })
        {
            return;
        }
        string[] headers = [];
        try
        {
            headers = new FormatSchema(_definitions).Expand(_current).Format.Fields
                .Where(field => field.IsHeader && field.Kind == "UInt").Select(field => field.Name).ToArray();
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or FormatException or OverflowException)
        {
            // 項目に誤りがある間は、ヘッダの値を入力欄に出せない。誤りは画面下に表示している。
        }
        var mine = _rules.Where(rule => rule.Message == _current.Name).ToArray();
        SetTabHeader(_rulesTab, mine.Length == 0 ? "通信マップでの識別" : $"通信マップでの識別（{mine.Length}）");
        // まだ条件がないときは、何をすればよいかを示す。
        if (mine.Length == 0)
        {
            _ruleRows.Children.Add(Hint("識別条件はまだありません。通信マップでこのメッセージ名を表示するには「＋識別条件を追加」を押してください。"));
        }
        foreach (var rule in mine)
        {
            _ruleRows.Children.Add(RuleRow(rule, headers));
        }
    }

    /// @brief 識別条件のタブは、メッセージを選んでいるときだけ出す。
    private void ShowRulesTab()
    {
        bool visible = _current is { IsStructure: false };
        _rulesTab.IsVisible = false;
        // 共通型に切り替えたときに隠れたタブを選んだままにしない。
        if (!visible && ReferenceEquals(_tabs.SelectedItem, _rulesTab))
        {
            _tabs.SelectedItem = _fieldsTab;
        }
    }

    private Control RuleRow(RuleDraft rule, string[] headers)
    {
        var protocol = new ComboBox { ItemsSource = Protocols, SelectedItem = Protocols.FirstOrDefault(item => item.Value == rule.Protocol), MinWidth = 150 };
        var port = new TextBox { Text = rule.Port, Width = 90, MaxLength = 5, PlaceholderText = "指定なし" };
        var prefix = new TextBox { Text = rule.Prefix, Width = 170, MaxLength = 96, PlaceholderText = "例: 01 02" };
        var remove = new Button { Content = "削除" };
        AutomationProperties.SetName(port, "識別するポート");
        AutomationProperties.SetName(prefix, "先頭の16進データ");
        protocol.SelectionChanged += (_, _) => OnRuleEdited(rule, () => rule.Protocol = (protocol.SelectedItem as Choice)?.Value);
        port.TextChanged += (_, _) => OnRuleEdited(rule, () => rule.Port = port.Text ?? "");
        prefix.TextChanged += (_, _) => OnRuleEdited(rule, () => rule.Prefix = prefix.Text ?? "");
        remove.Click += (_, _) =>
        {
            _rules.Remove(rule);
            RebuildRules();
            MarkChanged();
        };
        var line = new WrapPanel { Orientation = Orientation.Horizontal };
        void Add(Control control)
        {
            control.Margin = new Thickness(0, 2, 8, 2);
            control.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(control);
        }
        Add(protocol);
        Add(new TextBlock { Text = "ポート" });
        Add(port);
        Add(new TextBlock { Text = "先頭バイト" });
        Add(prefix);
        // 名前が変わって見つからなくなったヘッダの値も、消さずに表示して検証で知らせる。
        foreach (string name in headers.Concat(rule.Fields.Keys.Where(key => !headers.Contains(key))).Distinct(StringComparer.Ordinal))
        {
            string label = headers.Contains(name) ? name : name + "（ヘッダにありません）";
            var value = new TextBox { Text = rule.Fields.GetValueOrDefault(name) ?? "", Width = 80, MaxLength = 24, PlaceholderText = "指定なし" };
            AutomationProperties.SetName(value, "ヘッダ " + name + " の値");
            value.TextChanged += (_, _) => OnRuleEdited(rule, () =>
            {
                string text = value.Text?.Trim() ?? "";
                // 空欄は「この項目では識別しない」を表すため、条件から外す。
                if (text.Length == 0)
                {
                    rule.Fields.Remove(name);
                }
                else
                {
                    rule.Fields[name] = text;
                }
            });
            Add(new TextBlock { Text = label + " =" });
            Add(value);
        }
        Add(remove);
        return new Border
        {
            BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 4), Child = line
        };
    }

    private void OnRuleEdited(RuleDraft rule, Action apply)
    {
        // 値を流し込んでいる間の通知は、利用者の編集として扱わない。
        if (_binding)
        {
            return;
        }
        string before = rule.Key;
        apply();
        // 入力欄の通知は遅れて届くことがあるため、条件が変わらなければ未保存にしない。
        if (rule.Key == before)
        {
            return;
        }
        MarkChanged();
    }
}
