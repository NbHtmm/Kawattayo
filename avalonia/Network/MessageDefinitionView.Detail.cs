using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 図の項目の「中身」。ブロックをダブルクリックすると図の上に開き、表の行と同じ設定を、その場で確かめて変えられる。
/// 共通型を埋め込んだ項目では、中の項目と、この項目だけの値（メッセージごとの値）を出す。
internal sealed partial class MessageDefinitionView
{
    private readonly Panel _detailLayer = new() { IsVisible = false, Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)) };
    private readonly Border _detailCard = new()
    {
        MaxWidth = 700, Margin = new Thickness(24, 14), Padding = new Thickness(16, 12), CornerRadius = new CornerRadius(6),
        BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Focusable = true,
        HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top
    };
    private FieldRow? _detailRow;

    private void InstallDetail()
    {
        AutomationProperties.SetAutomationId(_detailCard, "MessageDiagramDetail");
        AutomationProperties.SetName(_detailCard, "項目の中身");
        _detailLayer.Children.Add(_detailCard);
        _detailLayer.PointerPressed += (_, e) =>
        {
            // 中身の外側（暗くした部分）を押したら閉じる。
            if (ReferenceEquals(e.Source, _detailLayer))
            {
                CloseDetail();
                e.Handled = true;
            }
        };
        _detailLayer.KeyDown += (_, e) =>
        {
            // Esc で閉じる（選択肢を開いているときの Esc は、選択肢が先に受け取る）。
            if (e.Key == Key.Escape)
            {
                CloseDetail();
                e.Handled = true;
            }
        };
    }

    /// @brief 項目の中身を、図の上に開く。
    private void OpenDetail(MessageField field)
    {
        // 定義にない項目は開けない。
        if (_current is null || !_current.Fields.Contains(field))
        {
            return;
        }
        EndInlineEdit(commit: true);
        CloseDetail();
        SelectDiagramField(field);
        var row = NewFieldRow(field, detail: true);
        _detailRow = row;
        _detailCard.Background = ActualThemeVariant == ThemeVariant.Dark ? new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)) : new SolidColorBrush(Color.FromRgb(0xFC, 0xFC, 0xFC));
        _detailCard.MaxWidth = 700 * DesktopAppearance.TextScale();
        _detailCard.Child = BuildDetail(row);
        BindRow(row);
        _detailLayer.IsVisible = true;
        _detailCard.Focus();
        AppLog.Debug("message_definitions.detail", $"kind={field.Kind} role={field.Role ?? "-"}");
    }

    /// @brief 中身を閉じる。入力の途中だった名前は、その時点で確定する。
    private void CloseDetail()
    {
        // 開いていなければ何もしない。
        if (_detailRow is not { } row)
        {
            return;
        }
        _detailRow = null;
        _detailLayer.IsVisible = false;
        _detailCard.Child = null;
        // 削除された項目には、追従させる参照がない。
        if (_current?.Fields.Contains(row.Field) == true)
        {
            CommitFieldName(row);
        }
        // 図のタブを開いているときは、続けてキーで操作できるように図へ戻す。
        if (ReferenceEquals(_tabs.SelectedItem, _diagramTab))
        {
            _diagram.Focus();
        }
    }

    /// @brief 表を作り直したあと、開いている中身を同じ項目の最新の内容に合わせる。項目がなくなっていれば閉じる。
    private void SyncDetailAfterRebuild()
    {
        // 開いていなければ何もしない。
        if (_detailRow is not { } row)
        {
            return;
        }
        if (_current is null || !_current.Fields.Contains(row.Field))
        {
            CloseDetail();
            return;
        }
        BindRow(row);
    }

    /// @brief 中身の見出しに出す説明（種類・大きさ・位置・つながり）。
    private string DetailInfo(MessageField field)
    {
        string text = MessageDiagramLayout.Describe(field, MessageDiagramLayout.FixedBits(field, DefinitionMap())) + FieldPosition(field);
        string links = _current is null ? "" : MessageFieldLinks.Describe(_current.Fields, field);
        return links.Length == 0 ? text : text + "\n" + links;
    }

    /// @brief 図の上の位置を「　先頭から 2 バイト目」のように返す。図にない項目は空文字。
    private string FieldPosition(MessageField field)
    {
        // 図に描いた割り付けから、項目の先頭のブロックを探す。
        if (_diagramLayout is { } layout && _current is { } current && current.Fields.IndexOf(field) is var index && index >= 0 &&
            layout.Pieces.FirstOrDefault(piece => piece.Field == index) is { } piece)
        {
            return "　" + PositionText(piece, layout.Rows[piece.Row]);
        }
        return "";
    }

    private Control BuildDetail(FieldRow row)
    {
        var field = row.Field;
        row.Info = new TextBlock { Opacity = 0.8, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
        row.Little.Content = "LE（下位バイトから送る）";
        row.Header.Content = "ヘッダ（通信マップの一覧に出し、識別に使う）";
        row.InnerHost.Margin = new Thickness(0, 6, 0, 0);
        row.InnerHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        row.DefaultLabel = Label("初期値");
        var form = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        void Add(Control label, Control control)
        {
            int line = form.RowDefinitions.Count;
            form.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Place(form, label, line, 0);
            Place(form, control, line, 1);
            label.VerticalAlignment = VerticalAlignment.Top;
            label.Margin = new Thickness(0, 9, 12, 3);
        }
        Add(Label("名前＊"), row.Name);
        Add(Label("和名"), row.Japanese);
        // 英名は、表で列を出しているときだけ出す。
        if (_showEnglish)
        {
            Add(Label("英名"), row.English);
        }
        Add(Label("種類"), row.Kind);
        Add(Label("大きさ・設定"), row.SizePanel);
        Add(row.DefaultLabel, row.DefaultCell);
        Add(Label(""), new WrapPanel { Children = { row.Little, row.Header } });
        row.Little.Margin = new Thickness(0, 0, 16, 0);

        var close = new Button { Content = "✕", Padding = new Thickness(8, 2) };
        AutomationProperties.SetAutomationId(close, "MessageDiagramDetailClose");
        AutomationProperties.SetName(close, "中身を閉じる");
        ToolTip.SetTip(close, "閉じます（Esc）。変更はその場で反映しています。");
        close.Click += (_, _) => CloseDetail();
        var title = new DockPanel
        {
            Children =
            {
                close,
                new TextBlock { Text = "項目の中身", FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }
            }
        };
        DockPanel.SetDock(close, PanelDock.Right);

        var table = new Button { Content = "表で開く", Padding = new Thickness(10, 3) };
        table.Click += (_, _) => ShowInTable(field);
        var remove = new Button { Content = "項目を削除", Padding = new Thickness(10, 3) };
        AutomationProperties.SetAutomationId(remove, "MessageDiagramDetailRemove");
        remove.Click += (_, _) => RemoveField(field);
        var done = new Button { Content = "閉じる", Padding = new Thickness(14, 3) };
        done.Click += (_, _) => CloseDetail();
        var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0), Children = { done, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { table, remove } } } };
        DockPanel.SetDock(done, PanelDock.Right);

        var body = new ScrollViewer
        {
            Margin = new Thickness(0, 8, 0, 0), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 10, 0), Children = { row.Info, form, row.InnerHost } }
        };
        var panel = new DockPanel();
        DockPanel.SetDock(title, PanelDock.Top);
        DockPanel.SetDock(footer, PanelDock.Bottom);
        panel.Children.Add(title);
        panel.Children.Add(footer);
        panel.Children.Add(body);
        return panel;
    }
}
