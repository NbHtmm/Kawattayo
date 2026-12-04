using Avalonia.Automation;
using Avalonia.Controls;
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
    private readonly DockControl _control = new() { InitializeFactory = true, InitializeLayout = false };
    private readonly Factory _factory = new();
    private readonly Dictionary<string, Tool> _tools;
    private readonly MapPaneNode _defaults;

    internal Control Control => _control;

    internal MapPaneDock(string automationId, (string Id, string Title, Control Content)[] panes,
        MapPaneNode defaults, MapPaneNode? saved)
    {
        _tools = panes.ToDictionary(pane => pane.Id, pane => CreateTool(automationId, pane.Id, pane.Title, pane.Content));
        _defaults = defaults;
        AutomationProperties.SetAutomationId(_control, automationId);
        _control.Factory = _factory;
        Apply(saved);
    }

    /// @brief テンプレート再生成時も部品の状態を残し、Avalonia の親はひとつに保つ。
    private Tool CreateTool(string prefix, string id, string title, Control content)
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
            return BuildPaneContent(prefix, tool, host);
        });
        return tool;
    }

    /// @brief 単独表示でもタブ表示でも、現在のパネルを閉じるボタンを必ず出す。
    private Control BuildPaneContent(string prefix, Tool tool, Control content)
    {
        var close = new Button
        {
            Content = "×", Width = 27, Height = 24, MinHeight = 0,
            Padding = new Avalonia.Thickness(0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Classes = { "map-mock-action" }
        };
        AutomationProperties.SetAutomationId(close, prefix + "Close" + tool.Id);
        AutomationProperties.SetName(close, tool.Title + "を閉じる");
        ToolTip.SetTip(close, tool.Title + "を閉じる");
        close.Click += (_, _) => _factory.CloseDockable(tool);
        DockPanel.SetDock(close, PanelDock.Top);
        return new DockPanel { LastChildFill = true, Children = { close, content } };
    }
    /// @brief 表示メニューはドックの現在の状態から作る。閉じても観測や再生は止めない。
    internal Control BuildCommands(string prefix, Action save)
    {
        var show = new Button { Content = "パネルを表示 ▾" };
        AutomationProperties.SetAutomationId(show, prefix + "ShowPanes");
        var flyout = new Flyout();
        show.Flyout = flyout;
        flyout.Opening += (_, _) =>
        {
            var menu = new StackPanel { Spacing = 4 };
            foreach (var tool in _tools.Values)
            {
                var open = new Button { Content = tool.Title, IsEnabled = !IsShown(tool.Id!) };
                AutomationProperties.SetAutomationId(open, prefix + "ShowPane" + tool.Id);
                open.Click += (_, _) =>
                {
                    SetShown(tool.Id!, true);
                    flyout.Hide();
                    save();
                };
                menu.Children.Add(open);
            }
            flyout.Content = menu;
        };
        var reset = new Button { Content = "配置を初期化" };
        AutomationProperties.SetAutomationId(reset, prefix + "ResetPanes");
        ToolTip.SetTip(reset, "パネルの配置と表示を既定に戻します。");
        reset.Click += (_, _) =>
        {
            Apply(null);
            save();
        };
        _factory.DockableClosed += (_, _) => save();
        return new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 5,
            Children = { show, reset } };
    }

    internal bool IsShown(string id) => Snapshot().Contains(id);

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
