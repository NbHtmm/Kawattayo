using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 共有のメッセージ形式と通信マップの識別条件を編集する部品。ウィンドウ（MessageDefinitionWindow）や他の画面に置いて使う。
/// 通信マップ・通信模擬・TrafficNode は、ここで保存した形式を名前で参照する。
internal sealed partial class MessageDefinitionView : UserControl
{
    private readonly string _directory;
    private readonly List<MessageFormat> _definitions;
    private readonly List<RuleDraft> _rules;
    private readonly List<string> _retireOnSave;
    private readonly TextBox _search = new() { PlaceholderText = "名前・和名で絞り込み", MaxLength = 80 };
    private readonly Button _save, _reload, _import, _duplicate, _delete;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed, IsVisible = false };
    private readonly Control _editor;
    private readonly TextBlock _emptyHint = new()
    {
        Text = "左の一覧からメッセージを選ぶか、「＋メッセージ」で新しく作成してください。",
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16), Opacity = 0.75
    };
    private MessageFormat? _current;
    private bool _dirty, _loading, _loadFailed, _binding;
    private readonly Task _initialLoad;

    /// @brief 保存して他の画面が読み直すべきときに通知する。
    internal event Action? Saved;

    internal bool IsDirty => Root._dirty;

    /// @brief 未保存の状態が変わったときに通知する（置き場所のタイトルに印を付けるため）。
    internal event Action? DirtyChanged;

    /// @brief 確認画面やファイル選択の親にするウィンドウ。部品はウィンドウに置かれてから操作される。
    private Window Host => TopLevel.GetTopLevel(this) as Window
        ?? throw new InvalidOperationException("メッセージ定義の部品がウィンドウに置かれていません。");

    internal MessageDefinitionView(string directory) : this(directory, null, null)
    {
    }

    /// @brief owner を渡すと、owner と同じ定義を共有する「別ウィンドウ」用の部品になり、shown の定義だけを編集する。
    private MessageDefinitionView(string directory, MessageDefinitionView? owner, MessageFormat? shown, bool embedded = false)
    {
        _directory = directory;
        _owner = owner;
        _isBeside = embedded;
        // 別ウィンドウの部品は、親と同じ一覧をそのまま使う（どちらで変えても、同じ定義が変わる）。
        _definitions = owner?._definitions ?? [];
        _rules = owner?._rules ?? [];
        _retireOnSave = owner?._retireOnSave ?? [];
        _groups = owner?._groups ?? [];
        _groupOf = owner?._groupOf ?? new(ReferenceEqualityComparer.Instance);
        _save = Command("保存", "MessageDefinitionSave", () => _ = Save(), "保存（Ctrl+S）。通信マップと通信模擬は、次に定義を読み込んだときに反映します。");
        SetCommandGlyph(_save, "保存", "F0 M2,1 H11 L15,5 V15 H1 V1 Z M4,2 V6 H11 V2 Z M4,9 V14 H12 V9 Z");
        _save.Classes.Add("accent");
        _reload = Command("読み込み直す", "MessageDefinitionReload", () => _ = Reload(), "保存済みの定義を読み込み直します。");
        _import = Command("取り込み…", "MessageDefinitionImport", () => _ = PickImport(),
            "通信模擬の定義（.tlproto）、通信マップの登録（.tlcapture.json）、メッセージ定義（.tllibrary.json）から取り込みます。");
        var addMessage = Command("＋メッセージ", "MessageDefinitionAddMessage", () => AddDefinition(structure: false), "送受信するメッセージを追加します。");
        var addStructure = Command("＋共通型", "MessageDefinitionAddStructure", () => AddDefinition(structure: true),
            "複数のメッセージで使い回すヘッダなどの部品を追加します。メッセージの項目で種類を「共通型の埋め込み」にして選ぶと使えます（先頭の項目に選べば共通のヘッダになります）。");
        var addGroup = Command("＋グループ", "MessageDefinitionAddGroup", AddGroup, "一覧を分類するグループを追加します。定義はドラッグでグループへ移せます。");
        _duplicate = Command("複製", "MessageDefinitionDuplicate", Duplicate, "選んだ定義を別名で複製します。");
        _delete = Command("削除", "MessageDefinitionDelete", () => _ = DeleteCurrent(), "選んだ定義を削除します。");
        AutomationProperties.SetAutomationId(_search, "MessageDefinitionSearch");
        AutomationProperties.SetAutomationId(_listPanel, "MessageDefinitionList");
        AutomationProperties.SetAutomationId(_status, "MessageDefinitionStatus");
        AutomationProperties.SetAutomationId(_problem, "MessageDefinitionProblem");
        _search.TextChanged += (_, _) => RefreshList(_current?.Name);
        ConfigureList();

        var left = new DockPanel { Margin = new Thickness(10, 10, 4, 10), MinWidth = 180 };
        var listButtons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var button in new[] { addMessage, addStructure, addGroup, _duplicate, _delete })
        {
            button.Margin = new Thickness(0, 0, 4, 4);
            listButtons.Children.Add(button);
        }
        DockPanel.SetDock(_search, PanelDock.Top);
        DockPanel.SetDock(listButtons, PanelDock.Bottom);
        left.Children.Add(_search);
        left.Children.Add(listButtons);
        left.Children.Add(new ScrollViewer
        {
            Margin = new Thickness(0, 6, 0, 0), Content = _listPanel,
            Background = Brushes.Transparent, ContextMenu = new ContextMenu { Items = { NewDefinitionMenu() } }
        });

        _editor = BuildEditor();
        _editor.IsVisible = false;
        var right = new Panel { Children = { _emptyHint, _editor } };
        _leftPane = left;
        var body = BuildDefinitionPanes(left, right);

        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        commands.Children.Add(_save);
        commands.Children.Add(_reload);
        commands.Children.Add(_import);
        commands.Children.Add(_undoButton);
        commands.Children.Add(_redoButton);
        var top = new DockPanel { Margin = new Thickness(10, 8, 10, 0) };
        DockPanel.SetDock(commands, PanelDock.Left);
        top.Children.Add(commands);
        _status.Margin = new Thickness(12, 0, 0, 0);
        top.Children.Add(_status);
        var bottom = new Border { Padding = new Thickness(10, 4, 10, 8), Child = _problem };
        var root = new DockPanel();
        DockPanel.SetDock(top, PanelDock.Top);
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(body);
        Content = root;

        // 元に戻したあとも続けてキー操作を受けられるように、部品そのものもフォーカスを持てるようにする。
        Focusable = true;
        ConfigureUndo();
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        // 別ウィンドウの部品は、読み込みをせず、親が持っている定義をそのまま開く。
        if (owner is not null)
        {
            _initialLoad = Task.CompletedTask;
            ConfigureDetached(shown);
            return;
        }
        _initialLoad = Reload();
    }

    /// @brief 起動時の読み込み完了を待つ（他の画面から特定の定義を開くときに使う）。
    internal Task Ready => _initialLoad;

    /// @brief 指定した名前の定義を選ぶ。見つからないときは何もしない。
    internal void SelectDefinition(string name)
    {
        string group = _definitions.FirstOrDefault(item => item.Name == name) is { } target
            ? _groupOf.GetValueOrDefault(target) ?? Ungrouped : Ungrouped;
        _collapsed.Remove(group);
        _search.Text = "";
        RefreshList(name);
    }

    private static Button Command(string label, string id, Action action, string tip)
    {
        var button = new Button { Content = label };
        AutomationProperties.SetAutomationId(button, id);
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    /// @brief 和名があれば「名前（和名）」、和名がない・名前と同じなら名前だけを返す。
    private static string DisplayName(MessageFormat format) => FieldLabel(format.Name, format.Names?.Japanese);

    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        // Ctrl+S は保存、Ctrl+Z・Ctrl+Y は元に戻す・やり直すに使い、他のキーは入力欄に渡す。
        if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            _ = Save();
        }
        else if (HandleUndoKey(e))
        {
            e.Handled = true;
        }
    }

    private static void SetCommandGlyph(Button button, string accessibleName, string drawing)
    {
        button.Content = new PathIcon
        {
            Data = Geometry.Parse(drawing), Width = 16, Height = 16, IsHitTestVisible = false
        };
        button.MinWidth = 34;
        AutomationProperties.SetName(button, accessibleName);
    }

    private void SetStatus(string text) => _status.Text = text;

    private void MarkChanged()
    {
        // 画面へ値を流し込んでいる間の変更通知は、利用者の編集として扱わない。
        if (_binding)
        {
            return;
        }
        Root.OnEdited(this);
    }

    /// @brief 編集を、定義を共有するすべての画面に反映する（親の画面で呼ぶ）。source は編集した画面。
    private void OnEdited(MessageDefinitionView source)
    {
        _dirty = true;
        RecordUndo(source);
        NotifyDirty();
        foreach (var view in Views())
        {
            // 編集した画面は入力中の欄を作り直さず、検証とプレビューだけを更新する。
            if (ReferenceEquals(view, source))
            {
                view.Revalidate();
                view.ShowPreview();
                view.RefreshDiagram();
                view._shownKey = view.ViewKey();
                continue;
            }
            view.FollowSharedChange();
        }
    }

    private void SetClean()
    {
        _dirty = false;
        // 保存・読み込みの時点の内容を覚え、元に戻してそこへ戻ったら未保存の印を消す。
        _present = CaptureState();
        _savedKey = _present.Key;
        UpdateUndoButtons();
        NotifyDirty();
        foreach (var view in Views())
        {
            view.Revalidate();
        }
    }

    private string UniqueName(string stem)
    {
        for (int i = 1; ; i++)
        {
            string name = stem + i;
            // 既存の名前と重ならない最初の番号を使う。
            if (_definitions.All(item => item.Name != name))
            {
                return name;
            }
        }
    }

    private void AddDefinition(bool structure, bool enumeration = false, string? destinationGroup = null)
    {
        var format = enumeration
            ? new MessageFormat { Name = UniqueName("enum"), IsStructure = true, IsEnum = true,
                Fields = [new() { Name = "Unknown", Bits = MessageCodec.MaxIntegerBits, Default = "0" }] }
            : structure
            ? new MessageFormat { Name = UniqueName("common"), IsStructure = true, Fields = [new() { Name = "kind", Bits = 8, IsHeader = true }] }
            : new MessageFormat
            {
                Name = UniqueName("message"),
                Fields = [new() { Name = "type", Bits = 8, IsHeader = true }, new() { Name = "data", Kind = "Hex", Bytes = 4 }]
            };
        string? group = destinationGroup ?? (_current is null ? null : _groupOf.GetValueOrDefault(_current));
        _collapsed.Remove(group ?? Ungrouped);
        PlaceNew(format, group);
        _search.Text = "";
        RefreshList(format.Name);
        MarkChanged();
        AppLog.Debug("message_definitions.added", $"structure={structure} count={_definitions.Count}");
    }

    private void Duplicate()
    {
        // 選択がないときは複製元がない。
        if (_current is null)
        {
            return;
        }
        if (_current.IsStructure && !_current.IsEnum)
        {
            if (ForkStructures(_current) is { } fork) OpenBeside(fork);
            return;
        }
        var copy = MessageLibrary.Copy(_current);
        copy.Name = UniqueName(_current.Name + "_");
        PlaceNew(copy, _groupOf.GetValueOrDefault(_current));
        RefreshList(copy.Name);
        MarkChanged();
    }

    /// @brief 新しい定義を、選択中の定義の直後（選択がなければ指定グループの末尾）に置く。
    private void PlaceNew(MessageFormat format, string? group)
    {
        // グループに入れるときは、一覧の並びを保つため所属を先に決める。
        if (group is not null)
        {
            _groupOf[format] = group;
        }
        var lanes = Lanes();
        var lane = lanes[group ?? ""];
        int index = _current is null ? -1 : lane.IndexOf(_current);
        lane.Insert(index < 0 ? lane.Count : index + 1, format);
        ApplyLanes(lanes);
    }

    private async Task DeleteCurrent()
    {
        var target = _current;
        // 選択がないときは削除するものがない。
        if (target is null)
        {
            return;
        }
        var users = _definitions.Where(item => item.Fields.Any(field => field.Structure == target.Name || field.EnumType == target.Name)).Select(item => item.Name).ToArray();
        int rules = _rules.Count(rule => rule.Message == target.Name);
        string detail = users.Length > 0 ? $"\n参照している定義：{string.Join("、", users)}（削除後は参照先を選び直してください）" : "";
        // 識別条件はメッセージと一緒でなければ意味がないため、まとめて消すことを伝える。
        if (rules > 0)
        {
            detail += $"\n通信マップの識別条件 {rules} 件も削除します。";
        }
        int choice = await ChoiceDialog.Show(Host, "定義の削除", $"「{target.Name}」を削除しますか？{detail}", "削除する", "やめる");
        // 削除を選ばなかったときは何も変えない。
        if (choice != 0)
        {
            return;
        }
        _definitions.Remove(target);
        _groupOf.Remove(target);
        _rules.RemoveAll(rule => rule.Message == target.Name);
        RefreshList(null);
        MarkChanged();
    }

    /// @brief 保存済みの定義を読み込む。壊れたファイルは空として扱わず、上書きを防ぐため保存を止める。
    private async Task Reload()
    {
        // 未保存の変更を黙って捨てない。
        if (_dirty && await ChoiceDialog.Show(Host, "読み込み直す", "保存していない変更を破棄して、保存済みの定義を読み込み直しますか？", "破棄して読み込む", "やめる") != 0)
        {
            return;
        }
        _loading = true;
        Revalidate();
        SetStatus("読み込み中…");
        string? keep = _current?.Name;
        var places = DetachedPlaces();
        try
        {
            var library = await Task.Run(() => MessageLibrary.Load(_directory));
            _definitions.Clear();
            _innerOpen.Clear();
            _definitions.AddRange(library.Definitions.Select(MessageLibrary.Copy));
            MigrateLengthValueRanges(_definitions);
            _rules.Clear();
            _rules.AddRange(library.Rules.Select(RuleDraft.From));
            LoadLayout(library);
            _retireOnSave.Clear();
            _loadFailed = false;
            _current = null;
            RefreshList(keep);
            SetStatus(_definitions.Count == 0
                ? "まだ定義がありません。「＋メッセージ」で作成するか、「取り込み…」で既存の定義を移してください。"
                : $"{_definitions.Count(item => !item.IsStructure)} 件のメッセージと {_definitions.Count(item => item.IsStructure)} 件の共通型を読み込みました。");
            AppLog.Debug("message_definitions.loaded", $"definitions={_definitions.Count} rules={_rules.Count}");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            _loadFailed = true;
            AppLog.Warning("message_definitions.load_failed", e);
            SetStatus($"保存済みの定義を読み込めませんでした：{e.Message}　上書きを防ぐため保存を止めています。"
                + $"「{MessageLibrary.FileName}」を直すか退避してから「読み込み直す」を押してください。");
        }
        finally
        {
            _loading = false;
            ResetUndo();
            SetClean();
            // 読み込み直した定義は別の実体になるため、別ウィンドウは同じ名前の定義を開き直す（なくなっていれば閉じる）。
            RestoreDetached(places, sameCount: false);
        }
    }

    /// @brief 入力内容を共有の定義として組み立てる。識別条件の入力誤りは InvalidDataException で返す。
    private MessageLibrary BuildLibrary() => new(_definitions, _rules.Select(rule => rule.ToRule()), BuildGroups());

    private readonly Dictionary<MessageFormat, string> _definitionProblems = new(ReferenceEqualityComparer.Instance);

    /// @brief 入力全体を検証し、問題があれば画面下に表示して保存を止める。
    private bool Revalidate()
    {
        _definitionProblems.Clear();
        var general = new List<string>();
        void Report(MessageFormat? item, string reason)
        {
            if (item is null)
                general.Add(reason);
            else
                _definitionProblems.TryAdd(item, reason);
        }
        var rules = new List<CaptureMessageRule>();
        foreach (var draft in _rules)
        {
            try { rules.Add(draft.ToRule()); }
            catch (InvalidDataException error)
            {
                Report(_definitions.FirstOrDefault(item => item.Name == draft.Message), error.Message);
            }
        }
        new MessageLibrary(_definitions, rules, BuildGroups()).Validate(Report);

        var problems = general.Concat(_definitionProblems.OrderBy(pair => !ReferenceEquals(pair.Key, _current))
            .Select(pair => $"「{DisplayName(pair.Key)}」：{pair.Value}")).ToArray();
        bool valid = problems.Length == 0;
        _problem.Text = valid ? "" : "保存できません：" + string.Join("　／　", problems.Take(3))
            + (problems.Length > 3 ? $"　ほか {problems.Length - 3} 件（一覧の ※ を確認）" : "");
        _problem.IsVisible = !valid;
        UpdateValidationMarkers();
        RefreshReferenceGraph();
        var root = Root;
        _save.IsEnabled = !root._loadFailed && !root._loading && root._dirty && valid;
        _reload.IsEnabled = !root._loading;
        _import.IsEnabled = !root._loading && !root._loadFailed;
        _duplicate.IsEnabled = _current is not null;
        _delete.IsEnabled = _current is not null;
        RefreshCheck();
        return valid;
    }

    /// @brief 保存する。取り込んだ登録ファイルは、識別条件が二重にならないよう名前を変えて残す。
    internal async Task<bool> Save()
    {
        // 別ウィンドウからの保存は、定義を持っている親の画面に任せ、結果だけをこの画面にも出す。
        if (_owner is { } owner)
        {
            bool saved = await owner.Save();
            SetStatus(owner._status.Text ?? "");
            return saved;
        }
        // 読み込みに失敗した定義を上書きしない。検証に通らない内容も保存しない。
        if (_loadFailed || _loading || !Revalidate())
        {
            return false;
        }
        var library = BuildLibrary();
        string[] retire = [.. _retireOnSave];
        try
        {
            string[] kept = await Task.Run(() =>
            {
                library.Save(_directory);
                return retire.Select(RetireRegistration).ToArray();
            });
            _retireOnSave.Clear();
            SetClean();
            string note = kept.Length > 0 ? $"　取り込んだ登録ファイルは {string.Join("、", kept.Select(Path.GetFileName))} として残しました。" : "";
            SetStatus($"{DateTime.Now:HH:mm:ss} に保存しました。通信マップと通信模擬は、次に定義を読み込んだときに反映します。{note}{WarningNote()}");
            AppLog.Info("message_definitions.saved");
            AppLog.Debug("message_definitions.saved", $"definitions={library.Definitions.Count} rules={library.Rules.Count} retired={kept.Length}");
            Saved?.Invoke();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Warning("message_definitions.save_failed", e);
            SetStatus("保存できませんでした：" + e.Message);
            return false;
        }
    }

    /// @brief 取り込み済みの登録ファイルを、照合の対象外になる名前へ変えて残す。
    private static string RetireRegistration(string path)
    {
        string target = path + ".imported";
        for (int i = 2; File.Exists(target); i++)
        {
            target = $"{path}.{i}.imported";
        }
        File.Move(path, target);
        return target;
    }

    private async Task PickImport()
    {
        var files = await Host.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "取り込む定義ファイル",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("メッセージ・通信模擬・通信マップの定義") { Patterns = ["*.tllibrary.json", "*.tlcapture.json", "*.tlproto", "*.json"] },
                FilePickerFileTypes.All
            ]
        });
        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        // 選択を取り消したときや、ローカルにないファイルは取り込まない。
        if (path is null)
        {
            return;
        }
        await ImportFile(path);
    }

    /// @brief ファイルの定義を取り込む。同じ名前で内容が違う定義は、上書きするかを利用者に選ばせる。
    internal async Task<bool> ImportFile(string path, Func<MessageLibraryConflict[], Task<IReadOnlySet<string>?>>? decide = null)
    {
        MessageLibrary incoming;
        try
        {
            incoming = await Task.Run(() => MessageLibrary.ReadFile(path));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            AppLog.Warning("message_definitions.import_failed", e);
            SetStatus($"「{Path.GetFileName(path)}」を取り込めませんでした：{e.Message}");
            return false;
        }
        var current = new MessageLibrary(_definitions, []);
        var groups = _definitions.Where(_groupOf.ContainsKey).ToDictionary(item => item.Name, item => _groupOf[item], StringComparer.Ordinal);
        current.Import(incoming.Definitions, out var conflicts);
        IReadOnlySet<string> replace = new HashSet<string>();
        // 内容の違う同名定義があるときだけ、どちらを残すかを尋ねる。
        if (conflicts.Length > 0)
        {
            var chosen = await (decide ?? (items => ConflictDialog.Show(Host, items)))(conflicts);
            // 取り込み自体をやめたときは何も変えない。
            if (chosen is null)
            {
                SetStatus("取り込みをやめました。");
                return false;
            }
            replace = chosen;
        }
        var merged = current.Import(incoming.Definitions, out _, replace);
        var places = DetachedPlaces();
        _definitions.Clear();
        _definitions.AddRange(merged.Definitions);
        MigrateLengthValueRanges(_definitions);
        // 取り込みで定義を作り直したため、グループの所属を名前で付け直す。
        _groupOf.Clear();
        foreach (var item in _definitions.Where(item => groups.ContainsKey(item.Name)))
        {
            _groupOf[item] = groups[item.Name];
        }
        int added = 0;
        var known = _rules.Select(rule => rule.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var rule in incoming.Rules.Select(RuleDraft.From))
        {
            // 同じ識別条件を二重に登録すると、通信マップで候補が複数になるため1件にまとめる。
            if (known.Add(rule.Key))
            {
                _rules.Add(rule);
                added++;
            }
        }
        string note = "";
        // 定義フォルダーにある登録ファイルは、保存後に照合の対象から外して識別の重複を防ぐ。
        if (path.EndsWith(".tlcapture.json", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(_directory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            _retireOnSave.Add(path);
            note = "　保存すると、取り込んだ登録ファイルは重複しないよう「.imported」を付けて残します。";
        }
        _search.Text = "";
        RefreshList(incoming.Definitions.FirstOrDefault(item => !item.IsStructure)?.Name ?? _current?.Name);
        RestoreDetached(places, sameCount: false);
        MarkChanged();
        SetStatus($"「{Path.GetFileName(path)}」から {incoming.Definitions.Count} 件の定義と {added} 件の識別条件を取り込みました。"
            + $"内容の違う同名定義 {conflicts.Length} 件のうち {replace.Count} 件を上書きしました。保存すると反映します。{note}");
        AppLog.Debug("message_definitions.imported", $"definitions={incoming.Definitions.Count} rules={added} conflicts={conflicts.Length} replaced={replace.Count}");
        return true;
    }

    /// @brief 閉じる・終了する前に未保存の変更を確かめる。進めてよければ true を返す。
    /// leaving は「閉じる」「終了」など、ボタンに入れる操作名。
    internal async Task<bool> ConfirmLeave(string leaving)
    {
        // 未保存の変更がなければ、そのまま進めてよい。
        if (!_dirty)
        {
            return true;
        }
        int choice = await ChoiceDialog.Show(Host, "メッセージ定義", "メッセージ定義に保存していない変更があります。",
            $"保存して{leaving}", $"保存せずに{leaving}", "キャンセル");
        // 保存に失敗したとき、またはキャンセルしたときは進めない。
        return (choice == 0 && await Save()) || choice == 1;
    }

    /// @brief ボタンを選ばせる小さな確認画面。戻り値は押したボタンの番号で、閉じたときは -1。
    private static class ChoiceDialog
    {
#if KAWATTAYO_SMOKE
        internal static Func<string, int>? AnswerForSmoke;
#endif

        internal static async Task<int> Show(Window owner, string title, string message, params string[] choices)
        {
#if KAWATTAYO_SMOKE
            // 自動試験では画面を出さず、決めておいた答えを返す。
            if (AnswerForSmoke is { } answer)
            {
                return answer(message);
            }
#endif
            var dialog = new Window
            {
                Title = title, Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            for (int i = 0; i < choices.Length; i++)
            {
                int index = i;
                var button = new Button { Content = choices[i] };
                // 先頭の選択肢を既定の操作として強調する。
                if (i == 0)
                {
                    button.Classes.Add("accent");
                }
                button.Click += (_, _) => dialog.Close(index);
                buttons.Children.Add(button);
            }
            dialog.Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 14,
                Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, buttons }
            };
            return await dialog.ShowDialog<int?>(owner) ?? -1;
        }
    }

    /// @brief 同じ名前で内容が違う定義を並べ、取り込む側で上書きするものを選ばせる。
    private static class ConflictDialog
    {
        internal static async Task<IReadOnlySet<string>?> Show(Window owner, MessageLibraryConflict[] conflicts)
        {
            var dialog = new Window
            {
                Title = "同じ名前の定義があります", Width = 560, SizeToContent = SizeToContent.Height, MaxHeight = 640,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var checks = new List<(CheckBox Box, string Name)>();
            var list = new StackPanel { Spacing = 4 };
            foreach (var conflict in conflicts)
            {
                var box = new CheckBox
                {
                    Content = $"{conflict.Name}：共有 {conflict.Existing.Fields.Count} 項目 → 取り込み {conflict.Incoming.Fields.Count} 項目"
                };
                checks.Add((box, conflict.Name));
                list.Children.Add(box);
            }
            var ok = new Button { Content = "取り込む" };
            ok.Classes.Add("accent");
            ok.Click += (_, _) => dialog.Close(true);
            var cancel = new Button { Content = "やめる" };
            cancel.Click += (_, _) => dialog.Close(false);
            dialog.Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = "共有の定義と名前が同じで内容が違うものがあります。チェックした定義は取り込む側の内容で上書きし、"
                            + "チェックしない定義は共有の内容を残します。共有の定義を参照している画面すべてに影響します。"
                    },
                    new ScrollViewer { MaxHeight = 380, Content = list },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } }
                }
            };
            bool accepted = await dialog.ShowDialog<bool?>(owner) == true;
            // やめたときは null を返し、呼び出し側で何も変えない。
            if (!accepted)
            {
                return null;
            }
            return checks.Where(item => item.Box.IsChecked == true).Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
        }
    }
}
