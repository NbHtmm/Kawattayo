using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

/// @brief 差分収集と試験ワークスペースで共用する作成ダイアログ。
internal sealed class CheckpointCreateWindow : Window
{
    private const string Columns = "1.7*,96,3.3*";
    private readonly Checkpoints _checkpoints;
    private readonly bool _recursive;
    private readonly string _exclusions;
    private readonly ObservableCollection<Target> _paths = [];
    private readonly TextBox _name = new() { PlaceholderText = "例：試験前", MaxLength = 100 };
    private readonly ListBox _targets = new() { SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _create, _remove, _add, _cancel;
    private readonly Border _empty = new() { IsHitTestVisible = false, Child = new TextBlock
    {
        Text = "エクスプローラーからフォルダやファイルをドロップ",
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12)
    }};
    private CancellationTokenSource? _scan;
    private sealed record Target(string Path, string Name, string Type);

    internal CheckpointCreateWindow(Checkpoints checkpoints, bool recursive, string exclusions)
    {
        _checkpoints = checkpoints;
        _recursive = recursive;
        _exclusions = exclusions;
        Title = "かわったよ | チェックポイント作成";
        Width = 800; Height = 475; MinWidth = 510; MinHeight = 375;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AutomationProperties.SetName(_name, "チェックポイント名");
        _add = MakeAddMenu();
        _remove = Button("選択を削除", (_, _) => RemoveSelected());
        _create = Button("作成", async (_, _) => await Create());
        _create.IsDefault = true;
        _cancel = Button("キャンセル", (_, _) => Cancel());
        _cancel.IsCancel = true;
        ConfigureTargets();
        Content = WindowCommandBar.Wrap(this, BuildContent(), "collector-caption.png");
        _name.TextChanged += (_, _) => RefreshActions();
        _targets.SelectionChanged += (_, _) => RefreshActions();
        Closing += (_, e) => e.Cancel = _scan is not null;
        RefreshActions();
    }

