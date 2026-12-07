using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Styling;
using Avalonia.Threading;
using Dock.Avalonia.Controls;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using DockOrientation = Dock.Model.Core.Orientation;

namespace ShareFileWatch;

/// @brief ウィンドウ内の操作・データを保持したまま、表示部品だけを組み替える。部品は別ウィンドウにも出せる。
internal sealed class MapPaneDock
{
    private const string GraphPaneId = "Graph";
    private readonly DockControl _control = new() { InitializeFactory = true, InitializeLayout = false };
    private readonly Factory _factory;
    private readonly Dictionary<string, Tool> _tools;
    private readonly Dictionary<string, Control> _contents;
    private readonly MapPaneNode _defaults;
    private readonly bool _allowFloating;
    private bool _showGraphGrip;
    private bool _gripRefreshQueued;
    private bool _closingWindows;
    private MapPaneNode? _finalLayout;
    // 閉じた別ウィンドウのうち、利用者が閉じたのか親の終了に伴うのかをまだ判定していないパネル。
    private readonly HashSet<string> _pendingWindowPanes = new(StringComparer.Ordinal);
    // 直前まで別ウィンドウにあったパネル。ウィンドウが閉じた後に、どのパネルが消えたかを判定する。
    private HashSet<string> _knownFloating = new(StringComparer.Ordinal);
    private Action? _save;

    // アプリ内の別のドックへ、定義の編集状態を持ったまま抜け出さないようにする。
    private sealed class LocalPaneFactory(bool allowFloating) : Factory, IDockDropPolicy
    {
        public bool CanDrop(IDockable source, IDockable target, DockOperation operation) =>
            (operation != DockOperation.Window || allowFloating) &&
            ReferenceEquals(source.Factory, this) && ReferenceEquals(target.Factory, this);
    }

    internal Control Control => _control;
    internal event Action<string>? PaneClosed;

    internal MapPaneDock(string automationId, (string Id, string Title, Control Content)[] panes,
        MapPaneNode defaults, MapPaneNode? saved, bool allowFloating = true, bool restrictToWorkspace = false)
    {
        _allowFloating = allowFloating;
        _factory = restrictToWorkspace || !allowFloating ? new LocalPaneFactory(allowFloating) : new Factory();
        _tools = panes.ToDictionary(pane => pane.Id, pane => CreateTool(pane.Id, pane.Title, pane.Content, allowFloating));
        _contents = panes.ToDictionary(pane => pane.Id, pane => pane.Content);
        _defaults = defaults;
        AutomationProperties.SetAutomationId(_control, automationId);
        _control.Factory = _factory;
        _factory.DockableClosed += (_, args) =>
        {
            if (args.Dockable?.Id is { } id)
            {
                // 見出しの×で閉じたパネルは、ウィンドウが閉じたときに重ねて閉じた扱いにしない。
                _knownFloating.Remove(id);
                PaneClosed?.Invoke(id);
            }
        };
        // 別ウィンドウの開閉は、メニューとドラッグのどちらから起きたかを問わず調査用に残す。パネルIDは固定の内部名。
        _factory.WindowOpened += (_, args) =>
        {
            RememberFloating();
            // 定義の別ウィンドウでも、パネル見出しをウィンドウ移動ではなくドックのドラッグに使う。
            if (restrictToWorkspace && args.Window?.Host is HostWindow floating)
            {
                floating.ToolChromeControlsWholeWindow = false;
            }
            AppLog.Debug("map.pane.window_opened",
                $"dock={automationId} panes={string.Join(",", args.Window?.Layout is { } layout ? ToolIds(layout) : [])} windows={Windows().Count}");
        };
        // Dock はウィンドウを一覧から外し、中身を外してから閉じる通知を出すことがあるため、
        // 通知の中身ではなく、直前まで別ウィンドウにあったパネルの記録から判定する。
        _factory.WindowClosing += (_, _) => OnWindowClosed();
        _factory.WindowClosed += (_, _) =>
        {
            AppLog.Debug("map.pane.window_closed", $"dock={automationId} by_app={_closingWindows} windows={Windows().Count}");
            OnWindowClosed();
        };
        // Dock の移動でグループの順番・個数が変わった後は、図専用かどうかを判定し直す。
        _factory.DockableAdded += (_, _) => QueueGraphGripRefresh();
        _factory.DockableRemoved += (_, _) => QueueGraphGripRefresh();
        _factory.DockableMoved += (_, _) => QueueGraphGripRefresh();
        _factory.DockableSwapped += (_, _) => QueueGraphGripRefresh();
        // Dock 標準の見出しにある閉じるボタンを使い、現在のタブを操作対象として識別する。
        _control.Styles.Add(new Style(s => s.Is<ToolChromeControl>().Template().OfType<Button>().Name("PART_CloseButton"))
        {
            Setters =
            {
                new Setter(AutomationProperties.AutomationIdProperty,
                    CompiledBinding.Create((IToolDock dock) => dock.ActiveDockable!.Id,
                        stringFormat: automationId + "Close{0}")),
                new Setter(AutomationProperties.NameProperty,
                    CompiledBinding.Create((IToolDock dock) => dock.ActiveDockable!.Title, stringFormat: "{0}を閉じる"))
            }
        });
        Apply(saved);
    }

