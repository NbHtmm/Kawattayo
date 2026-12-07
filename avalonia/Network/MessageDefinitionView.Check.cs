using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 「検査」タブ：設計の指摘（エラー・警告・情報）の一覧と、検査する項目の設定。
/// 判定は MessageDesignCheck が行い、この部品は表示と、指摘から項目・定義へ移る操作だけを受け持つ。
internal sealed partial class MessageDefinitionView
{
    /// @brief 外してある検査の番号（設定の保存先から読む）。指定がなければ、すべての検査を行う。
    internal Func<IReadOnlyCollection<string>> DesignChecksOff { get; init; } = () => [];

    /// @brief 外した検査の番号を保存する。指定がなければ、この画面を閉じるまでだけ覚える。
    internal Action<string[]>? SaveDesignChecksOff { get; init; }

    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#E0444A"));
    private static readonly IBrush WarningBrush = new SolidColorBrush(Color.Parse("#D9822B"));
    private static readonly IBrush InfoBrush = new SolidColorBrush(Color.Parse("#4A90D9"));

    private readonly TabItem _checkTab = Tab("検査");
    private readonly TextBlock _checkSummary = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _checkList = new() { Spacing = 2 };
    private readonly StackPanel _checkOthers = new() { Spacing = 4 };
    private readonly TextBlock _checkOthersTitle = new() { Text = "ほかの定義", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) };
    // 親の画面だけが持つ、外してある検査の番号。初めて使うときに設定から読む。
    private HashSet<string>? _checksOff;
    // 一覧に出した内容。変わっていなければ作り直さない。
    private string _checkKey = "\u0001";
    private IReadOnlyList<DesignFinding> _findings = [];

    /// @brief いま開いている定義への指摘（試験と、保存時の案内に使う）。
    internal IReadOnlyList<DesignFinding> Findings => _findings;

    private Control BuildCheck()
    {
        AutomationProperties.SetAutomationId(_checkTab, "MessageDefinitionCheckTab");
        AutomationProperties.SetAutomationId(_checkSummary, "MessageDefinitionCheckSummary");
        AutomationProperties.SetAutomationId(_checkList, "MessageDefinitionCheckList");
        AutomationProperties.SetAutomationId(_checkOthers, "MessageDefinitionCheckOthers");
        var hint = new TextBlock
        {
            Text = "定義を、コンパイラの警告のように調べます。編集するたびに調べ直します。エラーは保存できない誤り、警告は予備の入れ忘れ・バイト境界のずれなど直したほうがよい点、"
                + "情報は改善の提案です。意図した設計に当てはまらない検査は、「検査する項目…」で外せます。",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.8
        };
        var settings = Command("検査する項目…", "MessageDefinitionCheckSettings", () => _ = ShowCheckSettings(),
            "警告・情報として調べる項目を選びます（既定はすべて）。選んだ内容は、すべての定義に使います。");
        settings.HorizontalAlignment = HorizontalAlignment.Left;
        // 開いたときに、ほかの定義の指摘も調べる（開いていない間は、開いている定義だけを調べる）。
        _tabs.SelectionChanged += (_, e) =>
        {
            // 中の入力欄の選択の通知も届くため、タブ自身の切り替えだけを扱う。
            if (ReferenceEquals(e.Source, _tabs) && ReferenceEquals(_tabs.SelectedItem, _checkTab))
            {
                RefreshCheck();
            }
        };
        return new StackPanel
        {
            Spacing = 8, Margin = new Thickness(4, 8, 8, 12),
            Children = { hint, settings, _checkSummary, _checkList, _checkOthersTitle, _checkOthers }
        };
    }

    /// @brief 外してある検査の番号。定義を共有する画面（親と別ウィンドウ）で同じものを使う。
    private HashSet<string> ChecksOff()
    {
        var root = Root;
        return root._checksOff ??= new(root.DesignChecksOff(), StringComparer.Ordinal);
    }

    /// @brief 開いている定義を調べ直し、タブの見出しと一覧に反映する。
    private void RefreshCheck()
    {
        var off = ChecksOff();
        _findings = _current is null || _current.IsEnum ? [] : MessageDesignCheck.Check(_current, _definitions, off);
        string summary = MessageDesignCheck.Summary(_findings);
        SetTabHeader(_checkTab, summary.Length == 0 ? "検査" : $"検査（{summary}）");
        // 一覧は、タブを開いているときだけ作る。
        if (!ReferenceEquals(_tabs.SelectedItem, _checkTab))
        {
            _checkKey = "\u0001";
            return;
        }
        // ほかの定義の指摘は、一覧のある親の画面でだけ、定義ごとの件数にまとめて出す。
        var others = _owner is not null ? [] : MessageDesignCheck.CheckAll(_definitions, off)
            .Where(finding => finding.Definition != _current?.Name).GroupBy(finding => finding.Definition)
            .Select(group => (Name: group.Key, Summary: MessageDesignCheck.Summary([.. group]))).ToArray();
        string key = _current?.Name + "\u0001" + string.Join("\n", _findings.Select(finding => $"{finding.Code}|{finding.Field}|{finding.Text}"))
            + "\u0001" + string.Join("\n", others.Select(other => $"{other.Name}|{other.Summary}"));
        // 内容が変わっていなければ、作り直さない。
        if (key == _checkKey)
        {
            return;
        }
        _checkKey = key;
        _checkSummary.Text = _current is null ? "定義を選ぶと、ここに指摘を出します。"
            : summary.Length == 0 ? $"「{_current.Name}」：指摘はありません。" : $"「{_current.Name}」：{summary}";
        _checkList.Children.Clear();
        foreach (var finding in _findings)
        {
            _checkList.Children.Add(FindingRow(finding));
        }
        _checkOthers.Children.Clear();
        foreach (var (name, text) in others)
        {
            var open = new Button { Content = $"{name}：{text}", Padding = new Thickness(8, 2), HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(open, $"検査 {name} を開く");
            ToolTip.SetTip(open, "この定義を開いて、指摘を確かめます。");
            open.Click += (_, _) => SelectDefinition(name);
            _checkOthers.Children.Add(open);
        }
        _checkOthersTitle.IsVisible = others.Length > 0;
    }

    private static IBrush LevelBrush(DesignLevel level) => level switch
    {
        DesignLevel.Error => ErrorBrush,
        DesignLevel.Warning => WarningBrush,
        _ => InfoBrush
    };

    /// @brief 指摘 1 件の行：重さ・番号・説明と、指摘された項目へ移るボタン。
    private Control FindingRow(DesignFinding finding)
    {
        double scale = DesktopAppearance.TextScale();
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions($"{48 * scale:0},{58 * scale:0},*,Auto"), Margin = new Thickness(0, 3) };
        row.Children.Add(new TextBlock
        {
            Text = MessageDesignCheck.LevelName(finding.Level), Foreground = LevelBrush(finding.Level), FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Top
        });
        var code = new TextBlock { Text = finding.Code, Opacity = 0.75, FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(code, 1);
        row.Children.Add(code);
        var text = new TextBlock { Text = finding.Text, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(text, 2);
        row.Children.Add(text);
        ToolTip.SetTip(row, $"{finding.Code}　{finding.Rule.Title}\nもとにした決まり：{finding.Rule.Basis}");
        AutomationProperties.SetName(row, $"検査の指摘 {finding.Code}");
        var field = finding.Field is null ? null : _current?.Fields.FirstOrDefault(item => item.Name == finding.Field);
        // 項目に結び付く指摘だけ、その項目の行へ移れるようにする。
        if (field is not null)
        {
            var jump = new Button { Content = "項目へ", Padding = new Thickness(8, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            AutomationProperties.SetName(jump, $"検査の指摘 {finding.Code} の項目 {field.Name} へ");
            ToolTip.SetTip(jump, $"「項目」タブの「{field.Name}」の行へ移ります。");
            jump.Click += (_, _) => ShowInTable(field);
            Grid.SetColumn(jump, 3);
            row.Children.Add(jump);
        }
        return new Border { BorderBrush = RowLineBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 3), Child = row };
    }

    /// @brief 外す検査を入れ替えて保存し、定義を共有するすべての画面で調べ直す。
    internal void ApplyChecksOff(IEnumerable<string> off)
    {
        var root = Root;
        var valid = MessageDesignCheck.Rules.Where(MessageDesignCheck.CanTurnOff).Select(rule => rule.Code).ToHashSet(StringComparer.Ordinal);
        root._checksOff = new(off.Where(valid.Contains), StringComparer.Ordinal);
        root.SaveDesignChecksOff?.Invoke([.. root._checksOff.Order(StringComparer.Ordinal)]);
        foreach (var view in Views())
        {
            view.RefreshCheck();
        }
        int active = valid.Count - root._checksOff.Count;
        SetStatus($"検査する項目を変えました（{active}／{valid.Count} 件を検査）。");
        AppLog.Debug("message_definitions.checks", $"off={root._checksOff.Count}");
    }

    /// @brief 「検査する項目」の中身：外せる検査ごとのチェックボックス（重さごとにまとめる）。
    internal static (Control Content, List<(CheckBox Box, string Code)> Boxes) BuildCheckSettings(IReadOnlySet<string> off)
    {
        var boxes = new List<(CheckBox Box, string Code)>();
        var list = new StackPanel { Spacing = 6 };
        foreach (var (level, title) in new[] { (DesignLevel.Warning, "警告（直したほうがよい点）"), (DesignLevel.Info, "情報（改善の提案）") })
        {
            list.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = LevelBrush(level), Margin = new Thickness(0, 6, 0, 0) });
            foreach (var rule in MessageDesignCheck.Rules.Where(rule => rule.Level == level))
            {
                var box = new CheckBox { Content = $"{rule.Code}　{rule.Title}", IsChecked = !off.Contains(rule.Code) };
                AutomationProperties.SetAutomationId(box, "MessageDesignRule_" + rule.Code);
                boxes.Add((box, rule.Code));
                list.Children.Add(box);
                list.Children.Add(new TextBlock { Text = rule.Basis, TextWrapping = TextWrapping.Wrap, Opacity = 0.7, FontSize = 12, Margin = new Thickness(28, -4, 0, 2) });
            }
        }
        return (list, boxes);
    }

    /// @brief 検査する項目を選ぶ画面を開く。OK で保存し、調べ直す。
    private async Task ShowCheckSettings()
    {
        var (content, boxes) = BuildCheckSettings(ChecksOff());
        var dialog = new Window
        {
            Title = "検査する項目", Width = 640 * DesktopAppearance.TextScale(), Height = 620, MinWidth = 420, MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var all = new Button { Content = "すべて選ぶ" };
        var none = new Button { Content = "すべて外す" };
        var ok = new Button { Content = "OK", MinWidth = 76 };
        var cancel = new Button { Content = "キャンセル", MinWidth = 76 };
        ok.Classes.Add("accent");
        all.Click += (_, _) => boxes.ForEach(item => item.Box.IsChecked = true);
        none.Click += (_, _) => boxes.ForEach(item => item.Box.IsChecked = false);
        ok.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        var buttons = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } };
        DockPanel.SetDock(right, PanelDock.Right);
        buttons.Children.Add(right);
        buttons.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { all, none } });
        var note = new TextBlock
        {
            Text = "チェックを付けた項目を調べます。保存できない誤り（MD001）は、常に調べます。各項目の下は、もとにした一般的な決まり・慣習です。",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 4)
        };
        var body = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(note, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        body.Children.Add(note);
        body.Children.Add(buttons);
        body.Children.Add(new ScrollViewer { Content = content });
        dialog.Content = body;
        // キャンセル・閉じるボタンでは変えない。
        if (await dialog.ShowDialog<bool?>(Host) != true)
        {
            return;
        }
        ApplyChecksOff(boxes.Where(item => item.Box.IsChecked != true).Select(item => item.Code));
    }

    /// @brief 保存の案内に添える、すべての定義の警告の数。警告がなければ空文字。
    private string WarningNote()
    {
        int warnings = MessageDesignCheck.CheckAll(_definitions, ChecksOff()).Count(finding => finding.Level == DesignLevel.Warning);
        return warnings == 0 ? "" : $"　設計の警告が {warnings} 件あります（「検査」タブ）。";
    }
}
