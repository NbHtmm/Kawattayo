using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

// 意図しない復元を避けるため、作成対象の確認と復元プレビューを別の操作にする。
internal sealed class RestoreCheckpointWindow : Window
{
    private readonly RestoreCheckpoint _service;
    private readonly Func<bool> _blocked;
    private readonly TextBox _name = new() { PlaceholderText = "例：疎通試験の開始前" };
    private readonly TextBox _root = new() { PlaceholderText = "固定ドライブ上の専用試験フォルダ" };
    private readonly TextBox _exe = new() { PlaceholderText = "任意：停止判定する試験対象EXEのフルパス" };
    private readonly TextBox _extensions = new() { Text = ".log .ini .json .xml .config .yaml .yml" };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly ComboBox _points = new() { MinWidth = 320 };
    private readonly ComboBox _history = new() { MinWidth = 320 };
    private readonly ListBox _results = new();
    private readonly CheckBox _dedicated = new() { Content = "専用のローカル試験フォルダであることを確認しました（共有・本番用を除く）" };
    private readonly CheckBox _stopped = new() { Content = "試験対象アプリを停止しました" };
    private readonly CancellationTokenSource _closing = new();
    private RestoreFile[]? _selection;
    private RestorePlan? _plan;
    private bool _busy;
    internal bool IsMutating { get; private set; }