    /// @brief テンプレート再生成時も部品の状態を残し、Avalonia の親はひとつに保つ。
    private static Tool CreateTool(string id, string title, Control content, bool allowFloating)
    {
        // 画面に表示中の入れ物。最後に表示されたものへ部品を載せる。
        var attached = new List<Border>();
        void Place()
        {
            // 表示中の入れ物がない間は、最後に載せた場所に置いたままにする。
            if (attached.LastOrDefault() is not { } target || ReferenceEquals(target.Child, content))
            {
                return;
            }
            if (content.Parent is Border previous)
            {
                previous.Child = null;
            }
            target.Child = content;
        }
        // 見出しのドラッグやメニューから、部品だけを別ウィンドウへ出せるようにする。
        var tool = new Tool { Id = id, Title = title, CanClose = true, CanPin = false, CanFloat = allowFloating };
        tool.Content = new Func<IServiceProvider, object>(_ =>
        {
            var host = new Border();
            // 別ウィンドウへ移すと、Dock は新旧の画面で入れ物を作り直す。表示された側へ部品を移す。
            host.AttachedToVisualTree += (_, _) =>
            {
                attached.Remove(host);
                attached.Add(host);
                Place();
            };
            host.DetachedFromVisualTree += (_, _) =>
            {
                attached.Remove(host);
                // 表示中の別の入れ物があれば、部品をそちらへ戻す。
                if (ReferenceEquals(host.Child, content))
                {
                    host.Child = null;
                    Place();
                }
            };
            // 表示中の入れ物に載っていなければ、表示される前でも新しい入れ物に載せておく。
            if (content.Parent is not Border current || !attached.Contains(current))
            {
                if (content.Parent is Border previous)
                {
                    previous.Child = null;
                }
                host.Child = content;
            }
            return host;
        });
        return tool;
    }

    /// @brief 閉じる・別ウィンドウを閉じるたびに配置を保存する。閉じても観測や再生は止めない。
    internal void SaveOnClose(Action save)
    {
        _save = save;
        _factory.DockableClosed += (_, _) => save();
    }

