using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace ShareFileWatch;

// 列幅を見出し・データ行でそろえ、更新監視と同じ行の縞模様と選択表示を使う。
internal static class CollectorResultsTable
{
    private const string Columns = "2.1*,76,115,2.9*";

    internal static Control Build(ListBox list, Func<CheckpointInfo?> current)
    {
        TableRowSurface.ApplyListStyle(list);
        list.ContainerPrepared += (_, e) =>
        {
            if (list.Items[e.Index] is CheckpointDifference item)
                AutomationProperties.SetName(e.Container, CheckpointLabels.Describe(item));
        };
        list.ItemTemplate = new FuncDataTemplate<CheckpointDifference>(
            (row, _) => row is null ? null : BuildRow(list, row, current()));
        var header = CreateGrid();
        header.MinHeight = 29;
        var names = new[] { "ファイル・フォルダ", "変更", "対象", "相対パス・詳細" };
        for (int i = 0; i < names.Length; i++)
            Cell(header, i, names[i], bold: true);
        var headings = new Border
        {
            Padding = new Thickness(9, 0, 6, 0), Child = header,
            [!Border.BackgroundProperty] = DesktopAppearance.Resource(DesktopAppearance.PanelHeader)
        };
        DockPanel.SetDock(headings, PanelDock.Top);
        return new DockPanel { Children = { headings, list } };
    }

    private static Control BuildRow(ListBox list, CheckpointDifference row, CheckpointInfo? info)
    {
        var grid = CreateGrid();
        grid.MinHeight = 27;
        var leaf = PathLeaf(row.Relative);
        Cell(grid, 0, leaf, bold: true);
        Cell(grid, 1, CheckpointLabels.Kind(row.Kind));
        Cell(grid, 2, row.TargetLabel ?? "—");
        Cell(grid, 3, row.Error ?? (row.Relative.Length > 0 ? row.Relative : "—"));
        string? source = info?.TargetAt(row.TargetIndex).Path;
        if (source is not null) ToolTip.SetTip(grid, $"{source}\n{CheckpointLabels.Describe(row)}");
        return new TableRowSurface(list, grid);
    }

    private static string PathLeaf(string path) =>
        path.Length == 0 ? "対象フォルダ" : Path.GetFileName(path);

    private static Grid CreateGrid() => new() { ColumnDefinitions = new(Columns) };

    private static TextBlock Cell(Grid grid, int column, string text, bool bold = false)
    {
        var cell = new TextBlock
        {
            Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, Margin = new Thickness(5, 1)
        };
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
        return cell;
    }
}
