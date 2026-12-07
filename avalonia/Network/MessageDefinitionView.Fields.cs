using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 項目の入力欄のうち、表と図の「中身」で共通に使う部分。
/// 埋め込んだ共通型の中の値（メッセージごとの値）、つながっている項目の色分け、予備の項目の追加を扱う。
internal sealed partial class MessageDefinitionView
{
    // 中の項目が多い共通型は、先頭のこの件数だけを出す。
    private const int InnerLimit = 40;
    private readonly Dictionary<string, int> _innerPages = new(StringComparer.Ordinal);
    private static bool HasInnerFields(MessageField field) =>
        field.Kind == "Struct" || field.Kind == "Repeat" && !string.IsNullOrEmpty(field.Structure);
    private static readonly IBrush SelectedRowBrush = new SolidColorBrush(Color.FromArgb(0x30, 0x1E, 0x90, 0xFF));
    private static readonly IBrush RelatedRowBrush = new SolidColorBrush(Color.FromArgb(0x48, 0xFF, 0x8C, 0x1A));
    private static readonly IBrush RelatedBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x8C, 0x1A));
    private const string LinkHint = "行を選ぶと、長さ・回数・分岐でつながっている項目を橙色で示します。";

    private readonly TextBlock _linkInfo = new()
    {
        Text = LinkHint, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap
    };
    // 共通型の中の値を開いているか。キーは「定義名＋項目名」。未記録なら閉じる。
    private readonly Dictionary<string, bool> _innerOpen = new(StringComparer.Ordinal);

    /// @brief 名前と和名を「名前（和名）」で返す。和名がない・名前と同じときは名前だけにする。
    private static string FieldLabel(string? name, string? japanese) =>
        string.IsNullOrWhiteSpace(japanese) || japanese.Trim() == name ? name ?? "" : $"{name}（{japanese.Trim()}）";

    /// @brief 項目の値を入力欄へ流し込む。行を作った直後と、もう一方の画面（表・図の「中身」）で編集されたあとに呼ぶ。
    private void BindRow(FieldRow row)
    {
        var field = row.Field;
        bool binding = _binding;
        _binding = true;
        try
        {
            SetText(row.Name, field.Name ?? "");
            SetText(row.Japanese, field.Names?.Japanese ?? "");
            SetText(row.English, field.Names?.English ?? "");
            row.Kind.SelectedItem = Kinds.FirstOrDefault(item => item.Value == KindKey(field));
            SetText(row.Default, field.Default ?? "");
            row.Little.IsChecked = field.LittleEndian;
            RefreshChoices(row);
            RefreshInner(row);
        }
        finally
        {
            _binding = binding;
        }
    }

    private static void SetText(TextBox box, string text)
    {
        // 同じ文字なら書き換えず、入力位置を動かさない。
        if (box.Text != text)
        {
            box.Text = text;
        }
    }

    /// @brief 表と図の「中身」が同じ項目を出しているとき、編集していないほうの入力欄を合わせる。
    private void SyncPeer(FieldRow row)
    {
        var peer = row.Detail
            ? _rows.FirstOrDefault(item => ReferenceEquals(item.Field, row.Field))
            : _detailRow is { } detail && ReferenceEquals(detail.Field, row.Field) ? detail : null;
        // 同じ項目をもう一方で出していなければ、合わせるものがない。
        if (peer is not null)
        {
            BindRow(peer);
        }
    }

    private string InnerKey(MessageField field) => (_current?.Name ?? "") + "\n" + field.Name;

    private bool IsInnerOpen(FieldRow row) =>
        row.Detail || _innerOpen.GetValueOrDefault(InnerKey(row.Field));

    /// @brief 埋め込んだ共通型の中の項目の一覧を、開いているときだけ作り直す。
    private void RefreshInner(FieldRow row)
    {
        bool open = HasInnerFields(row.Field) && IsInnerOpen(row);
        UpdateInnerLabel(row, open);
        row.InnerHost.IsVisible = open;
        row.InnerHost.Child = open ? BuildInnerValues(row) : null;
    }

    private static void UpdateInnerLabel(FieldRow row, bool open)
    {
        int count = (row.Field.Values?.Count ?? 0) + (row.Field.Ranges?.Count ?? 0);
        row.Inner.Content = open ? "▼" : "▶";
        string label = open ? "中の値を閉じる" : "中の値を開く";
        if (count > 0) label += $"（指定済み {count} 件）";
        ToolTip.SetTip(row.Inner, label);
        AutomationProperties.SetName(row.Inner, $"{row.Field.Name}：{label}");
    }

    /// @brief 共通型の中の項目を並べ、このメッセージ（この項目）だけの値を入れられるようにする。
    private Control BuildInnerValues(FieldRow row)
    {
        var field = row.Field;
        var panel = new StackPanel { Spacing = 4 };
        var leaves = MessageFieldLinks.InnerFields(field.Structure, DefinitionMap(), out string problem);
        // 共通型を選んでいない・誤りがあるときは、理由だけを出す。
        if (leaves is null)
        {
            panel.Children.Add(Hint(problem));
            return panel;
        }
        var title = Hint($"共通型「{field.Structure}」の中の項目です。値域は下位の型の指定を引き継ぎます。下位が未指定ならここで指定できます。");
        title.FontSize = 12;
        title.MaxWidth = 760;
        title.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(title);
        // 長さを表す数値は、後ろの項目の大きさから自動で入る。
        var lengths = leaves.Where(leaf => !string.IsNullOrEmpty(leaf.LengthFrom))
            .ToDictionary(leaf => leaf.LengthFrom!, leaf => leaf.MaxBytes, StringComparer.Ordinal);
        var empty = new Dictionary<string, MessageFormat>();
        // 図の「中身」では、幅に合わせて説明の列を縮める。
        // 名前と値の列は、文字サイズの設定に合わせて広げる。
        double scale = DesktopAppearance.TextScale();
        int Scaled(int width) => (int)Math.Round(width * scale);
        var grid = new Grid { ColumnSpacing = 5, ColumnDefinitions = new ColumnDefinitions(row.Detail
            ? $"{Scaled(140)},*,{Scaled(116)},{Scaled(162)}"
            : $"{Scaled(210)},{Scaled(205)},{Scaled(170)},{Scaled(215)}") };
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        string[] titles = ["項目", "詳細", "初期値・固定値", "値域（最小／最大）"];
        for (int column = 0; column < titles.Length; column++)
            Place(grid, Hint(titles[column]), 0, column);
        // 初期値は要素ごと。値域だけは繰り返しの先頭に出し、全要素で共有する。
        var editable = leaves.Select(leaf => (Leaf: leaf, Key: FormatSchema.RangeKey(leaf.Name))).ToArray();
        var firstByKey = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (leaf, key) in editable) firstByKey.TryAdd(key, leaf.Name);
        string pageKey = InnerKey(field);
        int lastPage = Math.Max(0, (editable.Length - 1) / InnerLimit);
        int page = Math.Min(lastPage, _innerPages.GetValueOrDefault(pageKey));
        foreach (var (leaf, key) in editable.Skip(page * InnerLimit).Take(InnerLimit))
        {
            int line = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            string label = FieldLabel(leaf.Name, leaf.Names?.Japanese);
            var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(name, label);
            var detail = new TextBlock
            {
                Text = (leaf.Identify ? "識別用の固定値・" : "") + MessageDiagramLayout.Describe(leaf, MessageDiagramLayout.FixedBits(leaf, empty)), Opacity = 0.75, FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTip.SetTip(detail, detail.Text);
            Place(grid, name, line, 0);
            Place(grid, detail, line, 1);
            bool isLength = lengths.TryGetValue(leaf.Name, out long? maximumBytes);
            if (field.Kind == "Struct")
                Place(grid, InnerValueCell(row, leaf, isLength), line, 2);
            if (leaf.Kind == "UInt")
            {
                Control range = firstByKey[key] == leaf.Name
                    ? InnerRangeCell(row, leaf, key, isLength, maximumBytes)
                    : Hint($"「{firstByKey[key]}」と共通");
                Place(grid, range, line, 3);
            }
        }
        panel.Children.Add(grid);
        if (lastPage > 0)
        {
            var pager = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            void AddPage(string caption, int target)
            {
                var button = new Button { Content = caption, IsEnabled = target >= 0 && target <= lastPage };
                button.Click += (_, _) => { _innerPages[pageKey] = target; RefreshInner(row); };
                pager.Children.Add(button);
            }
            AddPage("前へ", page - 1);
            pager.Children.Add(Hint($"{page + 1} / {lastPage + 1} ページ"));
            AddPage("次へ", page + 1);
            panel.Children.Add(pager);
        }
        var numeric = editable.Where(item => item.Leaf.Kind == "UInt").Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        foreach (string key in (field.Ranges?.Keys ?? Enumerable.Empty<string>()).Where(key => !numeric.Contains(key)).ToArray())
            panel.Children.Add(RemoveInnerRange(row, key, $"「{key}」に対応する数値項目がありません。"));
        var known = leaves.Select(leaf => leaf.Name).ToHashSet(StringComparer.Ordinal);
        foreach (string key in (field.Values?.Keys ?? Enumerable.Empty<string>()).Where(key => !known.Contains(key)).ToArray())
        {
            panel.Children.Add(StaleValue(row, key));
        }
        var open = new Button { Content = $"共通型「{field.Structure}」の定義を開く", Padding = new Thickness(8, 2), HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(open, $"{field.Name} の共通型を開く");
        ToolTip.SetTip(open, "項目の名前や大きさなど、形そのものは共通型の定義で変えます。変えると、埋め込んでいるすべてのメッセージに反映します。");
        open.Click += (_, _) => OpenStructure(field);
        var detach = new Button { Content = "別ウィンドウで開く", Padding = new Thickness(8, 2) };
        AutomationProperties.SetName(detach, $"{field.Name} の共通型を別ウィンドウで開く");
        ToolTip.SetTip(detach, "共通型の定義を別のウィンドウに開き、このメッセージと並べて見られるようにします。");
        detach.Click += (_, _) => OpenStructure(field, detached: true);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { open, detach } });
        return panel;
    }


    private Control InnerRangeCell(FieldRow row, MessageField leaf, string key, bool isLength, long? maximumBytes)
    {
        var field = row.Field;
        var own = field.Ranges?.GetValueOrDefault(key);
        if (MessageCodec.HasNumericRange(leaf))
        {
            var inherited = MessageCodec.NumericBounds(leaf);
            string label = $"{inherited.Min} ～ {inherited.Max}（継承）";
            return own is null ? Hint(label) : RemoveInnerRange(row, key, label + "：上位の指定が重複しています。");
        }
        string maximum = isLength && maximumBytes.HasValue ? maximumBytes.Value.ToString() : DefaultNumericMaximum(leaf);
        var min = new TextBox { Text = own?.MinValue ?? "", PlaceholderText = _current?.IsStructure == true ? "最小" : "0", MaxLength = 3000 };
        var max = new TextBox { Text = own?.MaxValue ?? "", PlaceholderText = _current?.IsStructure == true ? "最大" : maximum, MaxLength = 3000 };
        min.GotFocus += (_, _) => SelectFromTable(field);
        max.GotFocus += (_, _) => SelectFromTable(field);
        AutomationProperties.SetName(min, $"{field.Name} の値域 {key} の最小値");
        AutomationProperties.SetName(max, $"{field.Name} の値域 {key} の最大値");
        var bounds = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 4 };
        Place(bounds, min, 0, 0);
        Place(bounds, max, 0, 1);
        ToolTip.SetTip(bounds, $"両方空欄なら未指定です。メッセージでは他に指定がないとき 0 ～ {maximum} を使います。");
        void Update() => OnFieldEdited(row, () =>
        {
            string lower = min.Text?.Trim() ?? "", upper = max.Text?.Trim() ?? "";
            if (lower.Length == 0 && upper.Length == 0)
                ClearInnerRange(field, key);
            else
                (field.Ranges ??= new(StringComparer.Ordinal))[key] = new(lower, upper);
            UpdateInnerLabel(row, open: true);
        });
        min.TextChanged += (_, _) => Update();
        max.TextChanged += (_, _) => Update();
        return bounds;
    }

    private Control RemoveInnerRange(FieldRow row, string key, string reason)
    {
        var button = new Button { Content = "上位の指定を削除", Padding = new Thickness(6, 2) };
        button.Click += (_, _) =>
        {
            OnFieldEdited(row, () => ClearInnerRange(row.Field, key));
            RefreshInner(row);
        };
        return new StackPanel { Children = { Hint(reason), button } };
    }

    private static void ClearInnerRange(MessageField field, string key)
    {
        field.Ranges?.Remove(key);
        if (field.Ranges?.Count == 0) field.Ranges = null;
    }

    private Control InnerValueCell(FieldRow row, MessageField leaf, bool isLength)
    {
        // 自動で入る項目には、値を入れる欄を出さない。
        if (leaf.Role == "Size" || isLength || leaf.Kind == "Padding")
        {
            return new TextBlock
            {
                Text = leaf.Kind == "Padding" ? $"自動（{leaf.AlignmentBytes} バイト境界まで0）"
                    : leaf.Role == "Size" ? "自動（メッセージの大きさ）" : "自動（後ろの項目の長さ）",
                Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center
            };
        }
        var field = row.Field;
        string key = leaf.Name;
        string fallback = leaf.Kind switch { "UInt" => "0", "Hex" => "00 で埋める", _ => "空白で埋める" };
        var box = new TextBox
        {
            Text = field.Values?.GetValueOrDefault(key) ?? "", MaxLength = 2400,
            PlaceholderText = string.IsNullOrEmpty(leaf.Default) ? (leaf.Identify ? "識別の固定値（必須）" : fallback) : leaf.Default + "（共通型の値）"
        };
        AutomationProperties.SetName(box, $"{field.Name} の中の値 {key}");
        ToolTip.SetTip(box, "この項目だけの値。数値は10進か 0x 付き16進、バイト列は16進、文字列はそのまま入力します。空欄にすると共通型の初期値を使います。");
        box.TextChanged += (_, _) => OnFieldEdited(row, () =>
        {
            string text = box.Text ?? "";
            // バイト列は区切りの空白を除き、数値は前後の空白を除いて持つ。
            text = leaf.Kind == "Hex" ? string.Concat(text.Where(c => !char.IsWhiteSpace(c))) : leaf.Kind == "UInt" ? text.Trim() : text;
            SetInnerValue(field, key, text);
            UpdateInnerLabel(row, open: true);
        });
        return box;
    }

    /// @brief 共通型から消えた（名前が変わった）項目に残っている値。消せるようにして、検証の誤りを直せるようにする。
    private Control StaleValue(FieldRow row, string key)
    {
        var remove = new Button { Content = "この値を消す", Padding = new Thickness(8, 2) };
        AutomationProperties.SetName(remove, $"{row.Field.Name} の中の値 {key} を消す");
        remove.Click += (_, _) =>
        {
            OnFieldEdited(row, () => SetInnerValue(row.Field, key, ""));
            RefreshInner(row);
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children =
            {
                new TextBlock
                {
                    Text = $"「{key}」＝ {row.Field.Values![key]}（共通型にない項目の値です）", Foreground = Brushes.OrangeRed, VerticalAlignment = VerticalAlignment.Center
                },
                remove
            }
        };
    }

    private static void SetInnerValue(MessageField field, string key, string value)
    {
        // 空欄は「共通型の初期値を使う」。値がなくなったら、入れ物ごと外す。
        if (value.Length == 0)
        {
            field.Values?.Remove(key);
            field.Values = field.Values is { Count: > 0 } ? field.Values : null;
            return;
        }
        (field.Values ??= new Dictionary<string, string>(StringComparer.Ordinal))[key] = value;
    }

    /// @brief 表の行を選んだとき、図と同じ選択にする。
    private void SelectFromTable(MessageField field)
    {
        // 行を作り直している間のフォーカスの移動や、選び直しは扱わない。
        if (_binding || _rebuildingFields || ReferenceEquals(_diagramSelected, field))
        {
            return;
        }
        SelectDiagramField(field);
    }

    /// @brief 表で、選んでいる行と、長さ・回数・分岐でつながっている行に色を付ける。
    private void ShowTableSelection()
    {
        var selected = _diagramSelected;
        var related = _current is null ? [] : MessageFieldLinks.Related(_current.Fields, selected);
        foreach (var row in _rows)
        {
            // 枠は表の行だけが持つ。
            if (row.Frame is not { } frame)
            {
                continue;
            }
            frame.Background = ReferenceEquals(row.Field, selected) ? SelectedRowBrush
                : related.Contains(row.Field) ? RelatedRowBrush : Brushes.Transparent;
        }
        string links = selected is null || _current is null ? "" : MessageFieldLinks.Describe(_current.Fields, selected);
        _linkInfo.Text = links.Length == 0 ? LinkHint : $"選択中の「{selected!.Name}」：{links}（つながっている項目を橙色で示しています）";
        ToolTip.SetTip(_linkInfo, _linkInfo.Text);
    }

    /// @brief 区切り（align ビット）がずれている場所に、予備の項目を入れる。選んだ項目の後ろがずれていれば、そこへ入れる。
    private void AddPadding(int align)
    {
        // 選択がないときは追加先がない。
        if (_current is null)
        {
            return;
        }
        int index = MessageDiagramParts.PaddingIndex(_current.Fields, DefinitionMap(), _diagramSelected, align);
        // どこもそろっていれば、入れる場所がない。
        if (index < 0)
        {
            SetStatus(align == 8 ? "すでにバイトの区切りにそろっています。" : $"すでに {align / 8} バイトの区切りにそろっています。");
            return;
        }
        var before = _current.Fields[index - 1];
        InsertPadding(index, before.WhenField, before.WhenEquals, align);
    }

    /// @brief 指定の位置に、区切りまでの残りを埋める予備の項目を入れる。
    private void InsertPadding(int index, string? whenField, string? whenEquals, int align)
    {
        // 選択がないときは追加先がない。
        if (_current is null)
        {
            return;
        }
        var fields = _current.Fields;
        int bits = MessageDiagramParts.PaddingBits(MessageDiagramParts.OffsetAt(fields, DefinitionMap(), index, whenField, whenEquals), align);
        // その場所がすでにそろっていれば、何も入れない。
        if (bits == 0)
        {
            SetStatus(align == 8 ? "その場所は、すでにバイトの区切りにそろっています。" : $"その場所は、すでに {align / 8} バイトの区切りにそろっています。");
            return;
        }
        var added = MessageDiagramParts.CreatePadding(bits, fields.Select(field => field.Name ?? ""));
        string place = index > 0 && index <= fields.Count ? $"「{fields[index - 1].Name}」の後ろに" : "先頭に";
        EditDiagram(() => MessageDiagramParts.Insert(fields, added, index, whenField, whenEquals));
        AppLog.Debug("message_definitions.padding", $"align={align} bits={bits} count={fields.Count}");
        SelectDiagramField(added[0]);
        SetStatus($"{place}、{bits} ビットの予備「{added[0].Name}」を入れました。");
    }
}
