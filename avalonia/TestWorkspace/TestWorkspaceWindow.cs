using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow : Window
{
    private readonly Checkpoints _checkpoints;
    private readonly TestWorkspaceStore _store;
    private readonly ITrialProjectStore _projects;
    private readonly Func<Window, Task> _openCheckpointCreator;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TextBlock _headline = Label("試験項目をインポートしてください");
    private readonly TextBlock _status = Label("");
    private readonly TextBlock _resultTitle = Label("試験結果");
    private readonly TextBox _procedure = Document();
    private readonly TextBox _criteria = Document();
    private readonly TextBox _result = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100, PlaceholderText = "実測値・観測結果・判定の根拠" };
    private readonly TextBlock _saved = Label("");
    private Button _retrySave = null!;
    private readonly TextBox _filter = new() { PlaceholderText = "試験番号・項目名" };
    private readonly CheckBox _unfinished = new() { Content = "未判定のみ" };
    private readonly TreeView _cases = new();
    private readonly ListBox _defects = new();
    private readonly ListBox _history = new();
    private readonly ListBox _oldDefects = new();
    private readonly TextBlock _oldDetails = Label("");
    private readonly TextBlock _oldTitle = Label("選択した回の不具合（閲覧のみ）");
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private TrialPreferences _preferences = new();
    private TrialProject? _project;
    private TrialCase? _case;
    private bool _publishPending;
    private Task<bool>? _saveInFlight; //!< 同じ試験票への複数の保存を重ねない。
    private bool _allowClose; //!< 非同期保存後の再度のCloseを許可する。
    private bool _refreshing, _dirty, _busy;
    internal Func<bool>? RestoreBusy { get; set; }
    internal bool HasOpenTrial => _busy || _project?.Runs.Values.Any(r => r.Any(x => x.Completed is null)) == true;
    private readonly TextBlock _caseCount = Label("");
    private Button _primary = null!, _pauseButton = null!, _gitButton = null!, _pass = null!, _fail = null!;
    private readonly TextBlock _verdictLabel = Label("未確定");


    internal TestWorkspaceWindow(Checkpoints checkpoints, string dataDirectory, Func<Window, Task> openCheckpointCreator, Func<Button>? createToolsMenu = null, Func<Window, Button>? commonSettings = null, Action<Window>? openIntegrations = null, Func<string>? winMergeExecutable = null, ITrialProjectStore? projects = null)
    {
        _checkpoints = checkpoints;
        _store = new(dataDirectory);
        _projects = projects ?? new WindowsTrialProjectStore();
        _openCheckpointCreator = openCheckpointCreator;
        Title = "かわったよ | 試験ワークスペース";
        Width = 1600; Height = 930; MinWidth = 760; MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _openIntegrations = openIntegrations;
        _winMergeExecutable = winMergeExecutable ?? (() => "");
        var commands = new List<Button> { WorkspaceSettingsMenu() };
        if (commonSettings is not null) commands.Add(commonSettings(this));
        if (createToolsMenu is not null) commands.Add(createToolsMenu());
        Content = WindowCommandBar.Wrap(this, BuildContent(), "collector-caption.png", commands.ToArray());

        _saveTimer.Tick += async (_, _) => { _saveTimer.Stop(); await SaveAsync(); };
        _cases.SelectionChanged += async (_, _) => await SelectCase();
        _filter.TextChanged += (_, _) => BuildTree();
        _unfinished.IsCheckedChanged += (_, _) => BuildTree();
        // TextChanged can arrive after rebinding; write only when the active run actually differs.
        _result.TextChanged += (_, _) =>
        {
            if (_refreshing || Active is not { } run || run.Result == (_result.Text ?? "")) return;
            run.Result = _result.Text ?? ""; _dirty = true; _saved.Text = "保存待ち";
            _saveTimer.Stop(); _saveTimer.Start();
        };
        _history.SelectionChanged += (_, _) =>
        {
            RefreshHistoryDetails();
            if (_refreshing || Active is not null) return;
            var run = Viewed ?? Current;
            var spec = run?.Specification ?? _case;
            _procedure.Text = spec?.Procedure ?? "";
            _criteria.Text = spec?.Criteria ?? "";
            _result.Text = run?.Result ?? "";
            _resultTitle.Text = run is null ? "試験結果" : $"試験結果（第{run.Number}回・仕様v{spec?.Revision}）";
            _verdictLabel.Text = run?.Verdict ?? (Runs.Count > 0 ? "要再試験" : "未確定");
            ShowCapture(run);
        };
        _oldDefects.SelectionChanged += (_, _) => ShowOldDefect();
        Avalonia.Automation.AutomationProperties.SetAutomationId(_result, "TrialResultText");
        ConfigureEvidence();
        Opened += async (_, _) => await Work(_ => LoadLast());
        Closing += HandleTrialClosing;
        Closed += (_, _) => { _diagnostics?.Cancel(); _packetCapture?.RequestStop(); _lifetime.Cancel(); _saveTimer.Stop(); };
        Refresh();
    }

    private List<TrialRun> Runs => _case is { } c && _project is { } p && p.Runs.TryGetValue(c.Key, out var runs) ? runs : [];
    private TrialRun? Current => Active ?? (_case is { } item ? TrialReconcile.Latest(item, Runs) : null);
    private TrialRun? Active => Runs.LastOrDefault() is { Completed: null } run ? run : null;

    private Button WorkspaceSettingsMenu()
    {
        var menu = new MenuFlyout();
        foreach (var (label, execute) in new (string, Func<Task>)[]
        {
            ("試験の実行支援…", ConfigureDiagnostics), ("CSV取り込み設定…", ConfigureCsvImport), ("収集元の設定…", ConfigureTrialSources), ("プレビュー設定…", EditPreviewTypes), ("Git SHAを手入力…", RecordSha), ("提出用エビデンスを開く", OpenSubmission)
        })
        {
            var item = new MenuItem { Header = label };
            item.Click += async (_, _) => await RunUiAction(execute);
            menu.Items.Add(item);
        }
        return new Button { Content = "設定…", Flyout = menu };
    }

    private Control BuildContent()
    {
        var toolbar = new WrapPanel { Children = { CreateImportMenu(), Button("チェックポイントを作成…", () => _openCheckpointCreator(this)), Button("SHAをコピー", CopySha), Button("試験を中止…", AbortTrial) } };
        var grid = new Grid { ColumnSpacing = 1, ColumnDefinitions = new("1.18*,5,3.05*,5,1.32*") };
        grid.ColumnDefinitions[0].MinWidth = 170;
        grid.ColumnDefinitions[2].MinWidth = 280;
        grid.ColumnDefinitions[4].MinWidth = 215;
        var legend = Label("緑：合格　赤：不合格　青：実施中　灰：未判定・中止");
        legend.Margin = new Thickness(5, 3);
        DockPanel.SetDock(legend, PanelDock.Bottom);
        _cases.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        Place(grid, Section("試験項目", new DockPanel { Children = { Top(_filter), Top(Bar(_unfinished, _caseCount)), Top(Bar(Button("挿入…", InsertCase), Button("削除…", DeleteCase))), legend, _cases } }), 0);
        Place(grid, Split(false), 1);
        var reading = new Grid { ColumnDefinitions = new("*,5,*") };
        Avalonia.Automation.AutomationProperties.SetName(_procedure, "試験手順本文");
        Avalonia.Automation.AutomationProperties.SetName(_criteria, "試験規格本文");
        Place(reading, Section("試験手順", _procedure), 0);
        Place(reading, Split(false), 1);
        Place(reading, Section("試験規格", _criteria), 2);
        var center = new Grid { RowDefinitions = new("0.84*,5,1.36*") };
        var evidenceSplitter = Split(true);
        Place(center, new DockPanel { Children = { Top(Bar(Button("手順・規格を編集…", EditCase))), reading } }, 0, 0); Place(center, evidenceSplitter, 0, 1);
        Place(center, EvidencePanel(expanded =>
        {
            // 折りたたみ時には余った高さを原文に戻す。再展開時は直前の比率を復元する。
            if (expanded) center.RowDefinitions[2].Height = _expandedEvidenceHeight;
            else { _expandedEvidenceHeight = center.RowDefinitions[2].Height; center.RowDefinitions[2].Height = GridLength.Auto; }
            evidenceSplitter.IsVisible = expanded;
            center.RowDefinitions[1].Height = new GridLength(expanded ? 5 : 0);
        }), 0, 2);
        Place(grid, center, 2);
        Place(grid, Split(false), 3);
        _retrySave = Button("保存を再試行", async () =>
        {
            if (await SaveAsync() && !_publishPending)
            {
                _retrySave.IsVisible = false;
                _status.Text = "結果CSVを保存しました。";
            }
        });
        _retrySave.IsVisible = false;
        var right = new StackPanel { Spacing = 7, Children = {
            Section(_resultTitle, new StackPanel { Spacing = 4, Children = { Bar(Label("判定："), _verdictLabel, _saved, _retrySave), _result } }),
            Section("今回の不具合", new StackPanel { Children = { Button("追加…", AddDefect), _defects } }),
            Section("実施履歴", new StackPanel { Children = { _history, Button("選択した回のエビデンスを閲覧", ViewHistoricalEvidence) } }),
            Section(_oldTitle, new StackPanel { Children = { _oldDefects, _oldDetails } }) } };
        _defects.MaxHeight = _oldDefects.MaxHeight = 106; _history.MaxHeight = 120;
        Place(grid, new ScrollViewer { Content = right, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, 4);
        _pauseButton = Button("中断して保存", Pause);
        _primary = Button("試験開始", StartTrial);
        _primary.Classes.Add("accent");
        _gitButton = Button("Gitと連携", OpenGitSettings);
        _gitButton.Margin = new Thickness(8, 0, 4, 0);
        _chooseGitCommit = Button("SHAを選択 ▾", OpenRecentGitCommits);
        _saved.Margin = new Thickness(8, 0, 4, 0);
        _pass = Button("合格", () => Finish("合格"));
        _fail = Button("不合格", () => Finish("不合格"));
        _pass[!BackgroundProperty] = DesktopAppearance.Resource(DesktopAppearance.TrialStatusResource("合格"));
        _fail[!BackgroundProperty] = DesktopAppearance.Resource(DesktopAppearance.TrialStatusResource("不合格"));
        _resumeDiagnostics = Button("実行観測を再開", ResumeDiagnostics);
        var actions = new DockPanel { Children = { Right(Bar(_diagnosticsState, _resumeDiagnostics, _pauseButton, _primary, _pass, _fail)), _status } };
        var whole = new Grid { RowDefinitions = new("Auto,Auto,*,Auto"), RowSpacing = 6, Margin = new Thickness(8) };
        Place(whole, toolbar, 0, 0); Place(whole, Bar(_headline, _chooseGitCommit, _gitButton), 0, 1); Place(whole, grid, 0, 2); Place(whole, actions, 0, 3);
        return whole;
    }

    private static GridSplitter Split(bool horizontal) => new() { ResizeDirection = horizontal ? GridResizeDirection.Rows : GridResizeDirection.Columns,
        [!BackgroundProperty] = DesktopAppearance.Resource(DesktopAppearance.Splitter), HorizontalAlignment = horizontal ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
        VerticalAlignment = horizontal ? VerticalAlignment.Center : VerticalAlignment.Stretch, Width = horizontal ? double.NaN : 3, Height = horizontal ? 3 : double.NaN };
    private static TextBox Document() => new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private Button Button(string text, Func<Task> action)
    {
        var button = new Button { Content = text, Padding = new Thickness(8, 4), Margin = new Thickness(0, 0, 4, 0) };
        button.Click += async (_, _) => await RunUiAction(action);
        return button;
    }
    /// @brief ダイアログやファイル選択の非同期エラーをUIイベントの外へ漏らさない。
    private async Task RunUiAction(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception e)
        {
            AppLog.Error("trial.ui.action.failed", e);
            if (!_lifetime.IsCancellationRequested)
            {
                _status.Text = "操作を完了できません：" + e.Message;
            }
        }
    }

    private static Border Section(string text, Control body) => Section(Label(text), body);
    private static Border Section(TextBlock title, Control body)
    {
        title.FontWeight = FontWeight.SemiBold;
        title.Margin = new Thickness(5, 3);
        var header = new Border { [!Border.BackgroundProperty] = DesktopAppearance.Resource(DesktopAppearance.PanelHeader), Child = title };
        return new Border { [!Border.BorderBrushProperty] = DesktopAppearance.Resource(DesktopAppearance.PanelBorder), BorderThickness = new Thickness(1), Margin = new Thickness(2),
            Child = new DockPanel { Children = { Top(header), body } } };
    }
    private static T Top<T>(T control) where T : Control { DockPanel.SetDock(control, PanelDock.Top); return control; }
    private static T Right<T>(T control) where T : Control { DockPanel.SetDock(control, PanelDock.Right); return control; }
    private static WrapPanel Bar(params Control[] controls) { var panel = new WrapPanel(); foreach (var c in controls) panel.Children.Add(c); return panel; }
    private static void Place(Grid grid, Control control, int column, int row = 0)
    {
        Grid.SetColumn(control, column); Grid.SetRow(control, row); grid.Children.Add(control);
    }

    private void BuildTree()
    {
        var before = _case;
        _refreshing = true;
        try
        {
            _cases.Items.Clear();
            var term = _filter.Text?.Trim() ?? "";
            var map = new Dictionary<string, TreeViewItem>();
            TreeViewItem? selected = null;
            int visible = 0;
            foreach (var c in _project?.Cases ?? [])
            {
                var allRuns = _project!.Runs.GetValueOrDefault(c.Key) ?? [];
                var latest = TrialReconcile.Latest(c, allRuns);
                var verdict = allRuns.LastOrDefault() is { Completed: null } ? "実施中" : latest?.Verdict;
                if (verdict is null && allRuns.Any(r => (r.Specification?.Revision ?? 1) != c.Revision)) verdict = "要再試験";
                if (_unfinished.IsChecked == true && verdict is "合格" or "不合格") continue;
                if (term.Length != 0 && !(c.Id + " " + c.Title + " " + c.Major + " " + c.Middle + " " + c.Minor).Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
                var segments = c.Id.Split('-');
                ItemsControl parent = _cases;
                var groups = new[] { c.Major, c.Middle, c.Minor };
                for (int i = 0; i < groups.Length; i++)
                {
                    var prefix = string.Join("-", segments.Take(i + 1));
                    if (!map.TryGetValue(prefix, out var group))
                    {
                        group = TreeRow($"{prefix} {groups[i]}"); group.IsExpanded = true;
                        map.Add(prefix, group); parent.Items.Add(group);
                    }
                    parent = group;
                }
                var item = TreeRow(c.Id + "  " + c.Title);
                item.Tag = c;
                item[!BackgroundProperty] = DesktopAppearance.Resource(DesktopAppearance.TrialStatusResource(verdict));
                Avalonia.Automation.AutomationProperties.SetHelpText(item, verdict ?? "未判定");
                parent.Items.Add(item);
                visible++;
                if (before == c) selected = item;
            }
            _caseCount.Text = $"{visible} / {_project?.Cases.Length ?? 0}件";
            if (selected is not null) { selected.IsSelected = true; _cases.SelectedItem = selected; }
        }
        finally { _refreshing = false; }
    }

    private static TreeViewItem TreeRow(string name)
    {
        var title = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var item = new TreeViewItem { Header = title, Padding = new Thickness(0, 2), MinHeight = 24 };
        ToolTip.SetTip(item, name);
        return item;
    }

    private async Task SelectCase()
    {
        if (_refreshing || _cases.SelectedItem is not TreeViewItem { Tag: TrialCase item } || item == _case) return;
        if (_busy || !await SaveAsync()) { BuildTree(); return; }
        _case = item;
        Refresh();
    }

    private void Refresh()
    {
        _refreshing = true;
        try
        {
            var run = Current;
            _procedure.Text = _case?.Procedure ?? ""; _criteria.Text = _case?.Criteria ?? "";
            _headline.Text = _case is null ? "試験項目を選択してください。" : $"{_case.Id}  {_case.Title}" +
                (run is null ? "  ｜ 未実施" : $"  ｜ 第{run.Number}回  {RunState(run)}  ｜ 実施 {run.Started.ToLocalTime():MM/dd HH:mm}  ｜ 完了 {(run.Completed is { } end ? end.ToLocalTime().ToString("MM/dd HH:mm") : "未記録")}  ｜ Git SHA {ShortSha(run.Sha)}");
            ToolTip.SetTip(_headline, run is null ? null : $"{run.GitNote}\n{run.StopReason}".Trim());
            _primary.IsEnabled = _case is not null;
            _primary.IsVisible = Active is null;
            _primary.Content = run is null ? "試験開始" : "再試験を開始";
            _pass.IsVisible = _fail.IsVisible = Active is not null;
            _pauseButton.IsVisible = Active is not null;
            RefreshGitButton();
            _resultTitle.Text = run is null ? "試験結果" : $"試験結果（第{run.Number}回）";
            _result.IsReadOnly = Active is null; _result.Text = run?.Result ?? "";
            _saved.Text = _dirty ? "未保存" : _publishPending ? "出力待ち" : Active is null ? "" : "保存済み";
            _verdictLabel.Text = run?.Verdict ?? (Runs.Count > 0 ? "要再試験" : "未確定");
            _defects.ItemsSource = run?.Defects.Select((d, i) => $"{i + 1}. {d.Text}").ToArray() ?? [];
            _history.ItemsSource = Runs.AsEnumerable().Reverse().Select(x => new ListBoxItem { Content = $"第{x.Number}回  {RunState(x)}  {x.Started.ToLocalTime():MM/dd HH:mm}  {ShortSha(x.Sha)}", Tag = x }).ToArray();
            _history.SelectedIndex = Current is null && Runs.Count > 0 ? 0 : Runs.Count > 1 ? 1 : -1;
            RefreshHistoryDetails(); RefreshBaseline(); ShowCapture(run);
        }
        finally { _refreshing = false; }
    }

    private static string RunState(TrialRun run) => run.Completed is null ? "実施中" : run.StopReason.Length > 0 ? "中止" : run.Verdict;
    private static string ShortSha(string sha) => sha.Length == 0 ? "未設定" : sha[..Math.Min(8, sha.Length)];
    private TrialRun? Viewed => (_history.SelectedItem as ListBoxItem)?.Tag as TrialRun;

    private void RefreshHistoryDetails()
    {
        _oldTitle.Text = Viewed is { } r ? $"第{r.Number}回の不具合（閲覧のみ）" : "選択した回の不具合（閲覧のみ）";
        _oldDefects.ItemsSource = Viewed?.Defects.Select((d, i) => $"{i + 1}. {d.Text}").ToArray() ?? [];
        _oldDefects.SelectedIndex = Viewed?.Defects.Count > 0 ? 0 : -1;
        ShowOldDefect();
    }

    private void ShowOldDefect()
    {
        var i = _oldDefects.SelectedIndex;
        _oldDetails.Text = Viewed is { } r && i >= 0 && i < r.Defects.Count
            ? $"手順：{r.Defects[i].Procedure}\n規格：{r.Defects[i].Criteria}\n内容：{r.Defects[i].Text}\nエビデンス：{r.Defects[i].EvidencePath ?? "未指定"}" : "";
    }

    internal void AllowCloseForApplicationExit() => _allowClose = true;

    internal async Task<bool> SaveBeforeApplicationExit()
    {
        if (_busy)
        {
            return false;
        }
        await Work(_ => SealDiagnostics());
        return await SaveAsync();
    }

    /// @brief 保存中は閉じず、DB保存に成功したら閉じ直す。CSVの出力待ちは次回起動で再試行する。
    private async void HandleTrialClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_allowClose || !_busy && _saveInFlight is null && !_dirty && !_publishPending && !IsRecordingDiagnostics && _packetOwner is null)
        {
            return;
        }

        args.Cancel = true;
        // 収集中は記録が未確定なので、閉じる操作は次回に委ねる。
        if (!await SaveBeforeApplicationExit())
        {
            return;
        }

        _allowClose = true;
        Dispatcher.UIThread.Post(Close);
    }

    /// @brief UI側で編集を止め、同じ試験票のDB・証跡・CSVをワーカーで順番に更新する。
    private async Task<bool> SaveAsync()
    {
        if (_saveInFlight is { } running)
        {
            return await running;
        }
        if (_project is not { } project || !_dirty && !_publishPending)
        {
            return true;
        }

        var surface = Content as Control;
        var hadFocus = FocusManager?.GetFocusedElement() as Control;
        if (surface is not null)
        {
            surface.IsEnabled = false;
        }

        var save = SaveOnWorker(project, _dirty);
        _saveInFlight = save;
        try
        {
            return await save;
        }
        finally
        {
            _saveInFlight = null;
            if (surface is not null)
            {
                surface.IsEnabled = true;
            }
            if (IsActive && hadFocus is { IsEffectivelyEnabled: true })
            {
                hadFocus.Focus();
            }
        }
    }

    private async Task<bool> SaveOnWorker(TrialProject project, bool writeDatabase)
    {
        // DB保存と外部出力の成否を区別するため、それぞれを待ってからUIに反映する。
        if (writeDatabase)
        {
            try
            {
                await Task.Run(() => _projects.Save(project));
                AppLog.Info("trial.database.saved");
                _dirty = false;
                _publishPending = true;
            }
            catch (Exception e)
            {
                AppLog.Error("trial.database.save_failed", e);
                _retrySave.IsVisible = true;
                _saved.Text = "未保存";
                _status.Text = "試験DBに保存できません：" + e.Message;
                return false;
            }
        }

        try
        {
            await Task.Run(() => _projects.Publish(project));
            AppLog.Info("trial.evidence.published");
            _publishPending = false;
            _retrySave.IsVisible = false;
            _saved.Text = "保存済み";
        }
        catch (Exception e)
        {
            AppLog.Warning("trial.evidence.publish_failed", e);
            _retrySave.IsVisible = true;
            _saved.Text = "出力待ち";
            _status.Text = "試験DBは保存済み。エビデンス・CSVの反映を再試行してください：" + e.Message;
        }
        return true;
    }

    private async Task OpenSubmission()
    {
        if (_project is not { } project || _busy || !await SaveAsync() || _publishPending) return;
        try
        {
            var dir = TrialFolders.Within(TrialFolders.Root(project.ResultPath), TrialFolders.Published);
            Directory.CreateDirectory(dir);
            WindowsShell.OpenFolder(dir);
        }
        catch (Exception e)
        {
            AppLog.Warning("trial.evidence.open_failed", e);
            _status.Text = "提出用フォルダを開けません：" + e.Message;
        }
    }

    private string CapturePath(string id, TrialRun? owner = null)
    {
        id = Guid.ParseExact(id, "N").ToString("N");
        var project = _project ?? throw new IOException("試験票を開いてください。");
        var run = owner ?? project.Runs.Values.SelectMany(x => x).FirstOrDefault(x => x.Captures.Any(c => c.Id == id)) ?? Active;
        if (run is not { EvidenceFolder.Length: > 0 }) return _store.LegacyCapturePath(id);
        if (project.PendingMoves.Length != 0) throw new IOException("エビデンスの反映を再試行してから開いてください。");
        return TrialFolders.Within(TrialFolders.Root(project.ResultPath), Path.Combine(run.EvidenceFolder, TrialFolders.CaptureName(run, id)));
    }

    private async Task Work(Func<CancellationToken, Task> task)
    {
        if (_busy) return;
        _busy = true;
        RefreshEvidenceActions();
        try { await task(_lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            AppLog.Error("trial.work.failed", e);
            if (!_lifetime.IsCancellationRequested)
            {
                _status.Text = e.Message;
            }
        }
        finally { _busy = false; RefreshEvidenceActions(); }
    }
}
