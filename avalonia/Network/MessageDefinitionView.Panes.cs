using Avalonia.Controls;
using Dock.Controls.DeferredContentControl;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private const string ListPaneId = "Definitions", EditorPaneId = "Editor",
        ComparisonPaneId = "Comparison", ReferencePaneId = "References";
    private MessageDefinitionView? _besideView;
    private readonly bool _isBeside;
    private readonly Border _besidePane = new();
    private MapPaneDock? _definitionDock;
    private MessageReferenceGraph? _referenceGraph;

    private bool InDiagram => ReferenceEquals(_tabs.SelectedItem, _diagramTab);

    private Control BuildDefinitionPanes(Control list, Control primary)
    {
        // 比較エディターの中に別のドックを作らず、親と同じドロップ先を使う。
        if (_isBeside) return primary;
        _referenceGraph = new MessageReferenceGraph(item =>
        {
            if (_owner is not null) OpenBeside(item);
            else
            {
                SelectDefinition(item.Name);
                SetDefinitionPane(EditorPaneId, true);
            }
        }, ForkGraphReference);
        var panes = new List<(string Id, string Title, Control Content)>
        {
            (EditorPaneId, "定義エディター", primary),
            (ReferencePaneId, "参照グラフ", _referenceGraph)
        };
        var defaults = MapPaneNode.Tab(EditorPaneId);
        if (_owner is null)
        {
            panes.Insert(0, (ListPaneId, "定義の一覧", list));
            panes.Add((ComparisonPaneId, "比較エディター", _besidePane));
            defaults = MapPaneNode.Split("horizontal", MapPaneNode.Tab(ListPaneId) with { Weight = 0.22 },
                defaults with { Weight = 0.78 });
        }
        _definitionDock = new MapPaneDock("MessageDefinitionDock", [..panes], defaults, saved: null, restrictToWorkspace: true);
        // ドラッグで外へ出たパネルは元のビューを経由しないため、パネル内でもショートカットを受ける。
        foreach (var pane in new[] { list, primary, _referenceGraph })
        {
            pane.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (!ReferenceEquals(TopLevel.GetTopLevel(pane), TopLevel.GetTopLevel(this))) OnShortcut(pane, e);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }
        // 表と図は作成済みなので、ドックへ載せる段階では描画の待ち時間を設けない。
        DeferredContentScheduling.SetTimeline(_definitionDock.Control, new DeferredContentPresentationTimeline
        {
            InitialDelay = TimeSpan.Zero, FollowUpDelay = TimeSpan.Zero, RevealDuration = TimeSpan.Zero,
            MaxPresentationsPerPass = 16
        });
        return _definitionDock.Control;
    }

    private bool PaneShown(string id) => _definitionDock?.IsShown(id) == true;

    private void SetDefinitionPane(string id, bool shown)
    {
        if (shown) _definitionDock?.ShowAndActivate(id);
        else _definitionDock?.SetShown(id, false);
    }

    private void ToggleReferenceGraph(bool open)
    {
        SetDefinitionPane(ReferencePaneId, open);
        if (open) ShowDiagramPalette(false);
        RefreshReferenceGraph();
    }

    private void RefreshReferenceGraph()
    {
        if (PaneShown(ReferencePaneId)) _referenceGraph?.Refresh(_definitions, _current);
    }

    private MessageDefinitionView? OpenBeside(MessageFormat format)
    {
        var root = Root;
        if (!root._definitions.Contains(format)) return null;
        bool diagram = InDiagram;
        if (root._besideView is { } opened && ReferenceEquals(opened._current, format))
        {
            root.SetDefinitionPane(ComparisonPaneId, true);
            opened._tabs.SelectedItem = diagram ? opened._diagramTab : opened._fieldsTab;
            return opened;
        }

        root.ReleaseComparison(closePane: false);
        var pane = new MessageDefinitionView(root._directory, root, format, embedded: true)
        {
            TranslationOptions = root.TranslationOptions, OpenTranslationSettings = root.OpenTranslationSettings,
            SaveTranslationOptions = root.SaveTranslationOptions
        };
        pane._tabs.SelectedItem = diagram ? pane._diagramTab : pane._fieldsTab;
        root._besideView = pane;
        root._detached.Add(pane);
        root._besidePane.Child = pane;
        string Title() => "比較： " + pane.Caption;
        pane.CaptionChanged += () => root._definitionDock?.SetPaneTitle(ComparisonPaneId, Title());
        pane.CloseRequested += () => root.ReleaseComparison(closePane: true);
        root._definitionDock?.SetPaneTitle(ComparisonPaneId, Title());
        root.SetDefinitionPane(ComparisonPaneId, true);
        root.ShowDiagramPalette(false);
        pane.ShowDiagramPalette(false);
        root.UpdateUndoButtons();
        return pane;
    }

    private void ReleaseComparison(bool closePane)
    {
        if (_besideView is not { } pane) return;
        _besideView = null;
        _besidePane.Child = null;
        _detached.Remove(pane);
        if (closePane) SetDefinitionPane(ComparisonPaneId, false);
    }

    private MessageFormat? ReferencedStructure(MessageField field) =>
        field.Kind is "Struct" or "Repeat" && !string.IsNullOrEmpty(field.Structure)
            ? _definitions.FirstOrDefault(item => item.IsStructure && item.Name == field.Structure) : null;

    private bool OpenReferencedDefinition(MessageField field)
    {
        if (field.Kind is not ("Struct" or "Repeat") || string.IsNullOrEmpty(field.Structure)) return false;
        OpenStructure(field, detached: true);
        return true;
    }

    private void OpenStructureBeside(MessageField field)
    {
        if (ReferencedStructure(field) is { } structure) OpenBeside(structure);
        else SetStatus("参照先の共通型が見つかりません。");
    }

    private void ForkReferencedStructure(MessageField field) => ForkGraphReference(_current, field);

    private void ForkGraphReference(MessageFormat? owner, MessageField field)
    {
        // グラフは編集中の定義以外の参照も指せるため、その項目を所有する定義を直接検証する。
        if (owner is null || !_definitions.Contains(owner) || !owner.Fields.Contains(field) ||
            ReferencedStructure(field) is not { } source)
        {
            SetStatus("参照先の共通型が見つかりません。");
            return;
        }
        if (ForkStructures(source, field) is { } duplicate)
        {
            OpenBeside(duplicate);
            SetStatus($"この項目だけが共通型「{duplicate.Name}」を参照するようにしました。元の共通型は変更していません。");
        }
    }

    private MessageFormat? ForkStructures(MessageFormat source, MessageField? replacing = null)
    {
        try
        {
            var copies = MessageStructureFork.Create(_definitions, source);
            foreach (var copy in copies) PlaceNew(copy, _groupOf.GetValueOrDefault(source));
            if (replacing is not null) replacing.Structure = copies[0].Name;
            Root.RefreshList(Root._current?.Name);
            MarkChanged();
            Reopen(_current);
            return copies[0];
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException)
        {
            SetStatus("複製できません：" + error.Message);
            return null;
        }
    }
}
