using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 元に戻す（Ctrl+Z）・やり直す（Ctrl+Y）。定義・識別条件・グループの全体を、編集のたびに控えておく。
internal sealed partial class MessageDefinitionView
{
    private const int UndoLimit = 100;
    // 確定するまで定義に反映しない入力欄の印。欄の中の Ctrl+Z は、欄自身の取り消しに任せる。
    private const string LocalUndoClass = "local-undo";
    // 同じ入力欄に続けて打った文字は、1 回の「元に戻す」でまとめて戻す。
    private static readonly TimeSpan UndoMergeWindow = TimeSpan.FromMilliseconds(800);

    /// @brief ある時点の編集内容。Key は内容の比較、Shape は構成（項目の数や種類）の比較に使う。
    private sealed record EditorState(
        MessageFormat[] Definitions, RuleDraft[] Rules, string[] Groups, string?[] GroupOf, string[] Retire, int Current, string Key, string Shape);

    private readonly List<EditorState> _undoStack = [], _redoStack = [];
    private readonly Button _undoButton = new() { IsEnabled = false };
    private readonly Button _redoButton = new() { IsEnabled = false };
    private EditorState? _present;
    private string _savedKey = "";
    private DateTime _undoStamp;
    // 直前の編集をした入力欄。別の欄やボタンでの編集は、まとめずに 1 回分として控える。
    private object? _undoSite;

    private void ConfigureUndo()
    {
        SetCommandGlyph(_undoButton, "元に戻す", "M6,2 L1,7 L6,12 L6,8 H9 C12,8 14,10 14,14 C16,10 13,6 9,6 H6 Z");
        SetCommandGlyph(_redoButton, "やり直す", "M10,2 L15,7 L10,12 L10,8 H7 C4,8 2,10 2,14 C0,10 3,6 7,6 H10 Z");
        AutomationProperties.SetAutomationId(_undoButton, "MessageDefinitionUndo");
        AutomationProperties.SetAutomationId(_redoButton, "MessageDefinitionRedo");
        ToolTip.SetTip(_undoButton, "直前の編集を元に戻します（Ctrl+Z）。項目・識別条件・一覧の並びの変更が対象です。");
        ToolTip.SetTip(_redoButton, "元に戻した編集をやり直します（Ctrl+Y）。");
        _undoButton.Click += (_, _) => Undo();
        _redoButton.Click += (_, _) => Redo();
        foreach (var box in new[] { _search, _name, _stripName, _stripJapanese, _stripSize })
        {
            box.Classes.Add(LocalUndoClass);
        }
    }

    private EditorState CaptureState()
    {
        string?[] groupOf = _definitions.Select(item => _groupOf.GetValueOrDefault(item)).ToArray();
        string layout = string.Join("\n", _groups) + "\u0001" + string.Join("\n", groupOf) + "\u0001" + string.Join("\n", _retireOnSave);
        string key = string.Join("\n", _definitions.Select(Fingerprint)) + "\u0001" + string.Join("\n", _rules.Select(rule => rule.Key)) + "\u0001" + layout;
        string shape = string.Join("\n", _definitions.Select(item => (item.IsStructure ? "S" : "M") + string.Join(",", item.Fields.Select(field =>
            field.Kind + (string.IsNullOrEmpty(field.WhenField) ? "" : "?") + field.Role)))) + "\u0001" + _rules.Count + "\u0001" + layout;
        return new(_definitions.Select(MessageLibrary.Copy).ToArray(), _rules.Select(rule => rule.Clone()).ToArray(), [.. _groups], groupOf,
            [.. _retireOnSave], _current is null ? -1 : _definitions.IndexOf(_current), key, shape);
    }

