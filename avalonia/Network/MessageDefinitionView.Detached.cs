using Avalonia;
using Avalonia.Controls;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 定義 1 件だけを出す「別ウィンドウ」。メッセージと共通型を並べて編集できるようにする。
/// 別ウィンドウの部品は、親の画面と同じ定義の一覧をそのまま使う。編集の記録（元に戻す）・未保存の印・保存は親の画面が受け持ち、
/// どの画面で変えても、同じ定義を出しているほかの画面に反映する。
internal sealed partial class MessageDefinitionView
{
    // 別ウィンドウの部品のときだけ、定義を持っている親の画面を指す。
    private readonly MessageDefinitionView? _owner;
    // 親の画面が開いている別ウィンドウの部品。
    private readonly List<MessageDefinitionView> _detached = [];
    // 画面に出した時点の内容。ほかの画面の編集で変わったときだけ、編集欄を作り直す。
    private string _shownKey = "";

    private MessageDefinitionView Root => _owner ?? this;

    /// @brief 定義 1 件だけを出す別ウィンドウの部品か。
    internal bool IsDetached => _owner is not null;

    /// @brief 別ウィンドウのタイトルに出す定義の名前。親の画面では null。
    internal string? Caption => _owner is null || _current is null ? null : LabelOf(_current);

    /// @brief タイトルに出す名前が変わったときに通知する。
    internal event Action? CaptionChanged;

    /// @brief 出している定義がなくなったなど、ウィンドウを閉じるべきときに通知する。
    internal event Action? CloseRequested;

    /// @brief 開いている別ウィンドウの部品（試験と、親の画面を閉じるときに使う）。
    internal IReadOnlyList<MessageDefinitionView> DetachedViews => Root._detached;

    /// @brief 定義を共有している画面（親と、その別ウィンドウ）。途中で閉じても数え間違えないよう、写しを返す。
    private MessageDefinitionView[] Views() => [Root, .. Root._detached];

    private void NotifyDirty()
    {
        foreach (var view in Views())
        {
            view.DirtyChanged?.Invoke();
        }
    }

    /// @brief 別ウィンドウ用の見た目にする：一覧と、読み込み直し・取り込みを隠し、指定の定義を開く。
    private void ConfigureDetached(MessageFormat? shown)
    {
        _leftPane.IsVisible = false;
        _reload.IsVisible = false;
        _import.IsVisible = false;
        ShowDefinition(shown);
        UpdateUndoButtons();
    }

    /// @brief 定義を、その定義だけの別ウィンドウに開く。すでに開いていれば、そのウィンドウを前に出す。
    /// @return 開いた（または開いていた）別ウィンドウの部品。定義が一覧にないときは null。
    internal MessageDefinitionView? OpenDetached(MessageFormat format)
    {
        var root = Root;
        // 一覧にない定義（削除済みなど）は開けない。
        if (!root._definitions.Contains(format))
        {
            return null;
        }
        // 同じ定義のウィンドウを二重に開かず、開いているものを前に出す。
        if (root._detached.FirstOrDefault(view => !view._isBeside && ReferenceEquals(view._current, format)) is { } open)
        {
            open._tabs.SelectedItem = InDiagram ? open._diagramTab : open._fieldsTab;
            (TopLevel.GetTopLevel(open) as Window)?.Activate();
            return open;
        }
        var view = new MessageDefinitionView(root._directory, root, format)
        {
            TranslationOptions = root.TranslationOptions,
            OpenTranslationSettings = root.OpenTranslationSettings,
            SaveTranslationOptions = root.SaveTranslationOptions
        };
        view._tabs.SelectedItem = InDiagram ? view._diagramTab : view._fieldsTab;
        root._detached.Add(view);
        // 共有する画面に加わってから、元に戻す・やり直すのボタンを親の履歴に合わせる。
        root.UpdateUndoButtons();
        var window = new MessageDefinitionWindow(view, ToolWindowCommands.None);
        window.Closed += (_, _) => root._detached.Remove(view);
        // 親の画面に重ならないよう、少しずつずらして開く。
        if (TopLevel.GetTopLevel(root) is Window host)
        {
            int step = 36 * (1 + (root._detached.Count - 1) % 6);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(host.Position.X + step, host.Position.Y + step);
        }
        window.Show();
        AppLog.Debug("message_definitions.detached", $"structure={format.IsStructure} open={root._detached.Count}");
        return view;
    }