    /// @brief 表示メニューの一覧を一度だけ作る。開くたびに作り直すと、開いたメニューに項目が描画されないため、
    /// 開くときはチェックと表示状態だけを現在のドックに合わせる。
    internal MenuFlyout CreateDisplayMenu(string prefix, Action save)
    {
        var menu = new MenuFlyout();
        var showItems = new Dictionary<string, MenuItem>(StringComparer.Ordinal);
        var floatItems = new Dictionary<string, MenuItem>(StringComparer.Ordinal);
        foreach (var tool in _tools.Values)
        {
            string id = tool.Id!;
            var item = CheckItem(tool.Title!, prefix + "ShowPane" + id, false);
            item.Click += (_, _) =>
            {
                // 表示中なら閉じ、閉じていれば元の画面に戻す。
                if (IsShown(id))
                {
                    SetShown(id, false);
                }
                else
                {
                    ShowAndActivate(id);
                }
                save();
            };
            showItems.Add(id, item);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var windows = new MenuItem { Header = "別ウィンドウで開く" };
        AutomationProperties.SetAutomationId(windows, prefix + "PaneWindows");
        ToolTip.SetTip(windows, "チェックしたパネルを別ウィンドウで表示します。外すと元の画面に戻します。見出しを画面の外へドラッグしても別ウィンドウにできます。");
        foreach (var tool in _tools.Values)
        {
            string id = tool.Id!;
            var item = CheckItem(tool.Title!, prefix + "FloatPane" + id, false);
            item.Click += (_, _) =>
            {
                // 別ウィンドウのパネルは元の画面に戻し、それ以外は別ウィンドウへ出す。
                if (IsFloating(id))
                {
                    DockBack(id);
                }
                else
                {
                    Float(id);
                }
                save();
            };
            floatItems.Add(id, item);
            windows.Items.Add(item);
        }
        menu.Items.Add(windows);
        var grip = CheckItem("図の見出しを表示（配置変更）", prefix + "ToggleGraphGrip", false);
        grip.Click += (_, _) =>
        {
            _showGraphGrip = !_showGraphGrip;
            RefreshGraphGrip();
        };
        menu.Items.Add(grip);
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "配置を初期化" };
        AutomationProperties.SetAutomationId(reset, prefix + "ResetPanes");
        ToolTip.SetTip(reset, "パネルの配置と表示を既定に戻します。別ウィンドウのパネルも元の画面に戻します。");
        reset.Click += (_, _) => { ResetLayout(); save(); };
        menu.Items.Add(reset);
        menu.Opening += (_, _) =>
        {
            var shown = Snapshot();
            var separate = FloatingPanes();
            foreach (var (id, item) in showItems)
            {
                item.IsChecked = shown.Contains(id);
            }
            foreach (var (id, item) in floatItems)
            {
                item.IsChecked = separate.Contains(id);
            }
            // 図を閉じているか別ウィンドウにある場合は、本体の見出しを切り替える対象がない。
            grip.IsVisible = shown.Contains(GraphPaneId) && !separate.Contains(GraphPaneId);
            grip.IsChecked = _showGraphGrip;
        };
        return menu;
    }

    internal void ResetLayout()
    {
        var shown = Snapshot();
        CloseWindows();
        Apply(null);
        foreach (string id in _tools.Keys)
        {
            if (shown.Contains(id) && !_defaults.Contains(id)) PaneClosed?.Invoke(id);
        }
    }

    internal void SetPaneTitle(string id, string title) => _tools[id].Title = title;

    private static MenuItem CheckItem(string header, string automationId, bool isChecked)
    {
        var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = isChecked };
        AutomationProperties.SetAutomationId(item, automationId);
        return item;
    }

    private void QueueGraphGripRefresh()
    {
        // ドックによる一連の移動を待ち、中間状態でヘッダーを切り替えない。
        if (_gripRefreshQueued)
        {
            return;
        }
        _gripRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _gripRefreshQueued = false;
            RefreshGraphGrip();
            // ドラッグで別ウィンドウへ移したパネルも、閉じたときの判定に使えるよう記録する。
            if (!_closingWindows)
            {
                RememberFloating();
            }
        }, DispatcherPriority.Loaded);
    }

    private void RefreshGraphGrip()
    {
        // モードごとの現在のドックだけを操作する。別ウィンドウは見出しで動かすため常に表示する。
        if (_control.Layout is IDock root)
        {
            RefreshGraphGrip(root);
        }
    }

    private void RefreshGraphGrip(IDock dock)
    {
        var visible = dock.VisibleDockables ?? [];
        // 別のパネルとタブを共有する場合は、共通の見出し・切替操作を残す。
        if (dock is IToolDock tools)
        {
            bool singleGraph = visible.Count == 1 && visible[0].Id == GraphPaneId;
            tools.GripMode = singleGraph && !_showGraphGrip ? GripMode.Hidden : GripMode.Visible;
        }
        foreach (var child in visible.OfType<IDock>())
        {
            RefreshGraphGrip(child);
        }
    }

#if KAWATTAYO_SMOKE
    /// @brief 終了処理の試験の後で、同じ画面を使う後続の試験のために通常の状態へ戻す。
    internal void EndShutdownForSmoke()
    {
        _finalLayout = null;
        _closingWindows = false;
    }

    /// @brief Dock がドラッグ終了時に別ウィンドウ化を許すかを、実際の判定と同じ規則で調べる。
    /// 見出しのドラッグはパネルだけでなく、パネルを収めたグループを動かすこともあるため両方を調べる。
    internal string[] PanesBlockedFromDragFloatForSmoke()
    {
        static bool Blocked(IDockable dockable) =>
            !Dock.Model.DockCapabilityResolver.IsEnabled(dockable, DockCapability.Float,
                Dock.Model.DockCapabilityResolver.ResolveOperationDock(dockable)) ||
            !Dock.Model.DockCapabilityResolver.IsEnabled(dockable, DockCapability.Drag,
                Dock.Model.DockCapabilityResolver.ResolveOperationDock(dockable));
        var groups = _control.Layout is IDock root ? Groups(root) : [];
        return [.. _tools.Values.Where(Blocked).Select(tool => tool.Id!)
            .Concat(groups.Where(Blocked).Select(group => "group:" + string.Join("+", ToolIds(group))))];
    }

    private static IEnumerable<IToolDock> Groups(IDock dock) =>
        (dock is IToolDock tools ? new[] { tools } : [])
            .Concat((dock.VisibleDockables ?? []).OfType<IDock>().SelectMany(Groups));
