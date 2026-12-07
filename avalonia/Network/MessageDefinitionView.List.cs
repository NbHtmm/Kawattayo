using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 左の一覧。グループで分類し、ドラッグや Alt+↑/↓ で自由に並べ替える。
internal sealed partial class MessageDefinitionView
{
    /// @brief 一覧の1行。定義の行なら Item、グループ見出しなら Group（未分類は空文字）を持つ。
    private sealed record ListRow(Border Row, MessageFormat? Item, string? Group)
    {
        public override string ToString() => Item is null ? Group ?? "" : Label(Item);
    }

    private const string Ungrouped = "";
    private static readonly IBrush SelectedBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x4C, 0x9A, 0xFF));
    private static readonly IBrush DropBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0x9A, 0xFF));
    private readonly StackPanel _listPanel = new() { Spacing = 1, Focusable = true };
    private readonly List<ListRow> _listRows = [];
    private readonly List<string> _groups;
    private readonly Dictionary<MessageFormat, string> _groupOf;
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private MessageFormat? _dragItem;
    private Point _dragStart;
    private bool _dragging;
    private ListRow? _dropTarget;
    private bool _dropAfter;

    /// @brief 一覧に表示する名前。共通型は先頭に印を付ける。
    private static string LabelOf(MessageFormat format) => Label(format);

    private static string Label(MessageFormat format) =>
        (format.IsEnum ? "［列挙型］ " : format.IsStructure ? "［共通型］ " : "") + DisplayName(format);

    /// @brief いま一覧に表示している定義の行（試験・自動操作用）。
    internal IEnumerable<string> ListedLabels => _listRows.Where(row => row.Item is not null)
        .Select(row => ((TextBlock)row.Row.Child!).Text!);

    private const string OpenDefinitionTip = "ダブルクリック、または右クリック→「別ウィンドウで開く」で、この定義だけのウィンドウを開けます。";

    /// @brief 入力からフォーカスを奪わずに、内容が不正な定義にだけ目印を付ける。
    private void UpdateValidationMarkers()
    {
        foreach (var row in _listRows)
        {
            if (row.Item is { } item && row.Row.Child is TextBlock text)
            {
                PaintValidationMarker(row.Row, text, item);
            }
            else if (row.Group is { } group && row.Row.Child is DockPanel line && line.Children[1] is TextBlock name)
            {
                PaintGroupValidationMarker(name, group);
            }
        }
    }

    private void PaintValidationMarker(Border row, TextBlock text, MessageFormat item)
    {
        bool invalid = _definitionProblems.TryGetValue(item, out string? reason);
        text.Text = (invalid ? "※ " : "") + LabelOf(item);
        AutomationProperties.SetName(row, text.Text);
        ToolTip.SetTip(row, invalid ? "保存できません：" + reason + "\n" + OpenDefinitionTip : OpenDefinitionTip);
    }

    private void PaintGroupValidationMarker(TextBlock name, string group)
    {
        bool invalid = _definitionProblems.Keys.Any(item => (_groupOf.GetValueOrDefault(item) ?? Ungrouped) == group);
        string title = (string)name.Tag!;
        name.Text = (invalid ? "※ " : "") + title;
        ToolTip.SetTip(name, invalid ? "このグループに、保存できない定義があります。" : null);
    }

    private void ConfigureList()
    {
        ToolTip.SetTip(_listPanel, "右クリックの「新規作成」で定義を追加できます。ドラッグや Alt+↑ / Alt+↓ で並べ替えます。");
        _listPanel.ContextMenu = new ContextMenu { Items = { NewDefinitionMenu() } };
        _listPanel.AddHandler(PointerMovedEvent, OnListPointerMoved, RoutingStrategies.Bubble);
        _listPanel.AddHandler(PointerReleasedEvent, OnListPointerReleased, RoutingStrategies.Bubble);
        _listPanel.AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble);
        _listPanel.KeyDown += (_, e) =>
        {
            // Alt+↑/↓ だけを並べ替えに使い、他のキーはそのまま渡す。
            if (e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.Up or Key.Down) || _current is null)
            {
                return;
            }
            e.Handled = true;
            MoveSelected(e.Key == Key.Up ? -1 : 1);
        };
    }

    /// @brief 保存済みのグループを画面の状態へ移す。
    private void LoadLayout(MessageLibrary library)
    {
        _groups.Clear();
        _groupOf.Clear();
        _collapsed.Clear();
        var byName = _definitions.ToDictionary(item => item.Name, StringComparer.Ordinal);
        foreach (var group in library.Groups)
        {
            _groups.Add(group.Name);
            foreach (string name in group.Items ?? [])
            {
                // 検証済みの保存内容なので名前は必ず見つかるが、念のため見つかった定義だけ所属させる。
                if (byName.TryGetValue(name, out var item))
                {
                    _groupOf[item] = group.Name;
                }
            }
        }
        ApplyLanes(Lanes());
    }

    /// @brief 保存するグループ。所属する定義は一覧の並び順で書く。
    private IEnumerable<MessageGroup> BuildGroups() =>
        _groups.Select(group => new MessageGroup(group, _definitions.Where(item => _groupOf.GetValueOrDefault(item) == group).Select(item => item.Name).ToArray()));

    /// @brief グループごとの並び（未分類は空文字のキー）。キーは一覧に出す順。
    private Dictionary<string, List<MessageFormat>> Lanes()
    {
        var lanes = new Dictionary<string, List<MessageFormat>>(StringComparer.Ordinal);
        foreach (string group in _groups)
        {
            lanes[group] = [];
        }
        lanes[Ungrouped] = [];
        foreach (var item in _definitions)
        {
            string group = _groupOf.GetValueOrDefault(item) ?? Ungrouped;
            // 消えたグループに残った所属は、未分類として扱う。
            if (!lanes.ContainsKey(group))
            {
                _groupOf.Remove(item);
                group = Ungrouped;
            }
            lanes[group].Add(item);
        }
        return lanes;
    }

    /// @brief グループごとの並びを、保存と表示に使う1列の並びへ戻す。
    private void ApplyLanes(Dictionary<string, List<MessageFormat>> lanes)
    {
        _definitions.Clear();
        foreach (var (group, items) in lanes)
        {
            foreach (var item in items)
            {
                // 未分類の定義は所属を持たない。
                if (group == Ungrouped)
                {
                    _groupOf.Remove(item);
                }
                else
                {
                    _groupOf[item] = group;
                }
                _definitions.Add(item);
            }
        }
    }

    private static bool Matches(MessageFormat item, string filter) =>
        filter.Length == 0 || item.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        (item.Names?.Japanese?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
        (item.Names?.English?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);

    /// @brief 一覧を絞り込み条件で作り直し、指定した名前を選び直す。
    private void RefreshList(string? select)
    {
        // 別ウィンドウには一覧がない。表示名の変化は、タイトルに反映する（親の一覧は、編集の通知で更新される）。
        if (_owner is not null)
        {
            CaptionChanged?.Invoke();
            return;
        }
        string filter = _search.Text?.Trim() ?? "";
        _listRows.Clear();
        _listPanel.Children.Clear();
        MessageFormat? selected = null;
        foreach (var (group, items) in Lanes())
        {
            var shown = items.Where(item => Matches(item, filter)).ToArray();
            // 絞り込み中は該当のないグループを隠す。グループを使っていなければ見出しを出さない。
            if ((filter.Length > 0 && shown.Length == 0) || (_groups.Count == 0 && group == Ungrouped))
            {
                if (_groups.Count == 0)
                {
                    foreach (var item in shown)
                    {
                        AddItemRow(item, select, ref selected);
                    }
                }
                continue;
            }
            AddGroupRow(group, items.Count);
            // 折りたたんだグループの中身は出さない（選択中の定義があっても見出しだけにする）。
            if (_collapsed.Contains(group) && filter.Length == 0)
            {
                continue;
            }
            foreach (var item in shown)
            {
                AddItemRow(item, select, ref selected);
            }
            // 空のグループには、ドラッグで入れられることを示す。
            if (items.Count == 0)
            {
                _listPanel.Children.Add(new TextBlock { Text = "（ここへドラッグして追加）", Opacity = 0.6, Margin = new Thickness(22, 2, 0, 4) });
            }
        }
        _listSelection.IntersectWith(_listRows.Select(row => row.Item).OfType<MessageFormat>());
        // 表示名の更新だけなら入力中の欄を作り直さない。絞り込みで選択中の定義が消えたときは、編集欄を空にして誤編集を防ぐ。
        if (!ReferenceEquals(selected, _current))
        {
            ShowDefinition(selected);
        }
        PaintListSelection();
    }

    private void AddItemRow(MessageFormat item, string? select, ref MessageFormat? selected)
    {
        bool isSelected = item.Name == select;
        // 選択する定義を覚え、行を強調する。
        if (isSelected)
        {
            selected = item;
        }
        var row = new Border
        {
            Child = new TextBlock { Text = LabelOf(item), TextTrimming = TextTrimming.CharacterEllipsis },
            Padding = new Thickness(_groups.Count == 0 ? 6 : 20, 4, 6, 4), Background = isSelected ? SelectedBrush : Brushes.Transparent,
            BorderBrush = DropBrush, BorderThickness = new Thickness(0), Focusable = true, Cursor = new Cursor(StandardCursorType.Hand)
        };
        AutomationProperties.SetName(row, LabelOf(item));
        var entry = new ListRow(row, item, null);
        row.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(row);
            // 左ボタンだけで選択とドラッグを始め、右ボタンはメニューに使う。
            if (point.Properties.IsRightButtonPressed)
            {
                if (!_listSelection.Contains(item)) SelectItem(item);
                return;
            }
            if (!point.Properties.IsLeftButtonPressed) return;
            if ((e.KeyModifiers & KeyModifiers.Control) != 0)
            {
                ToggleListSelection(item);
                e.Handled = true;
                return;
            }
            _dragItem = item;
            _dragStart = e.GetPosition(_listPanel);
            _dragging = false;
            e.Pointer.Capture(row);
            SelectItem(item);
        };
        row.ContextMenu = ItemMenu(item);
        // ダブルクリックで、その定義だけの別ウィンドウを開く（一覧の選択はそのまま）。
        row.DoubleTapped += (_, e) =>
        {
            OpenDetached(item);
            e.Handled = true;
        };
        PaintValidationMarker(row, (TextBlock)row.Child!, item);
        _listRows.Add(entry);
        _listPanel.Children.Add(row);
        // 選択中の行にフォーカスを置き、Alt+↑/↓ を受けられるようにする。
        if (isSelected && _listPanel.IsKeyboardFocusWithin)
        {
            row.Focus();
        }
    }

    private void AddGroupRow(string group, int count)
    {
        bool collapsed = _collapsed.Contains(group);
        string title = group == Ungrouped ? "未分類" : group;
        var toggle = new TextBlock { Text = collapsed ? "▶" : "▼", Width = 16, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Tag = $"{title}（{count}）", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var line = new DockPanel { Children = { toggle, name } };
        DockPanel.SetDock(toggle, PanelDock.Left);
        var row = new Border
        {
            Child = line, Padding = new Thickness(4, 6, 6, 3), Background = Brushes.Transparent,
            BorderBrush = DropBrush, BorderThickness = new Thickness(0)
        };
        AutomationProperties.SetName(row, "グループ " + title);
        PaintGroupValidationMarker(name, group);
        toggle.Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(toggle, collapsed ? "開く" : "閉じる");
        toggle.PointerPressed += (_, e) =>
        {
            // 三角の左クリックで開閉する（名前の変更は見出しのダブルクリックかメニュー）。
            if (e.GetCurrentPoint(toggle).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                ToggleGroup(group);
            }
        };
        // 未分類は名前を変えたり消したりできない。
        if (group != Ungrouped)
        {
            row.DoubleTapped += (_, _) => BeginRenameGroup(row, line, name, group);
            var rename = new MenuItem { Header = "名前を変更" };
            rename.Click += (_, _) => BeginRenameGroup(row, line, name, group);
            var remove = new MenuItem { Header = "グループを削除（中の定義は未分類へ）" };
            remove.Click += (_, _) => RemoveGroup(group);
            var up = new MenuItem { Header = "グループを上へ" };
            up.Click += (_, _) => MoveGroup(group, -1);
            var down = new MenuItem { Header = "グループを下へ" };
            down.Click += (_, _) => MoveGroup(group, 1);
            row.ContextMenu = new ContextMenu { Items = { NewDefinitionMenu(group), new Separator(), rename, up, down, remove } };
        }
        else
        {
            row.ContextMenu = new ContextMenu { Items = { NewDefinitionMenu(group) } };
        }
        _listRows.Add(new ListRow(row, null, group));
        _listPanel.Children.Add(row);
    }

    private MenuItem NewDefinitionMenu(string? group = null)
    {
        var menu = new MenuItem { Header = "新規作成" };
        AutomationProperties.SetAutomationId(menu, "MessageDefinitionNew");
        foreach (var (name, id, structure, enumeration) in new[]
        {
            ("メッセージ", "Message", false, false),
            ("共通型", "Structure", true, false),
            ("列挙型", "Enum", true, true)
        })
        {
            var entry = new MenuItem { Header = name };
            AutomationProperties.SetAutomationId(entry, "MessageDefinitionNew" + id);
            entry.Click += (_, _) => AddDefinition(structure, enumeration, group);
            menu.Items.Add(entry);
        }
        return menu;
    }

    private ContextMenu ItemMenu(MessageFormat item)
    {
        var menu = new ContextMenu { Items = { NewDefinitionMenu(_groupOf.GetValueOrDefault(item) ?? Ungrouped), new Separator() } };
        var up = new MenuItem { Header = "上へ (Alt+↑)" };
        up.Click += (_, _) => { SelectItem(item); MoveSelected(-1); };
        var down = new MenuItem { Header = "下へ (Alt+↓)" };
        down.Click += (_, _) => { SelectItem(item); MoveSelected(1); };
        var move = new MenuItem { Header = "グループへ移動" };
        foreach (string group in _groups.Append(Ungrouped))
        {
            string target = group;
            var entry = new MenuItem { Header = group == Ungrouped ? "未分類" : group, IsEnabled = (_groupOf.GetValueOrDefault(item) ?? Ungrouped) != group };
            entry.Click += (_, _) => MoveTo(item, target, before: null);
            move.Items.Add(entry);
        }
        var detach = new MenuItem { Header = "別ウィンドウで開く" };
        detach.Click += (_, _) => OpenDetached(item);
        menu.Items.Add(detach);
        var beside = new MenuItem { Header = "右側に並べて開く" };
        beside.Click += (_, _) => OpenBeside(item);
        menu.Items.Add(beside);
        menu.Items.Add(BuildMergeItem(item, menu));
        menu.Items.Add(new Separator());
        menu.Items.Add(up);
        menu.Items.Add(down);
        // グループがあるときだけ、グループ間の移動を出す。
        if (_groups.Count > 0)
        {
            menu.Items.Add(move);
        }
        return menu;
    }

    private void SelectItem(MessageFormat item)
    {
        _listSelection.Clear();
        // 同じ定義の選び直しでは、入力中の欄を作り直さない。
        if (!ReferenceEquals(item, _current)) ShowDefinition(item);
        // 一覧は作り直さない（ドラッグ中の行を消さないため）。
        PaintListSelection();
        _listRows.FirstOrDefault(row => ReferenceEquals(row.Item, item))?.Row.Focus();
    }

    private void ToggleGroup(string group)
    {
        // 開いているグループは閉じ、閉じているグループは開く。
        if (!_collapsed.Remove(group))
        {
            _collapsed.Add(group);
        }
        RefreshList(_current?.Name);
    }

    private void AddGroup()
    {
        string name = "グループ1";
        for (int i = 2; _groups.Contains(name); i++)
        {
            name = "グループ" + i;
        }
        _groups.Add(name);
        // 選択中の定義があれば、新しいグループへ入れて作る（空のグループから始めるより分類しやすい）。
        if (_current is not null)
        {
            MoveTo(_current, name, before: null);
        }
        else
        {
            RefreshList(null);
            MarkChanged();
        }
        var header = _listRows.FirstOrDefault(row => row.Item is null && row.Group == name);
        // 追加した見出しは、すぐ名前を入力できるようにする。
        if (header?.Row.Child is DockPanel line && line.Children[1] is TextBlock title)
        {
            BeginRenameGroup(header.Row, line, title, name);
        }
    }

    /// @brief グループ見出しを入力欄に替え、Enter かフォーカス移動で名前を確定する。
    private void BeginRenameGroup(Border row, DockPanel line, TextBlock title, string group)
    {
        var box = new TextBox { Text = group, MaxLength = 40, MinWidth = 120 };
        AutomationProperties.SetName(box, "グループ名");
        line.Children.Remove(title);
        line.Children.Add(box);
        bool done = false;
        void Commit(bool apply)
        {
            // 確定は1回だけ行う（Enter とフォーカス移動が重なるため）。
            if (done)
            {
                return;
            }
            done = true;
            string next = box.Text?.Trim() ?? "";
            // 空・重複・変更なしの名前は使わず、元の名前に戻す。
            if (!apply || next.Length == 0 || next == group || _groups.Contains(next))
            {
                SetStatus(apply && next.Length > 0 && next != group && _groups.Contains(next) ? $"グループ「{next}」はすでにあります。" : "");
                RefreshList(_current?.Name);
                return;
            }
            RenameGroup(group, next);
        }
        box.KeyDown += (_, e) =>
        {
            // Enter で確定、Esc で取り消す。
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Commit(true);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Commit(false);
            }
        };
        box.LostFocus += (_, _) => Commit(true);
        box.AttachedToVisualTree += (_, _) => { box.Focus(); box.SelectAll(); };
    }

    internal void RenameGroup(string previous, string next)
    {
        int index = _groups.IndexOf(previous);
        // 見つからないグループ名では何もしない。
        if (index < 0)
        {
            return;
        }
        _groups[index] = next;
        foreach (var item in _groupOf.Where(pair => pair.Value == previous).Select(pair => pair.Key).ToArray())
        {
            _groupOf[item] = next;
        }
        // 折りたたみの状態も新しい名前へ引き継ぐ。
        if (_collapsed.Remove(previous))
        {
            _collapsed.Add(next);
        }
        RefreshList(_current?.Name);
        MarkChanged();
    }

    private void RemoveGroup(string group)
    {
        _groups.Remove(group);
        _collapsed.Remove(group);
        ApplyLanes(Lanes());
        RefreshList(_current?.Name);
        MarkChanged();
    }

    private void MoveGroup(string group, int offset)
    {
        int index = _groups.IndexOf(group);
        int target = index + offset;
        // 先頭より前、末尾より後ろへは動かさない。
        if (index < 0 || target < 0 || target >= _groups.Count)
        {
            return;
        }
        _groups.RemoveAt(index);
        _groups.Insert(target, group);
        ApplyLanes(Lanes());
        RefreshList(_current?.Name);
        MarkChanged();
    }

    /// @brief 選択中の定義を1つ上・下へ動かす。グループの端では隣のグループへ移す。
    internal void MoveSelected(int offset)
    {
        var item = _current;
        // 選択がないときは動かすものがない。
        if (item is null)
        {
            return;
        }
        var lanes = Lanes();
        string group = _groupOf.GetValueOrDefault(item) ?? Ungrouped;
        var lane = lanes[group];
        int index = lane.IndexOf(item);
        int target = index + offset;
        // 同じグループの中で動かせるときは、隣と入れ替える。
        if (target >= 0 && target < lane.Count)
        {
            lane.RemoveAt(index);
            lane.Insert(target, item);
        }
        else
        {
            var keys = lanes.Keys.Where(key => _groups.Count > 0 || key == Ungrouped).ToList();
            int next = keys.IndexOf(group) + offset;
            // 先頭のグループの先頭、末尾のグループの末尾では動かさない。
            if (next < 0 || next >= keys.Count)
            {
                return;
            }
            lane.RemoveAt(index);
            var into = lanes[keys[next]];
            // 上へ動かすときは前のグループの末尾、下へ動かすときは次のグループの先頭に入れる。
            into.Insert(offset < 0 ? into.Count : 0, item);
            _collapsed.Remove(keys[next]);
        }
        ApplyLanes(lanes);
        RefreshList(item.Name);
        _listRows.FirstOrDefault(row => ReferenceEquals(row.Item, item))?.Row.Focus();
        MarkChanged();
    }

    /// @brief 定義を指定グループへ移す。before を指定すると、その定義の直前に置く（null ならグループの末尾）。
    internal void MoveTo(MessageFormat item, string group, MessageFormat? before)
    {
        var lanes = Lanes();
        string from = _groupOf.GetValueOrDefault(item) ?? Ungrouped;
        // 移動先のグループが消えていれば何もしない。
        if (!lanes.TryGetValue(group, out var into) || ReferenceEquals(item, before))
        {
            return;
        }
        var order = _definitions.Select(entry => entry.Name).ToArray();
        lanes[from].Remove(item);
        int index = before is null ? -1 : into.IndexOf(before);
        into.Insert(index < 0 ? into.Count : index, item);
        ApplyLanes(lanes);
        _collapsed.Remove(group);
        bool changed = from != group || !order.SequenceEqual(_definitions.Select(entry => entry.Name));
        RefreshList(_current?.Name);
        // 同じ位置へ落としたときは未保存にしない。
        if (changed)
        {
            MarkChanged();
        }
    }

    private void OnListPointerMoved(object? sender, PointerEventArgs e)
    {
        // 左ボタンで定義をつかんでいないときは何もしない。
        if (_dragItem is null)
        {
            return;
        }
        var position = e.GetPosition(_listPanel);
        // 少し動かしてから並べ替えを始め、クリックでの選択と区別する。
        if (!_dragging && Math.Abs(position.Y - _dragStart.Y) < 6)
        {
            return;
        }
        _dragging = true;
        var target = _listRows.FirstOrDefault(row => row.Row.Bounds.Top <= position.Y && position.Y < row.Row.Bounds.Bottom)
            ?? (position.Y >= (_listRows.LastOrDefault()?.Row.Bounds.Bottom ?? 0) ? _listRows.LastOrDefault() : _listRows.FirstOrDefault());
        bool after = target is not null && position.Y > target.Row.Bounds.Top + target.Row.Bounds.Height / 2;
        ShowDropTarget(target, after);
    }

    private void ShowDropTarget(ListRow? target, bool after)
    {
        // 前の印を消してから、新しい落とし先に線を引く。
        if (_dropTarget is not null)
        {
            _dropTarget.Row.BorderThickness = new Thickness(0);
        }
        _dropTarget = target;
        _dropAfter = after;
        // 見出しへ落とすときは見出し全体を、定義へ落とすときは上か下に線を出す。
        if (target is null)
        {
            return;
        }
        target.Row.BorderThickness = target.Item is null ? new Thickness(2) : after ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0);
    }

    private void OnListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var item = _dragItem;
        var target = _dropTarget;
        bool after = _dropAfter;
        bool dragging = _dragging;
        EndDrag();
        // クリックだけのとき、または落とし先がないときは並べ替えない。
        if (item is null || !dragging || target is null)
        {
            return;
        }
        // 絞り込み中は一部しか見えず意図しない位置に入るため、並べ替えない。
        if ((_search.Text?.Trim() ?? "").Length > 0)
        {
            SetStatus("絞り込み中は並べ替えできません。絞り込みを消してからドラッグしてください。");
            return;
        }
        // グループ見出しへ落としたら、そのグループの先頭に入れる。
        if (target.Item is null)
        {
            var lane = Lanes()[target.Group ?? Ungrouped];
            MoveTo(item, target.Group ?? Ungrouped, lane.FirstOrDefault(entry => !ReferenceEquals(entry, item)));
            return;
        }
        string group = _groupOf.GetValueOrDefault(target.Item) ?? Ungrouped;
        var members = Lanes()[group].Where(entry => !ReferenceEquals(entry, item)).ToList();
        int index = members.IndexOf(target.Item) + (after ? 1 : 0);
        MoveTo(item, group, index < members.Count ? members[index] : null);
    }

    private void EndDrag()
    {
        ShowDropTarget(null, false);
        _dragItem = null;
        _dragging = false;
    }
}