    /// @brief 読み込み直後の内容を基準にし、それより前へは戻せないようにする。
    private void ResetUndo()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        _present = CaptureState();
        UpdateUndoButtons();
    }

    /// @brief 編集のあとに呼ぶ。内容が変わっていれば、変わる前の内容を「元に戻す」先として控える。source は編集した画面。
    private void RecordUndo(MessageDefinitionView source)
    {
        var now = CaptureState();
        // 基準がまだないとき（読み込み前）は、いまの内容を基準にする。
        if (_present is null)
        {
            _present = now;
            return;
        }
        // 内容が変わっていなければ控えない。
        if (now.Key == _present.Key)
        {
            return;
        }
        // 同じ入力欄への文字の入力が短い間隔で続くときだけ、まとめて 1 回分にする。
        object? site = TopLevel.GetTopLevel(source)?.FocusManager?.GetFocusedElement() as TextBox;
        bool merge = _undoStack.Count > 0 && site is not null && ReferenceEquals(site, _undoSite) && now.Shape == _present.Shape &&
            DateTime.UtcNow - _undoStamp < UndoMergeWindow;
        _undoSite = site;
        if (!merge)
        {
            _undoStack.Add(_present);
            // 古いものから捨てて、控える量を抑える。
            if (_undoStack.Count > UndoLimit)
            {
                _undoStack.RemoveAt(0);
            }
        }
        _present = now;
        _redoStack.Clear();
        _undoStamp = DateTime.UtcNow;
        UpdateUndoButtons();
    }

    /// @brief 未保存の印を立てずに行った追従（改名に合わせた参照の付け替えなど）を、いまの内容として控え直す。
    private void SyncUndo()
    {
        var root = Root;
        root._present = root.CaptureState();
        UpdateUndoButtons();
        // 追従で変わった内容を、同じ定義を出しているほかの画面にも反映する。
        foreach (var view in root.Views().Where(view => !ReferenceEquals(view, this)))
        {
            view.FollowSharedChange();
        }
    }

    /// @brief 元に戻す・やり直すのボタンを、定義を共有するすべての画面でそろえる（履歴は親の画面が持つ）。
    private void UpdateUndoButtons()
    {
        var root = Root;
        foreach (var view in root.Views())
        {
            view._undoButton.IsEnabled = root._undoStack.Count > 0 && !root._loading;
            view._redoButton.IsEnabled = root._redoStack.Count > 0 && !root._loading;
        }
    }

    internal void Undo() => Root.Step(Root._undoStack, Root._redoStack, "元に戻しました。", this);

    internal void Redo() => Root.Step(Root._redoStack, Root._undoStack, "やり直しました。", this);

    private void Step(List<EditorState> from, List<EditorState> to, string status, MessageDefinitionView source)
    {
        // 戻す先がない、または読み込み中は何もしない。
        if (from.Count == 0 || _present is null || _loading)
        {
            return;
        }
        EndInlineEdit(commit: false);
        // 別ウィンドウから操作したときは、その画面で入力中だった名前も確定せずに閉じる。
        if (!ReferenceEquals(source, this))
        {
            source.EndInlineEdit(commit: false);
        }
        // 開いている中身や入力中の表の欄は、戻したあとに同じ場所で開き直す。
        int detail = _detailRow is { } open && _current is { } shown ? shown.Fields.IndexOf(open.Field) : -1;
        var cell = FocusedCell();
        CloseDetail();
        to.Add(_present);
        _present = from[^1];
        from.RemoveAt(from.Count - 1);
        // 次の入力を、戻した内容とまとめないようにする。
        _undoStamp = default;
        _undoSite = null;
        var before = _current is null ? -1 : _definitions.IndexOf(_current);
        ApplyState(_present);
        RestoreEditingPlace(before, detail, cell);
        SetStatus(status);
        // 別ウィンドウから操作したときは、その画面にも結果を出し、続けてキーで操作できるようにする。
        if (!ReferenceEquals(source, this) && Views().Contains(source))
        {
            source.SetStatus(status);
            source.FocusForKeys();
        }
        AppLog.Debug("message_definitions.undo", $"undo={_undoStack.Count} redo={_redoStack.Count}");
    }

    /// @brief 控えておいた内容を画面に戻す。選んでいた定義と図の項目は、同じ位置のものを選び直す。
    private void ApplyState(EditorState state)
    {
        int definition = _current is null ? -1 : _definitions.IndexOf(_current);
        int field = _current is null || _diagramSelected is null ? -1 : _current.Fields.IndexOf(_diagramSelected);
        var places = DetachedPlaces();
        int count = _definitions.Count;
        _definitions.Clear();
        _definitions.AddRange(state.Definitions.Select(MessageLibrary.Copy));
        _rules.Clear();
        _rules.AddRange(state.Rules.Select(rule => rule.Clone()));
        _groups.Clear();
        _groups.AddRange(state.Groups);
        _groupOf.Clear();
        for (int i = 0; i < _definitions.Count; i++)
        {
            // グループに入っている定義だけ、所属を戻す。
            if (state.GroupOf[i] is { } group)
            {
                _groupOf[_definitions[i]] = group;
            }
        }
        _retireOnSave.Clear();
        _retireOnSave.AddRange(state.Retire);
        // 編集していた定義が残っていればそれを、なければその時点で選んでいた定義を開く。
        int target = definition >= 0 && definition < _definitions.Count ? definition : state.Current;
        string? name = target >= 0 && target < _definitions.Count ? _definitions[target].Name : null;
        _current = null;
        _diagramSelected = null;
        _search.Text = "";
        RefreshList(name);
        _dirty = state.Key != _savedKey;
        // 定義は控えから作り直した別の実体になるため、別ウィンドウは同じ定義を開き直す。
        RestoreDetached(places, sameCount: count == _definitions.Count);
        NotifyDirty();
        Revalidate();
        UpdateUndoButtons();
        // 同じ定義を開き直したときは、図で選んでいた項目も選び直す。
        if (target == definition && _current is { } current && field >= 0 && field < current.Fields.Count)
        {
            SelectDiagramField(current.Fields[field]);
        }
        FocusForKeys();
    }

    /// @brief 入力欄を作り直すとフォーカスが外れるため、続けて Ctrl+Z・Ctrl+Y を押せる場所へ移す。
    private void FocusForKeys()
    {
        if (ReferenceEquals(_tabs.SelectedItem, _diagramTab))
        {
            _diagram.Focus();
        }
        else
        {
            Focus();
        }
    }

    /// @brief フォーカスのある表の入力欄を「何番目の項目の、何番目の欄か」で返す。表の欄でなければ null。
    private (int Field, int Cell)? FocusedCell()
    {
        // 選択がないときは、表に行がない。
        if (_current is null)
        {
            return null;
        }
        foreach (var row in _rows)
        {
            int cell = Array.FindIndex(row.Cells, control => control.IsFocused);
            // フォーカスのある欄を見つけたら、項目の位置と組にして返す。
            if (cell >= 0)
            {
                return (_current.Fields.IndexOf(row.Field), cell);
            }
        }
        return null;
    }

    /// @brief 元に戻す・やり直すの前に編集していた場所（図の中身・表の欄）を、同じ定義が開いていれば開き直す。
    private void RestoreEditingPlace(int definition, int detail, (int Field, int Cell)? cell)
    {
        // 別の定義に切り替わったときは、同じ場所がない。
        if (_current is not { } current || _definitions.IndexOf(current) != definition)
        {
            return;
        }
        if (detail >= 0 && detail < current.Fields.Count && ReferenceEquals(_tabs.SelectedItem, _diagramTab))
        {
            OpenDetail(current.Fields[detail]);
            return;
        }
        // 表の欄で入力していたときは、同じ欄に戻して続けて入力できるようにする。
        if (cell is { } place && place.Field >= 0 && place.Field < current.Fields.Count &&
            _rows.FirstOrDefault(row => ReferenceEquals(row.Field, current.Fields[place.Field])) is { } target && target.Cells[place.Cell].IsVisible)
        {
            target.Cells[place.Cell].Focus();
            // 文字の欄では、入力位置を末尾に置く。
            if (target.Cells[place.Cell] is TextBox box)
            {
                box.CaretIndex = box.Text?.Length ?? 0;
            }
        }
    }

    /// @brief Ctrl+Z・Ctrl+Y（Ctrl+Shift+Z）を処理する。処理したとき true。
    private bool HandleUndoKey(KeyEventArgs e)
    {
        bool undo = e.Key == Key.Z && e.KeyModifiers == KeyModifiers.Control;
        bool redo = (e.Key == Key.Y && e.KeyModifiers == KeyModifiers.Control) ||
            (e.Key == Key.Z && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift));
        // ほかのキーは入力欄に渡す。確定前の入力欄では、欄の中の取り消しに任せる。
        if ((!undo && !redo) || (e.Source is TextBox box && box.Classes.Contains(LocalUndoClass)))
        {
            return false;
        }
        if (undo)
        {
            Undo();
        }
        else
        {
            Redo();
        }
        return true;
    }
}