#endif

    internal bool IsShown(string id) => Snapshot().Contains(id);

    internal bool IsFloating(string id) => FloatingPanes().Contains(id);

    internal Control PaneContent(string id) => _contents[id];

    internal Window[] FloatingWindowHosts() => [.. Windows().Select(window => window.Host).OfType<Window>()];

    /// @brief 表示済みのパネルが他の部品の裏や別ウィンドウにある場合は、そのタブとウィンドウを前に出す。
    internal void ShowAndActivate(string id)
    {
        SetShown(id, true);
        var tool = _tools[id];
        if (tool.Owner is IDock dock && dock.ActiveDockable != tool)
        {
            dock.ActiveDockable = tool;
        }
        // 別ウィンドウにある場合は、そのウィンドウを前面に出す。
        if (WindowOf(id)?.Host is Window window)
        {
            window.Activate();
        }
    }

    /// @brief 閉じた部品を独立した領域に戻し、それ以外の分割・タブ構成と別ウィンドウは維持する。
    internal void SetShown(string id, bool shown)
    {
        // 変化がなければテンプレートの再生成や保存は行わない。
        if (IsShown(id) == shown)
        {
            return;
        }
        // 閉じるときは Dock 側のタブ選択と分割の整理を利用する。別ウィンドウでも同じ。
        if (!shown)
        {
            _factory.CloseDockable(_tools[id]);
            return;
        }
        var main = MainLayout();
        // 別ウィンドウがなければ、保存形式から本体を組み直す。
        if (Windows().Count == 0)
        {
            var added = MapPaneNode.Tab(id);
            Apply(main.IsEmpty ? added :
                MapPaneNode.Split("horizontal", main with { Weight = 0.72 }, added with { Weight = 0.28 }));
            return;
        }
        // 別ウィンドウを残したまま、本体の右側へ加える。組み直すと別ウィンドウが外れるため。
        AddToMain(id, main.IsEmpty);
    }

    private void AddToMain(string id, bool mainEmpty)
    {
        var root = (IRootDock)_control.Layout!;
        var tool = _tools[id];
        var added = new ToolDock
        {
            VisibleDockables = _factory.CreateList<IDockable>(tool), ActiveDockable = tool,
            Proportion = 0.28, IsCollapsable = true, CanCloseLastDockable = true,
            CanClose = false, CanPin = false, CanFloat = _allowFloating
        };
        // 本体が空のときは、新しいグループを本体の唯一の部品にする。
        if (mainEmpty || root.ActiveDockable is not IDock content)
        {
            added.Proportion = double.NaN;
            var list = root.VisibleDockables ?? _factory.CreateList<IDockable>();
            list.Clear();
            root.VisibleDockables = list;
            _factory.AddDockable(root, added);
            _factory.InitDockable(added, root);
            root.DefaultDockable = added;
            root.ActiveDockable = added;
            RefreshGraphGrip(root);
            return;
        }
        _factory.SplitToDock(content, added, DockOperation.Right);
        RefreshGraphGrip(root);
    }

    /// @brief 本体にあるパネルを別ウィンドウへ出す。閉じているパネルは表示してから出す。
    internal void Float(string id)
    {
        // 既に別ウィンドウにあるなら、そのウィンドウを前に出すだけにする。
        if (IsFloating(id))
        {
            ShowAndActivate(id);
            return;
        }
        SetShown(id, true);
        _factory.FloatDockable(_tools[id]);
        QueueGraphGripRefresh();
        RememberFloating();
    }

    /// @brief 別ウィンドウのパネルを本体の右側に戻し、空になったウィンドウは閉じる。
    internal void DockBack(string id)
    {
        // 別ウィンドウにないパネルは、閉じていれば本体に表示するだけにする。
        if (WindowOf(id) is not { } window)
        {
            SetShown(id, true);
            return;
        }
        _closingWindows = true;
        try
        {
            _factory.RemoveDockable(_tools[id], collapse: true);
            // 残りのパネルがないウィンドウは閉じる。ほかのパネルがあれば残す。
            if (window.Layout is not { } layout || !ToolIds(layout).Any())
            {
                CloseWindow(window);
            }
        }
        finally { _closingWindows = false; }
        SetShown(id, true);
        RememberFloating();
    }

    /// @brief 画面の切り替えで、表示していない側の別ウィンドウを隠す。閉じないので配置と部品は残る。
    internal void SetWindowsVisible(bool visible)
    {
        foreach (var dockWindow in Windows())
        {
            // 前面のモードのウィンドウだけを表示する。
            if (dockWindow.Host is not Window window || window.IsVisible == visible)
            {
                continue;
            }
            if (visible)
            {
                window.Show();
            }
            else
            {
                window.Hide();
            }
        }
    }

    /// @brief 親ウィンドウを閉じる前に呼ぶ。別ウィンドウの配置を本体側に含めた状態で保存できるようにする。
    internal void BeginShutdown()
    {
        _finalLayout ??= Snapshot();
        _closingWindows = true;
        _pendingWindowPanes.Clear();
    }

    /// @brief 親ウィンドウを閉じた後に残った別ウィンドウを閉じる。
    internal void CloseWindows()
    {
        bool closing = _closingWindows;
        _closingWindows = true;
        try
        {
            foreach (var window in Windows().ToArray())
            {
                CloseWindow(window);
            }
        }
        finally { _closingWindows = closing; }
        RememberFloating();
    }

    private void CloseWindow(IDockWindow window)
    {
        window.Exit();
        // ホストの終了で一覧から外れなかった場合も、閉じたウィンドウを残さない。
        if (Windows().Contains(window))
        {
            _factory.RemoveWindow(window);
        }
    }

    /// @brief 別ウィンドウの開閉後に、現在どのパネルが別ウィンドウにあるかを記録し直す。
    private void RememberFloating() => _knownFloating = FloatingPanes();

    /// @brief 利用者が別ウィンドウを閉じたら、中のパネルを閉じた扱いにして保存する。
    private void OnWindowClosed()
    {
        // 自分で閉じる場合と親ウィンドウの終了時は、閉じた扱いにも保存もしない。
        if (_closingWindows)
        {
            return;
        }
        // 直前まで別ウィンドウにあり、今は別ウィンドウにも本体にもないパネルが、閉じたウィンドウの中身。
        var main = MainLayout();
        var floating = FloatingPanes();
        string[] ids = [.. _knownFloating.Where(id => !floating.Contains(id) && !main.Contains(id))];
        _knownFloating = floating;
        if (ids.Length == 0)
        {
            return;
        }
        // 親ウィンドウを閉じると、Avalonia は親の終了処理より先に別ウィンドウを閉じる。
        // 親の終了が続くかどうかは同じ操作の後でしか分からないため、判定までは表示中として扱う。
        _pendingWindowPanes.UnionWith(ids);
        Dispatcher.UIThread.Post(() =>
        {
            _pendingWindowPanes.ExceptWith(ids);
            // 親の終了に伴って閉じた場合は、閉じた扱いにも保存もしない（終了時の配置に残す）。
            if (_closingWindows)
            {
                AppLog.Debug("map.pane.window_closed_with_owner", $"panes={string.Join(",", ids)}");
                return;
            }
            foreach (string id in ids)
            {
                // 同じパネルを別の場所へ移していた場合は閉じた扱いにしない。
                if (!IsShown(id))
                {
                    PaneClosed?.Invoke(id);
                }
            }
            _save?.Invoke();
        });
    }

    private IList<IDockWindow> Windows() =>
        (_control.Layout as IRootDock)?.Windows ?? (IList<IDockWindow>)[];

    private IDockWindow? WindowOf(string id) =>
        Windows().FirstOrDefault(window => window.Layout is { } layout && ToolIds(layout).Contains(id));

    private HashSet<string> FloatingPanes() => Windows()
        .SelectMany(window => window.Layout is { } layout ? ToolIds(layout) : [])
        .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> ToolIds(IDock dock)
    {
        foreach (var dockable in dock.VisibleDockables ?? [])
        {
            // タブの中身は部品、入れ子は分割として辿る。
            if (dockable is Tool { Id: { } id })
            {
                yield return id;
            }
            else if (dockable is IDock child)
            {
                foreach (string nested in ToolIds(child))
                {
                    yield return nested;
                }
            }
        }
    }

    private void Apply(MapPaneNode? saved)
    {
        var layout = saved ?? _defaults;
        // 不明なIDや重複のある設定は UI に渡さず、既定表示へ戻す。
        if (!layout.IsValid(_tools.Keys.ToHashSet(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal)))
        {
            layout = _defaults;
        }
        _control.Layout = null;
        var root = _factory.CreateRootDock();
        root.IsCollapsable = false;
        var content = CreateDock(layout);
        root.VisibleDockables = _factory.CreateList<IDockable>(content);
        root.DefaultDockable = content;
        root.ActiveDockable = content;
        _factory.InitLayout(root);
        _control.Layout = root;
        RefreshGraphGrip(root);
        RememberFloating();
    }

    private IDock CreateDock(MapPaneNode node)
    {
        // タブグループと分割を分け、分割の中にはサイズ変更用の仕切りを挟む。
        if (node.Mode == "tabs")
        {
            var tools = node.Panes.Select(id => _tools[id]).ToArray();
            // 見出しをドラッグすると Dock はグループごと動かすため、グループも別ウィンドウへ出せるようにする。
            return new ToolDock
            {
                VisibleDockables = _factory.CreateList<IDockable>(tools),
                ActiveDockable = tools.FirstOrDefault(tool => tool.Id == node.Active) ?? tools.FirstOrDefault(),
                Proportion = node.Weight, IsCollapsable = tools.Length > 0, CanCloseLastDockable = true,
                CanClose = false, CanPin = false, CanFloat = _allowFloating
            };
        }
        var children = _factory.CreateList<IDockable>();
        foreach (var branch in node.Children)
        {
            if (children.Count > 0)
            {
                children.Add(_factory.CreateProportionalDockSplitter());
            }
            children.Add(CreateDock(branch));
        }
        return new ProportionalDock
        {
            Orientation = node.Mode == "vertical" ? DockOrientation.Vertical : DockOrientation.Horizontal,
            VisibleDockables = children, ActiveDockable = children.FirstOrDefault(),
            Proportion = node.Weight, IsCollapsable = true
        };
    }

    /// @brief 保存用の配置。別ウィンドウの配置は保存せず、次回は本体の右側にタブでまとめて戻す。
    internal MapPaneNode Snapshot()
    {
        // 親ウィンドウの終了中は、別ウィンドウが閉じる前の状態を保存する。
        if (_finalLayout is { } final)
        {
            return final;
        }
        var main = MainLayout();
        var floating = FloatingPanes();
        floating.UnionWith(_pendingWindowPanes);
        string[] separate = [.. _tools.Keys.Where(id => floating.Contains(id) && !main.Contains(id))];
        if (separate.Length == 0)
        {
            return main;
        }
        var windows = MapPaneNode.Tab(separate);
        return main.IsEmpty ? windows :
            MapPaneNode.Split("horizontal", main with { Weight = 0.72 }, windows with { Weight = 0.28 });
    }

    /// @brief 実行時オブジェクトを保存せず、本体の順序・分割幅・選択タブだけ取り出す。
    private MapPaneNode MainLayout() =>
        _control.Layout is IDock root ? ReadDock(root) ?? MapPaneNode.Empty : MapPaneNode.Empty;

    private static MapPaneNode? ReadDock(IDock dock)
    {
        var visible = dock.VisibleDockables ?? [];
        double weight = double.IsFinite(dock.Proportion) && dock.Proportion > 0 ? dock.Proportion : 1;
        var ids = visible.OfType<Tool>().Select(tool => tool.Id!).ToArray();
        // タブの順番と選択を設定に残す。
        if (ids.Length > 0)
        {
            return new("tabs", weight, ids, dock.ActiveDockable?.Id, []);
        }
        var branches = visible.OfType<IDock>().Select(ReadDock).OfType<MapPaneNode>().ToArray();
        // 移動・閉じる操作で残った空のラッパーは保存しない。
        if (branches.Length < 2)
        {
            return branches.FirstOrDefault() is { } child ? child with { Weight = weight } : null;
        }
        var mode = dock is IProportionalDock { Orientation: DockOrientation.Vertical } ? "vertical" : "horizontal";
        double total = branches.Sum(branch => branch.Weight);
        return new(mode, weight, [], null, branches.Select(branch => branch with { Weight = branch.Weight / total }).ToArray());
    }
}
