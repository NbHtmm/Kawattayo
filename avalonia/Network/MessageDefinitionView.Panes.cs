using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private MessageDefinitionView? _besideView;
    private bool _isBeside;
    private readonly Grid _workspacePanes = new();
    private readonly Border _besidePane = new(), _referencePane = new();
    private readonly GridSplitter _besideSplitter = new() { ResizeDirection = GridResizeDirection.Columns };
    private readonly GridSplitter _referenceSplitter = new() { ResizeDirection = GridResizeDirection.Columns };
    private MessageReferenceGraph? _referenceGraph;
    private bool _showReferenceGraph;

    private bool InDiagram => ReferenceEquals(_tabs.SelectedItem, _diagramTab);

    private Control BuildDefinitionPanes(Control primary)
    {
        foreach (double size in new double[] { 1, 0, 0, 0, 0 })
            _workspacePanes.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(size, size == 0 ? GridUnitType.Pixel : GridUnitType.Star)));

        Control[] parts = [primary, _besideSplitter, _besidePane, _referenceSplitter, _referencePane];
        for (int i = 0; i < parts.Length; i++)
        {
            Grid.SetColumn(parts[i], i);
            _workspacePanes.Children.Add(parts[i]);
        }
        ApplyPaneSizes();
        return _workspacePanes;
    }

    private void ApplyPaneSizes()
    {
        Set(1, _besideSplitter, _besidePane, _besideView is not null);
        Set(3, _referenceSplitter, _referencePane, _showReferenceGraph);
        void Set(int column, GridSplitter splitter, Border pane, bool visible)
        {
            _workspacePanes.ColumnDefinitions[column].Width = new GridLength(5);
            if (!visible) _workspacePanes.ColumnDefinitions[column].Width = new GridLength(0);
            var content = _workspacePanes.ColumnDefinitions[column + 1];
            if (visible != pane.IsVisible || content.Width.Value == 0)
                content.Width = visible ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            splitter.IsVisible = pane.IsVisible = visible;
        }
    }

    private static DockPanel DefinitionPane(string label, string id, Control content, Action close, out TextBlock title)
    {
        title = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 0) };
        var cross = Command("×", id, close, label + "を閉じます。");
        var header = new DockPanel { Margin = new Thickness(0, 0, 5, 0), Children = { cross, title } };
        DockPanel.SetDock(cross, PanelDock.Right);
        DockPanel.SetDock(header, PanelDock.Top);
        return new DockPanel { Children = { header, content } };
    }

    private void ToggleReferenceGraph(bool open)
    {
        _showReferenceGraph = open;
        if (open && _referenceGraph is null)
        {
            _referenceGraph = new MessageReferenceGraph(item =>
            {
                if (_owner is not null) OpenBeside(item);
                else SelectDefinition(item.Name);
            });
            _referencePane.Child = DefinitionPane("参照グラフ", "MessageDefinitionCloseReferenceGraph", _referenceGraph,
                () => ToggleReferenceGraph(false), out _);
        }
        ApplyPaneSizes();
        if (open) ShowDiagramPalette(false);
        RefreshReferenceGraph();
    }

    private void RefreshReferenceGraph()
    {
        if (_showReferenceGraph) _referenceGraph?.Refresh(_definitions, _current);
    }

    private MessageDefinitionView? OpenBeside(MessageFormat format)
    {
        var root = Root;
        if (!root._definitions.Contains(format)) return null;
        bool diagram = InDiagram;
        if (root._besideView is { } opened && ReferenceEquals(opened._current, format))
        {
            opened._tabs.SelectedItem = diagram ? opened._diagramTab : opened._fieldsTab;
            return opened;
        }

        root.CloseBeside();
        var pane = new MessageDefinitionView(root._directory, root, format)
        {
            _isBeside = true, TranslationOptions = root.TranslationOptions, OpenTranslationSettings = root.OpenTranslationSettings,
            SaveTranslationOptions = root.SaveTranslationOptions
        };
        pane._tabs.SelectedItem = diagram ? pane._diagramTab : pane._fieldsTab;
        root._besideView = pane;
        root._detached.Add(pane);
        root._besidePane.Child = DefinitionPane(LabelOf(format), "MessageDefinitionCloseBeside", pane, root.CloseBeside, out var title);
        pane.CaptionChanged += () => title.Text = pane.Caption;
        pane.CloseRequested += root.CloseBeside;
        root.ApplyPaneSizes();
        root.ShowDiagramPalette(false);
        pane.ShowDiagramPalette(false);
        root.UpdateUndoButtons();
        return pane;
    }

    private void CloseBeside()
    {
        if (_besideView is not { } pane) return;
        _besideView = null;
        _besidePane.Child = null;
        _detached.Remove(pane);
        ApplyPaneSizes();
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

    private void ForkReferencedStructure(MessageField field)
    {
        if (_current?.Fields.Contains(field) != true || ReferencedStructure(field) is not { } source)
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
