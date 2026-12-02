using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace ShareFileWatch;

internal sealed partial class MapPacketReplayView
{
    // 時刻とバイト数は固定し、残りを二つのアドレスで分ける。
    private const string PacketColumns = "54,90,44,*,*,47";
    private const string DecodeColumns = "11*,9*";
    private static readonly FontFamily PacketNumbers = new("Consolas, Yu Gothic UI");

    /// @brief 行は仮想化したまま、見出しと同じ幅でパケットを並べる。
    private void ConfigurePacketList()
    {
        ScrollViewer.SetHorizontalScrollBarVisibility(_packets, ScrollBarVisibility.Disabled);
        _packets.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) }
        });
        _packets.ItemTemplate = new FuncDataTemplate<MapReplayRow>(BuildPacketRow);
    }

    /// @brief フィルター切替時にコンテナーが一時的に空になることがある。
    private static Control? BuildPacketRow(MapReplayRow? row, INameScope _)
    {
        // データが割り当てられるまでは行を描かない。
        if (row is null)
        {
            return null;
        }
        return CreatePacketRow(row);
    }

    /// @brief タイトルとデータに共通の列配置を使う。
    private static Control PacketListHeader() => CaptionRow(
        TableRow(PacketColumns, ["PC : #", "時刻", "方式", "送信元", "宛先", "Bytes"], header: true));

    /// @brief アドレスが幅に収まらない場合もマウスを置けば全文を確認できる。
    private static Control CreatePacketRow(MapReplayRow row)
    {
        var packet = row.Packet;
        string number = packet.Number.ToString(CultureInfo.InvariantCulture);
        string rowNumber = row.Machine is { } machine ? $"{machine}:{number}" : number;
        string[] cells =
        [
            rowNumber,
            packet.Time?.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "—",
            packet.Protocol,
            packet.Source?.ToString() ?? "不明",
            packet.Destination?.ToString() ?? "不明",
            packet.OriginalLength.ToString("N0", CultureInfo.InvariantCulture)
        ];
        var grid = TableRow(PacketColumns, cells);
        ToolTip.SetTip(grid, string.Join("  •  ", new[] { row.MachineLabel, row.File + " #" + number }
            .OfType<string>().Append(cells[3] + " → " + cells[4])));
        AutomationProperties.SetName(grid, string.Join(" ", cells));
        return grid;
    }

    /// @brief 列見出しとデータに同じ間隔を使う。長い値の省略は一覧だけ。
    private static Grid TableRow(string columns, string[] cells, bool header = false)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), Margin = new Thickness(7, 0) };
        for (int i = 0; i < cells.Length; i++)
        {
            var cell = new TextBlock
            {
                Text = cells[i], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 7, 4),
                TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12
            };
            // 見出しは通常フォント、一覧の値は桁が揃う等幅にする。
            if (header)
            {
                cell.Classes.Add("map-muted");
                cell.FontWeight = FontWeight.SemiBold;
            }
            else
            {
                cell.FontFamily = PacketNumbers;
            }
            // アドレスや時刻と違い、末尾のサイズは桁を右で揃える。
            if (i == cells.Length - 1 && cells.Length > 2)
            {
                cell.TextAlignment = TextAlignment.Right;
            }
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }
        return grid;
    }

    /// @brief 未選択や一致しない理由で以前のパケットの結果を置き換える。
    private void ShowDecodeNotice(string text)
    {
        _decoded.Children.Clear();
        _decoded.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(7, 6), Classes = { "map-muted" }
        });
    }

    /// @brief メッセージ名の下に項目名と値を並べ、項目単位で値をコピーできるようにする。
    private void ShowDecodeFields(string message, IEnumerable<(string Field, string Value)> fields)
    {
        _decoded.Children.Clear();
        _decoded.Children.Add(new SelectableTextBlock
        {
            Text = message, FontWeight = FontWeight.SemiBold, FontSize = 15,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(7, 4, 7, 8)
        });
        _decoded.Children.Add(CaptionRow(TableRow(DecodeColumns, ["フィールド", "値"], header: true)));
        foreach (var (name, value) in fields)
        {
            _decoded.Children.Add(DecodeFieldRow(name, value));
        }
    }

    /// @brief 長い名前・値は省略せず折り返し、制御文字は一行の値として区別する。
    private static Control DecodeFieldRow(string name, string value)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(DecodeColumns), Margin = new Thickness(7, 4) };
        grid.Children.Add(new SelectableTextBlock
        {
            Text = name, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0),
            Classes = { "map-muted" }
        });
        string visibleValue = value.Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal);
        var fieldValue = new SelectableTextBlock
        {
            Text = visibleValue, FontFamily = PacketNumbers, TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(fieldValue, 1);
        grid.Children.Add(fieldValue);
        return new Border { Classes = { "map-table-row" }, BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
    }

    /// @brief 元ファイルとアドレス・取得量の詳細をまとめ、試験記録へコピーできるようにする。
    private static string DescribePacket(MapReplayRow row)
    {
        var packet = row.Packet;
        var index = new List<string>
        {
            $"記録: {row.File} #{packet.Number}",
            $"時刻: {Stamp(packet)}",
            $"方式: {packet.Protocol}",
            $"送信元: {packet.Source?.ToString() ?? "不明"}",
            $"宛先: {packet.Destination?.ToString() ?? "不明"}",
            $"サイズ: {packet.CapturedLength:N0} B 取得 / {packet.OriginalLength:N0} B 元データ"
        };
        // 取得元と推定情報は分かっている場合だけ載せる。
        if (row.MachineLabel is not null)
        {
            index.Insert(0, "採取元: " + row.MachineLabel);
        }
        if (row.SourceOwner is not null || row.DestinationOwner is not null)
        {
            index.Add($"プロセス: {row.SourceLabel} → {row.DestinationLabel}");
        }
        if (row.CrossMachineInferred)
        {
            index.Add("両PCの記録から相手を推定");
        }
        return string.Join(Environment.NewLine, index);
    }

    /// @brief 両方の表で列見出しの背景を揃える。
    private static Border CaptionRow(Control child) => new() { Classes = { "map-table-header" }, Child = child };
}
