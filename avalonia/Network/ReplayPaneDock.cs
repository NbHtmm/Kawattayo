using Avalonia.Automation;
using Avalonia.Controls;
using Dock.Avalonia.Controls;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using DockOrientation = Dock.Model.Core.Orientation;

namespace ShareFileWatch;

/// @brief 再生画面内の二つのペインをドッキングし、再生状態とは別に配置だけを扱う。
internal sealed class ReplayPaneDock
{
    private const string Packets = "Packets";
    private const string Details = "Details";
    private readonly DockControl _control = new() { InitializeFactory = true, InitializeLayout = false };
    private readonly Factory _factory = new();
    private readonly Tool _packets;
    private readonly Tool _details;

    internal Control Control => _control;

    internal ReplayPaneDock(Control packets, Control details, MapReplayPaneLayout layout)
    {
        _packets = CreateTool(Packets, "パケット一覧", packets);
        _details = CreateTool(Details, "デコード・パケット詳細", details);
        AutomationProperties.SetAutomationId(_control, "MapReplayPaneDock");
        _control.Factory = _factory;
        Apply(layout);
    }

    /// @brief 既存の一覧と詳細を使い回し、タブを動かしても選択やデコード状態を失わない。
    private static Tool CreateTool(string id, string title, Control content)
    {
        Border? host = null;
        return new Tool
        {
            Id = id, Title = title, CanClose = false, CanPin = false, CanFloat = false,
            AllowedDockOperations = DockOperationMask.All & ~DockOperationMask.Window,
            Content = new Func<IServiceProvider, object>(_ =>
            {
                // ドッキング先でテンプレートが再生成される場合、元の親から外してから載せ替える。
                if (host is not null)
                {
                    host.Child = null;
                }
                host = new Border { Child = content };
                return host;
            })
        };
    }

    /// @brief 保存した分割方向・順番・選択タブを、実行時の部品に対応付ける。
    internal void Apply(MapReplayPaneLayout layout)
    {
        _control.Layout = null;
        Tool first = layout.DetailsFirst ? _details : _packets;
        Tool second = layout.DetailsFirst ? _packets : _details;
        var root = _factory.CreateRootDock();
        root.IsCollapsable = false;
        IDock content = layout.Mode == "tabs"
            ? CreateTabs(layout.DetailsActive ? _details : _packets, first, second)
            : CreateSplit(layout, first, second);
        root.VisibleDockables = _factory.CreateList<IDockable>(content);
        root.DefaultDockable = content;
        root.ActiveDockable = content;
        _factory.InitLayout(root);
        _control.Layout = root;
    }

    private ToolDock CreateTabs(Tool active, params Tool[] tools) => new()
    {
        VisibleDockables = _factory.CreateList<IDockable>(tools),
        ActiveDockable = active,
        IsCollapsable = true,
        CanClose = false,
        CanPin = false,
        CanFloat = false
    };

    private ProportionalDock CreateSplit(MapReplayPaneLayout layout, Tool first, Tool second)
    {
        var firstDock = CreateTabs(first, first);
        var secondDock = CreateTabs(second, second);
        firstDock.Proportion = layout.Ratio;
        secondDock.Proportion = 1 - layout.Ratio;
        return new ProportionalDock
        {
            Orientation = layout.Mode == "vertical" ? DockOrientation.Vertical : DockOrientation.Horizontal,
            VisibleDockables = _factory.CreateList<IDockable>(firstDock, _factory.CreateProportionalDockSplitter(), secondDock),
            ActiveDockable = firstDock,
            IsCollapsable = true
        };
    }

    /// @brief ライブラリの実行時オブジェクトは保存せず、二つのペインの関係だけに変換する。
    internal MapReplayPaneLayout? Snapshot() => _control.Layout is IDock root ? ReadLayout(root) : null;

    private MapReplayPaneLayout? ReadLayout(IDock dock)
    {
        var children = dock.VisibleDockables?.Where(child => child is not IProportionalDockSplitter).ToArray() ?? [];
        // 二つのツールが同じタブ列に並ぶ場合は順番と選択を記録する。
        if (children.Length == 2 && children.Contains(_packets) && children.Contains(_details))
        {
            return new("tabs", children[0] == _details, 0.6, dock.ActiveDockable == _details);
        }
        // ドラッグによって空の領域や単一のラッパーが残っても、分割の判定に含めない。
        var branches = children.Where(child => Contains(child, _packets) || Contains(child, _details)).ToArray();
        if (branches.Length == 1 && branches[0] is IDock inner)
        {
            return ReadLayout(inner);
        }
        // 配置変更の途中など、二つとも見つからない状態をディスクへ書かない。
        if (dock is not IProportionalDock split || branches.Length != 2)
        {
            return null;
        }
        string mode = split.Orientation == DockOrientation.Vertical ? "vertical" : "horizontal";
        return new MapReplayPaneLayout(mode, Contains(branches[0], _details), branches[0].Proportion).Normalize();
    }

    private static bool Contains(IDockable node, Tool target) =>
        ReferenceEquals(node, target) || (node is IDock dock &&
            dock.VisibleDockables?.Any(child => Contains(child, target)) == true);
}