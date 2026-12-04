using System.Globalization;
using TrafficLab;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class MapPacketReplayView
{
    // 狭い一覧はメッセージ名を各パケットの2段目に回し、アドレスの幅を保つ。
    private const double WidePacketListThreshold = 605;
    private const string CompactPacketColumns = "54,90,44,*,*,47";
    private const string WidePacketColumns = "54,90,44,*,*,1.15*,47";
    private readonly Border _packetColumnHeader = new() { Classes = { "map-table-header" } };
    private bool _widePacketList;
    private readonly StackPanel _decodeHeading = new();
    private readonly SelectableTextBlock _decodedTitle = new()
    {
        FontWeight = FontWeight.SemiBold, FontSize = 15,
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(7, 4, 7, 8)
    };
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
        _packets.SizeChanged += (_, args) => ChangePacketListWidth(args.NewSize.Width);
        UpdatePacketColumnHeader();
        RefreshPacketRows();
    }

    /// @brief 境界を越えたときだけ一覧の構成を作り直す。
    private void ChangePacketListWidth(double width)
    {
        bool wide = width >= WidePacketListThreshold;
        // ドラッグ中でも、幅が同じ区分なら仮想化された行を維持する。
        if (_widePacketList == wide)
        {
            return;
        }
        _widePacketList = wide;
        UpdatePacketColumnHeader();
        RefreshPacketRows();
        Dispatcher.UIThread.Post(BringSelectedPacketIntoView, DispatcherPriority.Loaded);
    }

    /// @brief 行高が変わるときは、新しいレイアウトで選択行を表示範囲へ戻す。
    private void BringSelectedPacketIntoView()
    {
        if (!_closed && _index >= 0)
        {
            _refresh = true;
            try { UpdateListSelection(scroll: true); }
            finally { _refresh = false; }
        }
    }

    /// @brief 見出しと行の列順を揃える。
    private void UpdatePacketColumnHeader()
    {
        if (_widePacketList)
        {
            _packetColumnHeader.Child = TableRow(WidePacketColumns,
                ["PC : #", "時刻", "方式", "送信元", "宛先", "メッセージ", "Bytes"], header: true);
            return;
        }
        _packetColumnHeader.Child = TableRow(CompactPacketColumns,
            ["PC : #", "時刻", "方式", "送信元", "宛先", "Bytes"], header: true);
    }

    /// @brief 定義再読込時も選択と一覧データを保持して表示だけを更新する。
    private void RefreshPacketRows()
    {
        _packets.ItemTemplate = new FuncDataTemplate<MapReplayRow>(BuildPacketRow);
    }

    /// @brief フィルター切替時にコンテナーが一時的に空になることがある。
    private Control? BuildPacketRow(MapReplayRow? row, INameScope _)
    {
        // データが割り当てられるまでは行を描かない。
        if (row is null)
        {
            return null;
        }
        return CreatePacketRow(row);
    }

    /// @brief アドレスが幅に収まらない場合もマウスを置けば全文を確認できる。
    private Control CreatePacketRow(MapReplayRow row)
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
        string name = IdentifyPacket(packet).Label;
        var content = PresentPacketRow(cells, name);
        ToolTip.SetTip(content, string.Join("  •  ", new[] { row.MachineLabel, row.File + " #" + number }
            .OfType<string>().Append(cells[3] + " → " + cells[4]).Append("メッセージ: " + name)));
        AutomationProperties.SetName(content, string.Join(" ", cells) + " メッセージ: " + name);
        return content;
    }

    /// @brief 十分な余白があれば列、狭い場合はインデントした2段目にメッセージ名を置く。
    private Control PresentPacketRow(string[] cells, string message)
    {
        if (_widePacketList)
        {
            return TableRow(WidePacketColumns, [.. cells[..5], message, cells[5]], proportionalColumn: 5);
        }
        return new StackPanel
        {
            Children =
            {
                TableRow(CompactPacketColumns, cells),
                new TextBlock
                {
                    Text = "メッセージ: " + message, Margin = new Thickness(61, 0, 7, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12
                }
            }
        };
    }

    /// @brief 列見出しとデータに同じ間隔を使う。長い値の省略は一覧だけ。
    private static Grid TableRow(string columns, string[] cells, bool header = false, int proportionalColumn = -1)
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
            else if (i != proportionalColumn)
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

    /// @brief 右側の見出しを保ち、フィールド一覧だけを縦にスクロールする。
    private Control BuildDecodeTab()
    {
        AutomationProperties.SetAutomationId(_decodedTitle, "MapReplayDecodedTitle");
        _decodeHeading.Children.Add(_decodedTitle);
        _decodeHeading.Children.Add(CaptionRow(TableRow(DecodeColumns, ["フィールド", "値"], header: true)));
        var header = new StackPanel { Spacing = 4, Children = { _reloadMessages, _decodeHeading } };
        _reloadMessages.HorizontalAlignment = HorizontalAlignment.Left;
        DockPanel.SetDock(header, PanelDock.Top);
        _decodeScroll.Content = _decoded;
        return new DockPanel { Children = { header, _decodeScroll } };
    }

    /// @brief 未選択や一致しない理由で以前のパケットの結果を置き換える。
    private void ShowDecodeNotice(string text)
    {
        _decodeHeading.IsVisible = false;
        _decoded.Children.Clear();
        _decoded.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(7, 6), Classes = { "map-muted" }
        });
    }

    /// @brief メッセージ名の下に項目名と値を並べ、項目単位で値をコピーできるようにする。
    private void ShowDecodeFields(string message, IReadOnlyList<CaptureMessageValue> fields)
    {
        _decodeHeading.IsVisible = true;
        _decodedTitle.Text = message;
        _decoded.Children.Clear();
        foreach (var field in fields)
        {
            _decoded.Children.Add(DecodeFieldRow(field));
        }
    }

    /// @brief 長い名前・値は省略せず折り返し、制御文字は一行の値として区別する。
    private static Control DecodeFieldRow(CaptureMessageValue field)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(DecodeColumns), Margin = new Thickness(7, 4) };
        var label = new SelectableTextBlock
        {
            Text = field.JapaneseName ?? field.Field, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 8, 0), Classes = { "map-muted" }
        };
        // 日本語名があっても、照合条件やソースコードで使うキーを確認できる。
        if (field.JapaneseName is not null)
        {
            ToolTip.SetTip(label, field.Field);
        }
        grid.Children.Add(label);
        string visibleValue = field.Value.Replace("\r", "\\r", StringComparison.Ordinal)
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