    private Control BuildContent()
    {
        var top = new StackPanel { Spacing = 6, Children =
        {
            new TextBlock { Text = "チェックポイント名" }, _name,
            new TextBlock { Text = "比較対象", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 4, 0, 0) },
            new WrapPanel { Children = { _add, _remove } }
        }};
        var hint = new TextBlock { Text = "「追加 ▾」またはドラッグ＆ドロップ。フォルダとファイルを混在できます。",
            TextWrapping = TextWrapping.Wrap };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { _create, _cancel } };
        var bottom = new StackPanel { Spacing = 5, Children = { hint, _status, buttons } };
        DockPanel.SetDock(top, PanelDock.Top);
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        return new DockPanel { Margin = new Thickness(14), Children = { top, bottom, BuildTargetList() } };
    }

    private Control BuildTargetList()
    {
        var header = new Border
        {
            Padding = new Thickness(7, 0, 6, 0),
            Child = Row("名前", "種類", "パス", true),
            [!Border.BackgroundProperty] = DesktopAppearance.Resource(DesktopAppearance.PanelHeader)
        };
        var body = new Grid { Children = { _targets, _empty } };
        // 空の場合も一覧へドロップできるよう、表の領域全体で受け付ける。
        var table = new DockPanel { Margin = new Thickness(0, 5, 0, 6), Background = Brushes.Transparent,
            Children = { header, body } };
        DockPanel.SetDock(header, PanelDock.Top);
        DragDrop.SetAllowDrop(table, true);
        DragDrop.AddDragOverHandler(table, OnDragOver);
        DragDrop.AddDropHandler(table, OnDrop);
        return table;
    }

    private void ConfigureTargets()
    {
        AutomationProperties.SetName(_targets, "比較対象一覧");
        TableRowSurface.ApplyListStyle(_targets);
        _targets.ContainerPrepared += (_, e) =>
        {
            if (_targets.Items[e.Index] is Target target)
            {
                AutomationProperties.SetName(e.Container, target.Path);
            }
        };
        _targets.ItemTemplate = new FuncDataTemplate<Target>((item, _) =>
        {
            if (item is null)
            {
                return null;
            }
            var row = Row(item.Name, item.Type, item.Path, false);
            ToolTip.SetTip(row, item.Path);
            return new TableRowSurface(_targets, row);
        });
        _targets.ItemsSource = _paths;
    }

    private Button MakeAddMenu()
    {
        var add = new Button { Content = "＋ 追加 ▾", Margin = new Thickness(0, 0, 6, 0) };
        var menu = new ContextMenu();
        var folders = new MenuItem { Header = "フォルダを選択…" };
        var files = new MenuItem { Header = "ファイルを選択…" };
        var paste = new MenuItem { Header = "パスを入力…" };
        folders.Click += async (_, _) => await Pick(false);
        files.Click += async (_, _) => await Pick(true);
        paste.Click += async (_, _) => await EnterPaths();
        menu.Items.Add(folders);
        menu.Items.Add(files);
        menu.Items.Add(paste);
        add.Click += (_, _) => menu.Open(add);
        return add;
    }

    private async Task Pick(bool files)
    {
        try
        {
            IReadOnlyList<IStorageItem> items = files
                ? await StorageProvider.OpenFilePickerAsync(new() { Title = "比較するファイル", AllowMultiple = true })
                : await StorageProvider.OpenFolderPickerAsync(new() { Title = "比較するフォルダ", AllowMultiple = true });
            AddStorageItems(items);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _status.Text = ex.Message;
        }
    }

    private async Task EnterPaths()
    {
        var input = new TextBox { AcceptsReturn = true, MinHeight = 97,
            PlaceholderText = "1行に1パス。フォルダとファイルを混在できます。" };
        AutomationProperties.SetName(input, "比較対象パス");
        var dialog = new Window { Title = "比較対象パスを入力", Width = 570, Height = 235,
            MinWidth = 370, MinHeight = 220, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var apply = Button("一覧に追加", (_, _) => dialog.Close(input.Text));
        dialog.Content = WindowCommandBar.Wrap(dialog, new StackPanel
        {
            Margin = new Thickness(12), Spacing = 6, Children = { input, apply }
        }, "collector-caption.png");
        var lines = await dialog.ShowDialog<string?>(this);
        // キャンセルの場合は既存の一覧を変えない。
        if (lines is not null)
        {
            Append(lines.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(path => (path, "作成時に判定")));
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = _scan is null && e.DataTransfer.Formats.Contains(DataFormat.File)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        // ファイル転送として扱うのはローカルパスを得られる項目だけ。共有先は作成時に確認する。
        if (_scan is null && e.DataTransfer.TryGetFiles() is { } items)
        {
            AddStorageItems(items);
        }
        e.Handled = true;
    }

    private void AddStorageItems(IEnumerable<IStorageItem> items) =>
        Append(items.Select(x => (Path: x.TryGetLocalPath(), Type: x is IStorageFolder ? "フォルダ" : "ファイル"))
            .Where(x => x.Path is not null).Select(x => (x.Path!, x.Type)));

    private void Append(IEnumerable<(string Path, string Type)> items)
    {
        int skipped = 0;
        bool atLimit = false;
        var seen = _paths.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            try
            {
                var path = Checkpoints.NormalizeTarget(item.Path);
                // 同じパスの選択とドロップを重ねても、収集先の番号は変えない。
                if (!seen.Add(path))
                {
                    continue;
                }
                if (_paths.Count >= Checkpoints.MaxTargets)
                {
                    atLimit = true;
                    break;
                }
                var name = Path.GetFileName(path);
                _paths.Add(new(path, name.Length == 0 ? path : name, item.Type));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                skipped++;
            }
        }
        RefreshActions();
        ShowCount(atLimit ? $"上限の{Checkpoints.MaxTargets}件に達しました。" :
            skipped > 0 ? $"無効なパス {skipped:N0}件を追加しませんでした。" : "");
    }

    private void RemoveSelected()
    {
        foreach (var target in _targets.SelectedItems?.OfType<Target>().ToArray() ?? [])
        {
            _paths.Remove(target);
        }
        RefreshActions();
        ShowCount();
    }

    private async Task Create()
    {
        // 作成中は入力を固定し、同じ操作の二重開始や途中の画面終了を防ぐ。
        if (_scan is not null || !CanCreate())
        {
            return;
        }
        using var source = new CancellationTokenSource();
        _scan = source;
        RefreshActions();
        _status.Text = "チェックポイントを作成中…";
        try
        {
            var name = _name.Text ?? "";
            var paths = _paths.Select(x => x.Path).ToArray();
            var info = await Task.Run(() => _checkpoints.CreateTargets(name, paths, _recursive, _exclusions, source.Token), source.Token);
            _scan = null;
            Close(info);
        }
        catch (OperationCanceledException)
        {
            ShowCount("作成を中止しました。");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // 失敗時も入力と対象一覧を残し、問題のパスだけを外して再試行できるようにする。
            _status.Text = ex.Message;
        }
        finally
        {
            _scan = null;
            RefreshActions();
        }
    }

    private void Cancel()
    {
        if (_scan is { } source)
        {
            source.Cancel();
            return;
        }
        Close(null);
    }

    private bool CanCreate() => !string.IsNullOrWhiteSpace(_name.Text) && _paths.Count != 0;

    private void RefreshActions()
    {
        _empty.IsVisible = _paths.Count == 0;
        _add.IsEnabled = _name.IsEnabled = _scan is null;
        _cancel.Content = _scan is null ? "キャンセル" : "中止";
        _remove.IsEnabled = _scan is null && _targets.SelectedIndex >= 0;
        _create.IsEnabled = _scan is null && CanCreate();
        // 初回表示では上限も示して、複数登録の可否が分かるようにする。
        if (string.IsNullOrEmpty(_status.Text))
        {
            ShowCount();
        }
    }

    private void ShowCount(string note = "") =>
        _status.Text = $"対象：{_paths.Count:N0}件 ／ 最大{Checkpoints.MaxTargets}件" + (note.Length == 0 ? "" : $"　{note}");

    private static Button Button(string text, EventHandler<Avalonia.Interactivity.RoutedEventArgs> click)
    {
        var button = new Button { Content = text };
        button.Click += click;
        return button;
    }

    private static Grid Row(string name, string type, string path, bool header)
    {
        var row = new Grid { ColumnDefinitions = new(Columns), MinHeight = 28 };
        var labels = new[] { name, type, path };
        for (int i = 0; i < labels.Length; i++)
        {
            var cell = new TextBlock { Text = labels[i], Margin = new Thickness(5, 1), VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = header || i == 0 ? FontWeight.SemiBold : FontWeight.Normal };
            Grid.SetColumn(cell, i);
            row.Children.Add(cell);
        }
        return row;
    }
}
