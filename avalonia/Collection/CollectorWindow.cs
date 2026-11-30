using Avalonia.Controls.Templates;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed class CollectorWindow : Window
{
    private readonly Checkpoints checkpoints;
    private readonly ComboBox saved = new() { MinWidth = 300, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox name = new() { PlaceholderText = "例：試験前" };
    private readonly TextBox root = new() { PlaceholderText = "1行に1パス。フォルダ・ファイルを混在できます", AcceptsReturn = true, Height = 88 };
    private readonly ComboBox targetFilter = new() { IsVisible = false, MinWidth = 160 };
    private CheckpointDifference[] previewChanges = [];
    private readonly TextBox exclusions = new() { PlaceholderText = "1行に1パターン（例：~$*）", AcceptsReturn = true, Height = 52 };
    private readonly CheckBox recursive = new() { IsChecked = true, Content = "配下のフォルダも比較する" };
    private readonly ListBox results = new() { SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button create, compare, collect, reload, cancel;
    private CancellationTokenSource? work;
    internal bool CollectionBusy => work is not null;
    internal Func<bool>? RestoreBusy { get; set; }
    internal Action? OpenRestore { get; set; }
    private CheckpointInfo? preview;
    private Window? _collectionSettings;

    internal CollectorWindow(Checkpoints checkpoints, Action showMonitor, Func<Button>? tools = null,
        AppState? preferences = null, Action? savePreferences = null, Func<Window, Button>? commonSettings = null)
    {
        this.checkpoints = checkpoints;
        recursive.IsChecked = preferences?.CollectorRecursive ?? true;
        exclusions.Text = preferences?.CollectorExclusions ?? "";
        // Placeholders disappear after input; keep the fields named for assistive technology.
        Avalonia.Automation.AutomationProperties.SetName(name, "チェックポイント名");
        Avalonia.Automation.AutomationProperties.SetName(root, "比較対象パス");
        Avalonia.Automation.AutomationProperties.SetName(exclusions, "除外パターン");
        saved.ItemTemplate = new FuncDataTemplate<CheckpointInfo>((item, _) => item is null ? null : new TextBlock { Text = CheckpointLabels.Describe(item) });

        Title = "かわったよ · 差分収集";
        using (var icon = GetType().Assembly.GetManifestResourceStream("collector.ico"))
            if (icon is not null) Icon = new WindowIcon(icon);
        Width = 900; Height = 680; MinWidth = 540; MinHeight = 510;
        create = Command("チェックポイントを作成", Create);
        compare = Command("比較", () => Run(stop => Compare(
            saved.SelectedItem as CheckpointInfo, ClearPreview,
            (id, token) => Task.Run(() => checkpoints.Compare(id, token), token),
            () => (saved.SelectedItem as CheckpointInfo)?.Id,
            (info, changes, message) =>
            {
                preview = info;
                previewChanges = changes;
                targetFilter.ItemsSource = new[] { "すべての対象" }.Concat(Enumerable.Range(0, info.TargetCount).Select(info.BucketAt)).ToArray();
                targetFilter.SelectedIndex = 0;
                targetFilter.IsVisible = info.TargetCount > 1;
                ApplyTargetFilter();
                status.Text = message;
            }, stop)));
        collect = Command("選択分をダウンロード…", Collect);
        reload = Command("一覧を再読込", async () => await Run(stop => Reload(stop)));
        cancel = Command("中止", () => { work?.Cancel(); return Task.CompletedTask; });
        var browse = Command("フォルダを追加…", () => AddTargets(false));
        var browseFiles = Command("ファイルを追加…", () => AddTargets(true));
        var fields = new StackPanel { Spacing = 5, Children =
        {
            new TextBlock { Text = "1. チェックポイントを作る", FontWeight = Avalonia.Media.FontWeight.SemiBold },
            name, new WrapPanel { Children = { browse, browseFiles } }, root,
            create,
            new TextBlock { Text = "2. チェックポイントと比較する", Margin = new Thickness(0, 7, 0, 0), FontWeight = Avalonia.Media.FontWeight.SemiBold },
            new DockPanel { LastChildFill = true, Children = { Right(compare), Right(reload), saved } },
            new TextBlock { Text = "3. 一覧からダウンロードする項目を選ぶ", Margin = new Thickness(0, 7, 0, 0), FontWeight = Avalonia.Media.FontWeight.SemiBold },
            targetFilter
        }};
        var bottom = new StackPanel { Spacing = 6, Children =
        {
            new WrapPanel { Children = { collect, cancel, Command("チェックポイント管理…", () => { OpenRestore?.Invoke(); return Task.CompletedTask; }), Command("更新監視を開く", () => { showMonitor(); return Task.CompletedTask; }) } },
            new ScrollViewer { MaxHeight = 92, Content = status }
        }};
        DockPanel.SetDock(fields, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        var body = new DockPanel { Margin = new Thickness(14), LastChildFill = true, Children = { fields, bottom, CollectorResultsTable.Build(results, () => preview) } };
        var commands = new List<Button>();
        if (preferences is not null && savePreferences is not null) commands.Add(CreatePin(preferences, savePreferences));
        commands.Add(Command("設定…", () => { ShowCollectionSettings(preferences, savePreferences); return Task.CompletedTask; }));
        if (commonSettings is not null) commands.Add(commonSettings(this));
        if (tools is not null) commands.Add(tools());
        Content = WindowCommandBar.Wrap(this, body, "collector-caption.png", commands.ToArray());
        Opened += async (_, _) => await Run(stop => Reload(stop));
        Closing += (_, e) => { if (RestoreBusy?.Invoke() == true) e.Cancel = true; else work?.Cancel(); };
        saved.SelectionChanged += (_, _) => { ClearPreview(); UpdateButtons(); };
        Avalonia.Automation.AutomationProperties.SetAutomationId(targetFilter, "CollectorTargetFilter");
        targetFilter.SelectionChanged += (_, _) => ApplyTargetFilter();
        results.SelectionChanged += (_, _) => UpdateButtons();
        UpdateButtons();
    }

    private Button CreatePin(AppState preferences, Action save)
    {
        var pin = new Button();
        Topmost = preferences.CollectorPinned;
        WindowCommandBar.SetPin(pin, Topmost);
        pin.Click += (_, _) =>
        {
            Topmost = preferences.CollectorPinned = !Topmost;
            WindowCommandBar.SetPin(pin, Topmost);
            save();
        };
        return pin;
    }

    private void ShowCollectionSettings(AppState? preferences, Action? save)
    {
        if (_collectionSettings is { } current) { current.Activate(); return; }
        var dialog = new Window { Title = "差分収集 | 設定", Width = 560, Height = 275, MinWidth = 425, MinHeight = 230,
            Icon = Icon, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var nested = new CheckBox { Content = recursive.Content, IsChecked = recursive.IsChecked };
        var patterns = new TextBox { Text = exclusions.Text, AcceptsReturn = true, MinHeight = 60 };
        Avalonia.Automation.AutomationProperties.SetName(patterns, "除外パターン");
        var hint = new TextBlock { Text = "新しく作るチェックポイントに適用されます。保存済みの設定は変わりません。",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var apply = Command("適用", () =>
        {
            try { _ = FileExclusions.Parse(patterns.Text ?? ""); }
            catch (ArgumentException ex) { hint.Text = ex.Message; return Task.CompletedTask; }
            recursive.IsChecked = nested.IsChecked;
            exclusions.Text = patterns.Text;
            if (preferences is not null)
            {
                preferences.CollectorRecursive = recursive.IsChecked == true;
                preferences.CollectorExclusions = exclusions.Text ?? "";
                save?.Invoke();
            }
            dialog.Close();
            return Task.CompletedTask;
        });
        dialog.Content = WindowCommandBar.Wrap(dialog, new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(12), Spacing = 6,
            Children = { hint, nested, new TextBlock { Text = "除外パターン（1行に1つ）" }, patterns, apply }
        } }, "collector-caption.png");
        _collectionSettings = dialog;
        dialog.Closed += (_, _) => _collectionSettings = null;
        dialog.Show(this);
    }

    private static Control Right(Control control)
    {
        DockPanel.SetDock(control, Dock.Right);
        return control;
    }

    private static Button Command(string text, Func<Task> action)
    {
        var button = new Button { Content = text, Margin = new Thickness(3, 0, 3, 0) };
        button.Click += async (_, _) => await action();
        return button;
    }

    private Task Create() => Run(async stop =>
    {
        string label = name.Text ?? "", filters = exclusions.Text ?? "";
        bool nested = recursive.IsChecked == true;
        var paths = TargetLines();
        var value = await Task.Run(() => checkpoints.CreateTargets(label, paths, nested, filters, stop), stop);
        await Reload(stop, value.Id);
    });

    internal static async Task Compare(CheckpointInfo? item, Action clearPreview,
        Func<string, CancellationToken, Task<(CheckpointInfo Info, CheckpointDifference[] Changes)>> compare,
        Func<string?> currentId, Action<CheckpointInfo, CheckpointDifference[], string> publish, CancellationToken stop)
    {
        if (item is null) return;
        stop.ThrowIfCancellationRequested();
        clearPreview();
        var result = await compare(item.Id, stop);
        // 比較自体が完了していても、結果を画面へ反映する前の中止は有効。
        stop.ThrowIfCancellationRequested();
        if (currentId() != item.Id) return;
        int unconfirmed = result.Changes.Count(x => x.Kind == DifferenceKind.Unconfirmed);
        publish(result.Info, result.Changes, $"差分・確認不能：{result.Changes.Length:N0}件（確認不能 {unconfirmed:N0}件）");
    }

    private Task Collect() => Run(async stop =>
    {
        if (preview is not { } info) return;
        var selected = SelectedChanges(results.SelectedItems);
        var output = await CollectorExportSelection.ResolveDestination(info, selected.Length,
            () => preview, () => PickFolder("保存先を選択"), stop);
        if (output is null) return;
        var copies = await Task.Run(() => checkpoints.Collect(info, selected, output, stop), stop);
        status.Text = $"保存 {copies.Count(x => x.Saved is not null):N0}件 ／ 未保存 {copies.Count(x => x.Saved is null):N0}件\n" +
            string.Join("\n", copies.Select(x => x.Saved ?? $"{x.Source}：{x.Error}"));
    });

    internal static CheckpointDifference[] SelectedChanges(System.Collections.IEnumerable? selected) =>
        selected?.OfType<CheckpointDifference>().Where(x => x.CanDownload).ToArray() ?? [];

    private async Task Reload(CancellationToken stop, string? select = null)
    {
        select ??= (saved.SelectedItem as CheckpointInfo)?.Id;
        var values = await Task.Run(checkpoints.List, stop);
        saved.ItemsSource = values;
        saved.SelectedItem = values.FirstOrDefault(x => x.Id == select) ?? values.FirstOrDefault();
        status.Text = $"チェックポイント：{values.Length:N0}件";
    }

    private void ClearPreview()
    {
        preview = null;
        previewChanges = [];
        targetFilter.IsVisible = false;
        results.ItemsSource = null;
    }

    private void ApplyTargetFilter()
    {
        if (preview is null) return;
        int index = targetFilter.SelectedIndex - 1;
        results.ItemsSource = index < 0 ? previewChanges : previewChanges.Where(x => x.TargetIndex == index).ToArray();
    }

    private string[] TargetLines() => (root.Text ?? "").Split(['\r', '\n'],
        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private Task AddTargets(bool files) => Run(async stop =>
    {
        IReadOnlyList<IStorageItem> selected = files
            ? await StorageProvider.OpenFilePickerAsync(new() { Title = "比較するファイル", AllowMultiple = true })
            : await StorageProvider.OpenFolderPickerAsync(new() { Title = "比較するフォルダ", AllowMultiple = true });
        stop.ThrowIfCancellationRequested();
        var added = selected.Select(x => x.TryGetLocalPath()).OfType<string>().ToArray();
        if (added.Length != 0)
            root.Text = string.Join(Environment.NewLine, TargetLines().Concat(added).Distinct(StringComparer.OrdinalIgnoreCase));
        status.Text = $"作成前の対象：{TargetLines().Length:N0}件";
    });

    private async Task Run(Func<CancellationToken, Task> action)
    {
        if (work is not null) return;
        if (RestoreBusy?.Invoke() == true) { status.Text = "チェックポイント操作が終わるまでお待ちください。"; return; }
        using var source = new CancellationTokenSource();
        work = source;
        status.Text = "処理中…";
        UpdateButtons();
        try { await action(source.Token); }
        catch (OperationCanceledException) { status.Text = "中止しました。"; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { status.Text = ex.Message; }
        finally { work = null; UpdateButtons(); }
    }

    private void UpdateButtons()
    {
        bool idle = work is null;
        create.IsEnabled = reload.IsEnabled = saved.IsEnabled = idle;
        compare.IsEnabled = idle && saved.SelectedItem is CheckpointInfo;
        collect.IsEnabled = idle && preview is not null && SelectedChanges(results.SelectedItems).Length != 0;
        cancel.IsEnabled = !idle;
    }

    private async Task<string?> PickFolder(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = title, AllowMultiple = false });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }
}