    /// @brief 親の画面を閉じるときに、別ウィンドウをすべて閉じる。別ウィンドウの部品では何もしない。
    internal void CloseDefinitionWindows()
    {
        _definitionDock?.BeginShutdown();
        _definitionDock?.CloseWindows();
        // 別ウィンドウ自身は、定義を共有するほかの編集画面を閉じない。
        if (_owner is not null)
        {
            return;
        }
        foreach (var view in _detached.ToArray())
        {
            view.CloseRequested?.Invoke();
        }
    }

    /// @brief この画面に出している内容の指紋。開いている定義・埋め込める共通型・定義の名前・識別条件が変わると変わる。
    private string ViewKey()
    {
        // 何も開いていないときは、ほかの定義がどう変わっても表示は変わらない。
        if (_current is not { } current)
        {
            return "";
        }
        return Fingerprint(current) + "\u0001"
            + string.Join("\n", _definitions.Select(item => item.IsStructure ? Fingerprint(item) : item.Name)) + "\u0001"
            + string.Join("\n", _rules.Where(rule => rule.Message == current.Name).Select(rule => rule.Key));
    }

    /// @brief ほかの画面での編集を、この画面に反映する。出している定義がなくなったときは、別ウィンドウなら閉じる。
    private void FollowSharedChange()
    {
        bool gone = _current is not null && !_definitions.Contains(_current);
        // 別ウィンドウは、出す定義がなくなったら閉じる。
        if (gone && _owner is not null)
        {
            CloseRequested?.Invoke();
            return;
        }
        // 親の画面は、一覧の名前や並びを合わせる（選んでいた定義がなくなったときは、選択を外す）。
        if (_owner is null)
        {
            RefreshList(gone ? null : _current?.Name);
        }
        // 出している内容が変わっていなければ、編集欄を作り直さない。
        if (ViewKey() == _shownKey)
        {
            Revalidate();
            CaptionChanged?.Invoke();
            return;
        }
        Reopen(_current);
    }

    /// @brief 定義を開き直す。図で選んでいた項目は、同じ位置のものを選び直す。
    private void Reopen(MessageFormat? format)
    {
        int field = _current is null || _diagramSelected is null ? -1 : _current.Fields.IndexOf(_diagramSelected);
        ShowDefinition(format);
        // 同じ位置に項目があれば、選択を戻す。
        if (format is not null && field >= 0 && field < format.Fields.Count)
        {
            SelectDiagramField(format.Fields[field]);
        }
    }

    /// @brief 別ウィンドウが出している定義を、名前と位置で覚える。定義をまとめて入れ替える（元に戻す・読み込み直す・取り込む）前に呼ぶ。
    private (MessageDefinitionView View, string Name, int Index)[] DetachedPlaces() =>
        [.. _detached.Select(view => (view, view._current?.Name ?? "", view._current is null ? -1 : _definitions.IndexOf(view._current)))];

    /// @brief 定義を入れ替えたあと、別ウィンドウに同じ定義を開き直させる。見つからないウィンドウは閉じる。
    /// sameCount は、入れ替えの前後で定義の数が同じとき true（名前が見つからなければ、改名を戻したとみて同じ位置の定義を開く）。
    private void RestoreDetached((MessageDefinitionView View, string Name, int Index)[] places, bool sameCount)
    {
        foreach (var (view, name, index) in places)
        {
            var target = _definitions.FirstOrDefault(item => item.Name == name);
            // 名前が変わっただけなら、同じ位置にある（ほかのウィンドウが出していない）定義が、その定義にあたる。
            if (target is null && sameCount && index >= 0 && index < _definitions.Count && places.All(place => place.Name != _definitions[index].Name))
            {
                target = _definitions[index];
            }
            // 開き直す定義がないウィンドウは閉じる。
            if (target is null)
            {
                view.CloseRequested?.Invoke();
                continue;
            }
            view.Reopen(target);
            view.Revalidate();
        }
    }
}