    internal RestoreCheckpointWindow(RestoreCheckpoint service, Func<bool> blocked, bool dark)
    {
        _service = service; _blocked = blocked;
        Title = "かわったよ | チェックポイント管理";
        Width = 1040; Height = 695; MinWidth = 735; MinHeight = 510;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Avalonia.Automation.AutomationProperties.SetName(_name, "復元用チェックポイント名");
        Avalonia.Automation.AutomationProperties.SetName(_root, "専用試験フォルダ");
        Avalonia.Automation.AutomationProperties.SetName(_points, "復元用チェックポイント一覧");
        var createPanel = new StackPanel { Spacing = 5, Children =
        {
            Label("復元用を作成（ログ・設定の中身を保存）"),
            Label("名前"), _name, Label("対象フォルダ"), _root,
            Command("フォルダを選択…", Browse), Label("対象拡張子（空白・カンマ区切り、配下も対象）"), _extensions,
            _exe, _dedicated, Buttons(Command("対象を確認", Select), Command("この内容で作成", Create))
        }};
        var restorePanel = new StackPanel { Spacing = 5, Children =
        {
            Label("保存済みの復元用チェックポイント"), _points,
            Command("復元内容を確認", Preview), _stopped, Command("確認した内容で復元", Apply),
            Label("復元履歴（中断後も自動で復元を再開しません）"), _history, Command("一覧を更新", () => Run(LoadLists))
        }};
        var left = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 12 };
        left.Children.Add(createPanel); Grid.SetColumn(restorePanel, 1); left.Children.Add(restorePanel);
        var body = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(left, Dock.Top); body.Children.Add(left);
        DockPanel.SetDock(_status, Dock.Bottom); body.Children.Add(_status); body.Children.Add(_results);
        Content = WindowCommandBar.Wrap(this, body, "collector-caption.png");
        WindowCommandBar.ApplyPalette(this, dark);
        Closing += (_, e) => { if (IsMutating) e.Cancel = true; };
        Closed += (_, _) => _closing.Cancel();
        Opened += async (_, _) => await Run(LoadLists);
        _root.TextChanged += (_, _) => { _selection = null; _dedicated.IsChecked = false; };
        _extensions.TextChanged += (_, _) => _selection = null;
        _points.SelectionChanged += (_, _) => { _plan = null; _stopped.IsChecked = false; };
        _history.SelectionChanged += (_, _) =>
        {
            if (_history.SelectedItem is not RestoreHistory item) return;
            _plan = null; _stopped.IsChecked = false;
            Show(item.Results, $"{item.State}　退避先：{item.Backup}");
        };
    }

    private async Task Browse()
    {
        if (_busy) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "専用の試験フォルダを選択", AllowMultiple = false });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } p) _root.Text = p;
    }

    private Task Select() => Run(async stop =>
    {
        _selection = null; _plan = null;
        var root = _root.Text?.Trim() ?? "";
        var extensions = RestoreCheckpoint.ParseExtensions(_extensions.Text ?? "");
        var files = await Task.Run(() => _service.PreviewSelection(root, extensions, stop), stop);
        if (root != (_root.Text?.Trim() ?? "") || !extensions.SequenceEqual(RestoreCheckpoint.ParseExtensions(_extensions.Text ?? ""))) return;
        _selection = files;
        Show(files.Select(f => f.Relative), files.Length == 0 ? "対象 0 件です。空の状態を保存できます。" : $"対象：{files.Length} 件");
    });

    private Task Create() => Run(async stop =>
    {
        if (_blocked() || _dedicated.IsChecked != true || _selection is not { } files)
            throw new IOException("試験・収集が進行中でないことを確認し、専用フォルダの確認と対象の確認を行ってください。");
        var name = _name.Text ?? ""; var root = _root.Text?.Trim() ?? "";
        var extensions = RestoreCheckpoint.ParseExtensions(_extensions.Text ?? "");
        var executable = _exe.Text?.Trim();
        var point = await Task.Run(() => _service.Create(name, root, extensions, files, stop, executable), stop);
        await LoadLists(stop);
        _points.SelectedItem = _points.Items.OfType<RestorePoint>().FirstOrDefault(x => x.Id == point.Id);
        Show(point.Files.Select(f => f.Relative), $"作成しました：{point.Name}");
    }, true);

    private Task Preview() => Run(async stop =>
    {
        _selection = null; _plan = null; _stopped.IsChecked = false;
        if (_points.SelectedItem is not RestorePoint point) throw new IOException("復元用チェックポイントを選択してください。");
        var plan = await Task.Run(() => _service.Preview(point, stop), stop);
        if (!ReferenceEquals(_points.SelectedItem, point)) return;
        _plan = plan;
        Show(plan.Steps.Select(x => $"{Kind(x.Kind)}　{x.Relative}"),
            $"対象 {plan.Steps.Length} 件　復元先：{point.Root}\n必要容量の目安：退避 {plan.VaultBytes:N0} B ／ 復元先 {plan.TargetBytes:N0} B\n退避先：{plan.VaultDirectory}");
    });

    private Task Apply() => Run(async stop =>
    {
        if (_blocked()) throw new IOException("進行中の試験または差分収集を終了してください。");
        if (_plan is not { Steps.Length: > 0 } plan || _stopped.IsChecked != true)
            throw new IOException("復元内容を確認し、試験対象アプリを停止してください。");
        _plan = null; _stopped.IsChecked = false;
        var result = await Task.Run(() => _service.Apply(plan, true, stop), stop);
        await LoadLists(stop);
        _history.SelectedItem = _history.Items.OfType<RestoreHistory>().FirstOrDefault(x => x.Id == result.Id);
        Show(result.Results, $"{result.State}　退避先：{result.Backup}");
    }, true);

    private async Task LoadLists(CancellationToken stop)
    {
        var id = (_points.SelectedItem as RestorePoint)?.Id;
        var lists = await Task.Run(() => (_service.PointsList(), _service.History()), stop);
        _points.ItemsSource = lists.Item1;
        _points.SelectedItem = lists.Item1.FirstOrDefault(x => x.Id == id);
        _history.ItemsSource = lists.Item2;
        _status.Text = $"復元用チェックポイント：{lists.Item1.Length} 件";
    }

    private async Task Run(Func<CancellationToken, Task> work, bool mutating = false)
    {
        if (_busy) return;
        _busy = true; IsMutating = mutating;
        _status.Text = "処理中…";
        try { await work(_closing.Token); }
        catch (OperationCanceledException) { _status.Text = "中止しました。"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        { _status.Text = e.Message; }
        finally { _busy = false; IsMutating = false; }
    }

    private void Show(IEnumerable<string> entries, string status)
    {
        _results.ItemsSource = entries.ToArray();
        _status.Text = status;
    }

    private static string Kind(RestoreKind kind) => kind switch
    {
        RestoreKind.Replace => "上書き＋退避", RestoreKind.Recreate => "復元", _ => "退避"
    };
    private static TextBlock Label(string text) => new() { Text = text };
    private static WrapPanel Buttons(params Control[] controls)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }
    private static Button Command(string title, Func<Task> action)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 2, 6, 2) };
        button.Click += async (_, _) => await action();
        return button;
    }
}