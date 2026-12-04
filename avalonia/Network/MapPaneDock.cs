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

/// @brief ウィンドウ内の操作・データを保持したまま、表示部品だけを組み替える。
internal sealed class MapPaneDock
{
    private const string GraphPaneId = "Graph";
    private readonly DockControl _control = new() { InitializeFactory = true, InitializeLayout = false };
    private readonly Factory _factory = new();
    private readonly Dictionary<string, Tool> _tools;
    private readonly MapPaneNode _defaults;
    private bool _showGraphGrip;
    private bool _gripRefreshQueued;

    internal Control Control => _control;
    internal event Action<string>? PaneClosed;

    internal MapPaneDock(string automationId, (string Id, string Title, Control Content)[] panes,
        MapPaneNode defaults, MapPaneNode? saved)
    {
        _tools = panes.ToDictionary(pane => pane.Id, pane => CreateTool(pane.Id, pane.Title, pane.Content));
        _defaults = defaults;
        AutomationProperties.SetAutomationId(_control, automationId);
        _control.Factory = _factory;
        _factory.DockableClosed += (_, args) =>
        {
            if (args.Dockable?.Id is { } id)
            {
                PaneClosed?.Invoke(id);
            }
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
    private static Tool CreateTool(string id, string title, Control content)
    {
        Border? host = null;
        var tool = new Tool
        {
            Id = id, Title = title, CanClose = true, CanPin = false, CanFloat = false,
            AllowedDockOperations = DockOperationMask.All & ~DockOperationMask.Window
        };
        tool.Content = new Func<IServiceProvider, object>(_ =>
        {
            // 移動前のテンプレートが残っていても、同じ部品を二重に載せない。
            if (host is not null)
            {
                host.Child = null;
            }
            host = new Border { Child = content };
            return host;
        });
        return tool;
    }

    /// @brief 表示メニューはドックの現在の状態から作る。閉じても観測や再生は止めない。
    internal void SaveOnClose(Action save) => _factory.DockableClosed += (_, _) => save();

    internal Control BuildDisplayMenu(string prefix, Action closeMenu, Action save)
    {
        var menu = new StackPanel { Spacing = 4 };
        var shown = Snapshot();
        foreach (var tool in _tools.Values)
        {
            var open = new Button { Content = tool.Title, IsEnabled = !shown.Contains(tool.Id!) };
            AutomationProperties.SetAutomationId(open, prefix + "ShowPane" + tool.Id);
            open.Click += (_, _) =>
            {
                closeMenu();
                ShowAndActivate(tool.Id!);
                save();
            };
            menu.Children.Add(open);
        }
        AddGraphDisplayActions(menu, prefix, shown, closeMenu, save);
        var reset = new Button { Content = "配置を初期化" };
        AutomationProperties.SetAutomationId(reset, prefix + "ResetPanes");
        ToolTip.SetTip(reset, "パネルの配置と表示を既定に戻します。");
        reset.Click += (_, _) =>
        {
            closeMenu();
            Apply(null);
            // 初期配置に含まれないパネルは、個別に閉じた時と同じ後処理を行う。
            foreach (string id in _tools.Keys)
            {
                if (shown.Contains(id) && !_defaults.Contains(id))
                {
                    PaneClosed?.Invoke(id);
                }
            }
            save();
        };
        menu.Children.Add(reset);
        return menu;
    }

    /// @brief 単独の図では標準ヘッダーを省き、表示メニューに配置と閉じる操作を残す。
    private void AddGraphDisplayActions(StackPanel menu, string prefix, MapPaneNode shown, Action closeMenu, Action save)
    {
        // 図を閉じている場合は、ほかのパネルと同じ「表示する」操作だけを出す。
        if (!shown.Contains(GraphPaneId))
        {
            return;
        }

        var grip = new Button { Content = _showGraphGrip ? "図の見出しを隠す" : "図の見出しを表示（配置変更）" };
        AutomationProperties.SetAutomationId(grip, prefix + "ToggleGraphGrip");
        grip.Click += (_, _) =>
        {
            closeMenu();
            _showGraphGrip = !_showGraphGrip;
            RefreshGraphGrip();
        };
        var close = new Button { Content = "通信トポロジーを閉じる" };
        AutomationProperties.SetAutomationId(close, prefix + "HidePaneGraph");
        close.Click += (_, _) =>
        {
            closeMenu();
            SetShown(GraphPaneId, false);
            save();
        };
        menu.Children.Add(grip);
        menu.Children.Add(close);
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
        }, DispatcherPriority.Loaded);
    }

    private void RefreshGraphGrip()
    {
        // モードごとの現在のドックだけを操作する。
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

    internal bool IsShown(string id) => Snapshot().Contains(id);

    /// @brief 表示済みのパネルが他の部品の裏にある場合は、そのタブも選択する。
    internal void ShowAndActivate(string id)
    {
        SetShown(id, true);
        var tool = _tools[id];
        if (tool.Owner is IDock dock && dock.ActiveDockable != tool)
        {
            dock.ActiveDockable = tool;
        }
    }

    /// @brief 閉じた部品を独立した領域に戻し、それ以外の分割・タブ構成は維持する。
    internal void SetShown(string id, bool shown)
    {
        var current = Snapshot();
        // 変化がなければテンプレートの再生成や保存は行わない。
        if (current.Contains(id) == shown)
        {
            return;
        }
        // 閉じるときは Dock 側のタブ選択と分割の整理を利用する。
        if (!shown)
        {
            _factory.CloseDockable(_tools[id]);
            return;
        }
        var added = MapPaneNode.Tab(id);
        // すべて閉じた場合でもメニューから最初のパネルを戻せる。
        if (current.IsEmpty)
        {
            Apply(added);
            return;
        }
        Apply(MapPaneNode.Split("horizontal", current with { Weight = 0.72 }, added with { Weight = 0.28 }));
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
    }

    private IDock CreateDock(MapPaneNode node)
    {
        // タブグループと分割を分け、分割の中にはサイズ変更用の仕切りを挟む。
        if (node.Mode == "tabs")
        {
            var tools = node.Panes.Select(id => _tools[id]).ToArray();
            return new ToolDock
            {
                VisibleDockables = _factory.CreateList<IDockable>(tools),
                ActiveDockable = tools.FirstOrDefault(tool => tool.Id == node.Active) ?? tools.FirstOrDefault(),
                Proportion = node.Weight, IsCollapsable = tools.Length > 0, CanCloseLastDockable = true,
                CanClose = false, CanPin = false, CanFloat = false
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

    /// @brief 実行時オブジェクトを保存せず、順序・分割幅・選択タブだけ取り出す。
    internal MapPaneNode Snapshot() =>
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
