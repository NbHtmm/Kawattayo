using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow
{
    private readonly ComboBox _baseline = new() { MinWidth = 105 };
    private readonly ComboBox _captures = new() { MinWidth = 95, PlaceholderText = "収集結果なし" };
    private readonly ListBox _files = new();
    private readonly TextBox _query = new() { PlaceholderText = "検索語を入力", MinWidth = 35 };
    private readonly TextBox _log = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas") };
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _evidenceTitle = Label("エビデンス");
    private readonly TextBlock _captureSummary = Label("");
    private readonly TextBlock _evidenceHint = Label("");
    private readonly TextBlock _searchFeedback = Label("");
    private Button _collectEvidence = null!, _cancelCollection = null!, _pasteEvidence = null!,
        _searchEvidence = null!, _backToLatest = null!, _previousMatch = null!, _nextMatch = null!;
    private TrialMatch[] _matches = [];
    private int _matchIndex = -1;
    private string? _matchedQuery;
    private GridLength _expandedEvidenceHeight = new(1, GridUnitType.Star);
    private Action<bool>? _evidenceExpansion;
    private Button _evidenceToggle = null!;
    private DockPanel _evidenceSearchRow = null!, _basisRow = null!;
    private WrapPanel _captureCommands = null!;
    private readonly TextBlock _evidenceEmpty = Label("");
    private readonly DockPanel _evidenceBody = new();
    private Bitmap? _bitmap;
    private TrialRun? _evidenceRun;
    private TrialCapture? _capture;
    private bool _changingEvidence;
    private int _previewGeneration;
    private string? _selectedBaseline;
    private CancellationTokenSource? _collection;

    private Control EvidencePanel(Action<bool> expansion)
    {
        _evidenceExpansion = expansion;
        _evidenceToggle = Button("▾", () => { SetEvidenceExpanded(!_evidenceBody.IsVisible); return Task.CompletedTask; });
        AutomationProperties.SetName(_evidenceToggle, "エビデンスの折りたたみ");
        ToolTip.SetTip(_evidenceToggle, "エビデンスを折りたたむ／展開する");
        _evidenceTitle.FontWeight = FontWeight.SemiBold;
        _backToLatest = Button("最新の試験に戻る", () => { ShowCapture(Current); return Task.CompletedTask; });
        var header = new WrapPanel { Margin = new Thickness(5, 2), Children = { _evidenceToggle, _evidenceTitle, _backToLatest } };
        _evidenceTitle.Margin = new Thickness(1, 0, 8, 0);
        _evidenceBody.Margin = new Thickness(6);
        _evidenceBody.Children.Add(Top(BuildEvidenceActions()));
        _evidenceBody.Children.Add(Top(BuildCaptureSelector()));
        _evidenceBody.Children.Add(BuildEvidencePreview());
        return new Border
        {
            [!Border.BorderBrushProperty] = DesktopAppearance.Resource(DesktopAppearance.PanelBorder),
            BorderThickness = new Thickness(1), Margin = new Thickness(2),
            Child = new DockPanel { Children = {
                Top(new Border { [!Border.BackgroundProperty] = DesktopAppearance.Resource(DesktopAppearance.PanelHeader), Child = header }), _evidenceBody } }
        };
    }

    private Control BuildEvidenceActions()
    {
        var reload = Button("↻", () => { RefreshBaseline(); return Task.CompletedTask; });
        AutomationProperties.SetName(reload, "チェックポイント一覧を更新");
        ToolTip.SetTip(reload, "チェックポイント一覧を更新");
        AutomationProperties.SetName(_baseline, "比較基準");
        _collectEvidence = Button("変更ファイルを収集", Collect);
        _collectEvidence.Classes.Add("accent");
        _cancelCollection = Button("中止", () => { _collection?.Cancel(); return Task.CompletedTask; });
        _pasteEvidence = Button("画像を追加…", PasteImage);
        ToolTip.SetTip(_pasteEvidence, "クリップボードから画像を追加");
        var caption = Caption("比較基準");
        DockPanel.SetDock(caption, PanelDock.Left);
        _basisRow = new DockPanel { MaxWidth = 450, HorizontalAlignment = HorizontalAlignment.Left,
            Children = { Right(reload), caption, _baseline } };
        _eventLog = Button("イベントログ…", ShowEventLog);
        _captureCommands = Bar(_collectEvidence, _cancelCollection, _pasteEvidence, _eventLog);
        _captureCommands.VerticalAlignment = VerticalAlignment.Center;
        var toolbar = new Grid { ColumnDefinitions = new("*,Auto"), RowDefinitions = new("Auto,Auto,Auto"),
            RowSpacing = 3, Margin = new Thickness(0, 0, 0, 8) };
        Place(toolbar, _basisRow, 0); Place(toolbar, _captureCommands, 0, 1); Place(toolbar, _evidenceHint, 0, 2);
        Grid.SetColumnSpan(_evidenceHint, 2);
        ArrangeEvidenceToolbar(false);
        toolbar.SizeChanged += (_, e) => ArrangeEvidenceToolbar(e.NewSize.Width >= 650);
        return toolbar;
    }

    private void ArrangeEvidenceToolbar(bool wide)
    {
        // 狭い画面でもメイン操作を横にはみ出させない。通常幅は1行にまとめてプレビューに高さを渡す。
        Grid.SetColumnSpan(_basisRow, wide ? 1 : 2);
        Grid.SetColumn(_captureCommands, wide ? 1 : 0);
        Grid.SetColumnSpan(_captureCommands, wide ? 1 : 2);
        Grid.SetRow(_captureCommands, wide ? 0 : 1);
    }

    private Control BuildCaptureSelector()
    {
        AutomationProperties.SetName(_captures, "収集結果");
        var selector = Bar(Caption("収集結果"), _captures, _captureSummary);
        _captures.MaxWidth = 175;
        _captureSummary.Margin = new Thickness(8, 2, 0, 2);
        selector.Margin = new Thickness(0, 0, 0, 6);
        return selector;
    }

    private Control BuildEvidencePreview()
    {
        AutomationProperties.SetName(_query, "ログの検索語");
        AutomationProperties.SetName(_files, "収集したファイル");
        AutomationProperties.SetName(_log, "ログプレビュー");
        TableRowSurface.ApplyListStyle(_files);
        _searchEvidence = Button("ログを検索", () => Search(_query.Text));
        _previousMatch = Button("‹", () => MoveSearch(-1));
        _nextMatch = Button("›", () => MoveSearch(1));
        AutomationProperties.SetName(_previousMatch, "前の一致");
        AutomationProperties.SetName(_nextMatch, "次の一致");
        ToolTip.SetTip(_previousMatch, "前の一致");
        ToolTip.SetTip(_nextMatch, "次の一致");
        _searchFeedback.Margin = new Thickness(4, 0, 4, 0);
        var commands = new StackPanel { Orientation = Orientation.Horizontal,
            Children = { _searchEvidence, _previousMatch, _nextMatch, _searchFeedback } };
        _evidenceSearchRow = new DockPanel { Children = { Right(commands), _query } };
        _evidenceEmpty.Margin = new Thickness(8);
        var viewer = new Grid { Children = { _evidenceEmpty, _log, _image } };
        var preview = new DockPanel { Children = { Top(_evidenceSearchRow), viewer } };
        var panes = new Grid { ColumnDefinitions = new("1.15*,5,2.85*") };
        Place(panes, Section("変更一覧", _files), 0);
        Place(panes, Split(false), 1);
        Place(panes, preview, 2);
        return panes;
    }

    private static TextBlock Caption(string text)
    {
        var label = Label(text);
        label.Width = 67;
        label.FontWeight = FontWeight.SemiBold;
        return label;
    }

    private void RefreshEvidenceActions()
    {
        bool recording = Active is { } active && active == _evidenceRun;
        bool usableBaseline = _baseline.SelectedItem is ListBoxItem { Tag: CheckpointInfo };
        bool historical = _evidenceRun is not null && _evidenceRun != Current;
        _backToLatest.IsVisible = historical;
        _basisRow.IsVisible = !historical;
        _collectEvidence.IsVisible = _pasteEvidence.IsVisible = !historical;
        _collectEvidence.IsEnabled = !_busy && recording && usableBaseline;
        _pasteEvidence.IsEnabled = !_busy && recording;
        _eventLog.IsEnabled = !_busy && _evidenceRun is not null;
        _resumeDiagnostics.IsVisible = Active is not null && !IsRecordingDiagnostics && _packetOwner is null &&
            (_preferences.DiagnosticsExecutables.Length != 0 || _preferences.CaptureAllPackets);
        _resumeDiagnostics.IsEnabled = !_busy;
        _cancelCollection.IsVisible = _collection is not null;
        _evidenceSearchRow.IsVisible = _capture is not null;
        _query.IsEnabled = _searchEvidence.IsEnabled = !_busy && _capture is not null;
        _captures.IsEnabled = _evidenceRun?.Captures.Count > 0;
        _evidenceHint.Text = historical ? "過去の試験結果を表示中。追加・収集はできません。" :
            _collection is not null ? "比較基準からの変更を確認中…" :
            recording ? usableBaseline ? "" :
                "比較基準がありません。画像の追加はできます。" :
            _case is null ? "試験項目を選んでください。" :
            _evidenceRun is not null ? "収集結果を閲覧できます。新たに収集するには試験を開始してください。" :
            _baseline.SelectedItem is ListBoxItem { Tag: null } && _preferences.EvidenceRoots.Length == 0
                ? "自動で比較基準を作るには「設定」で収集元を指定してください。"
                : "比較基準を選んだら「試験開始」を押してください。";
        _evidenceHint.IsVisible = _evidenceHint.Text.Length > 0;
    }

    private void ClearSearch()
    {
        _matches = [];
        _matchedQuery = null;
        _matchIndex = -1;
        _previousMatch.IsVisible = _nextMatch.IsVisible = _searchFeedback.IsVisible = false;
    }

    private async Task MoveSearch(int delta)
    {
        if (_matches.Length == 0)
        {
            return;
        }
        int next = _matchIndex < 0 ? (delta > 0 ? 0 : _matches.Length - 1) :
            (_matchIndex + delta + _matches.Length) % _matches.Length;
        _matchIndex = next;
        var hit = _matches[next];
        _searchFeedback.Text = $"{next + 1} / {_matches.Length}";
        _changingEvidence = true;
        try { _files.SelectedItem = _files.Items.OfType<ListBoxItem>().FirstOrDefault(x => Equals(x.Tag, hit.File)); }
        finally { _changingEvidence = false; }
        await Preview(hit.File, hit.Line, _matchedQuery);
    }

    private void SetEvidenceExpanded(bool expanded)
    {
        if (_evidenceBody.IsVisible == expanded) return;
        _evidenceBody.IsVisible = expanded;
        _evidenceToggle.Content = expanded ? "▾" : "▸";
        _evidenceExpansion?.Invoke(expanded);
    }

    private void ConfigureEvidence()
    {
        var find = new MenuItem { Header = "選択文字列を収集済みログから検索" };
        // 右クリックでメニューにフォーカスが移る前の選択を保持する。
        string selection = "";
        _criteria.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(_criteria).Properties.IsRightButtonPressed)
                selection = _criteria.SelectedText;
        }, RoutingStrategies.Tunnel);
        _criteria.AddHandler(Control.ContextRequestedEvent, (_, _) =>
        {
            if (_criteria.SelectedText.Length > 0) selection = _criteria.SelectedText;
        }, RoutingStrategies.Tunnel);
        find.Click += async (_, _) =>
        {
            var query = selection; selection = "";
            await Search(query);
        };
        var defectFromCriteria = new MenuItem { Header = "選択箇所から不具合を追加…" };
        defectFromCriteria.Click += async (_, _) => await RunUiAction(AddDefect);
        var defectFromProcedure = new MenuItem { Header = "選択箇所から不具合を追加…" };
        defectFromProcedure.Click += async (_, _) => await RunUiAction(AddDefect);
        _criteria.ContextMenu = new ContextMenu { Items = { find, defectFromCriteria } };
        _procedure.ContextMenu = new ContextMenu { Items = { defectFromProcedure } };
        _baseline.SelectionChanged += (_, _) =>
        {
            if (_refreshing || _changingEvidence || Active is not null) return;
            _selectedBaseline = ((_baseline.SelectedItem as ListBoxItem)?.Tag as CheckpointInfo)?.Id;
            RefreshEvidenceActions();
        };
        _captures.SelectionChanged += (_, _) =>
        {
            if (_changingEvidence) return;
            _capture = (_captures.SelectedItem as ListBoxItem)?.Tag as TrialCapture;
            ShowFiles();
        };
        _files.SelectionChanged += async (_, _) =>
        {
            if (_changingEvidence || (_files.SelectedItem as ListBoxItem)?.Tag is not TrialArtifact item) return;
            // 一覧からファイルを選んでも検索条件は残し、移動ボタンで検索を再開できる。
            await Preview(item);
        };
        _query.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await Search(_query.Text);
        };
        Closed += (_, _) => { _image.Source = null; _bitmap?.Dispose(); };
    }

    internal void SelectCreatedCheckpoint(string id)
    {
        // 実施中の試験の基準は固定し、作成した基準は次の試験から使用できる。
        if (Active is null)
        {
            _selectedBaseline = id;
            RefreshBaseline();
        }
    }

    private void RefreshBaseline()
    {
        _changingEvidence = true;
        try
        {
            var available = _checkpoints.List();
            var frozen = Active is { } run ? BaselineIds(run) : [];
            var options = new List<ListBoxItem>();
            if (Active is null)
            {
                options.Add(new() { Content = "試験開始時の状態を記録（自動）" });
                options.AddRange(available.Select(BaselineOption));
            }
            else
            {
                options.AddRange(frozen.Select(id => available.FirstOrDefault(p => p.Id == id) is { } p
                    ? BaselineOption(p) : new ListBoxItem { Content = "保存済み基準が見つかりません" }));
                if (options.Count == 0) options.Add(new() { Content = "基準なし" });
            }
            _baseline.ItemsSource = options;
            _baseline.SelectedItem = options.FirstOrDefault(x => x.Tag is CheckpointInfo p && p.Id == _selectedBaseline) ?? options.FirstOrDefault();
            _baseline.IsEnabled = _case is not null && Active is null;
        }
        catch (Exception e) { _status.Text = e.Message; }
        finally { _changingEvidence = false; RefreshEvidenceActions(); }
    }

    private static ListBoxItem BaselineOption(CheckpointInfo p)
    {
        var row = new ListBoxItem { Content = $"{p.Name} / {p.TargetCount}対象 / {p.At.ToLocalTime():MM/dd HH:mm}", Tag = p };
        ToolTip.SetTip(row, $"{CheckpointTargets.ScopeText(p)}\n再帰：{p.Recursive}　除外：{string.Join(", ", p.Exclusions)}");
        return row;
    }

    private static string[] BaselineIds(TrialRun run) =>
        run.Baselines.Length > 0 ? run.Baselines : run.Baseline.Length > 0 ? [run.Baseline] : [];

    private void ShowCapture(TrialRun? run)
    {
        _evidenceRun = run;
        _evidenceTitle.Text = run is null ? "エビデンス" : $"エビデンス · 試験 {run.Number} 回目";
        _changingEvidence = true;
        try
        {
            _captures.ItemsSource = run?.Captures.AsEnumerable().Reverse()
                .Select(c => new ListBoxItem { Content = c.At.ToLocalTime().ToString("MM/dd HH:mm:ss") + (c.Outcome.Length > 0 ? $" / {c.Outcome}" : ""), Tag = c }).ToArray() ?? [];
            _captures.SelectedIndex = run?.Captures.Count > 0 ? 0 : -1;
            _capture = run?.Captures.LastOrDefault();
        }
        finally { _changingEvidence = false; }
        ShowFiles();
    }

    private void ShowFiles()
    {
        _previewGeneration++;
        ClearSearch();
        ClearPreview();
        var files = _capture?.Files ?? [];
        _files.ItemsSource = files.Select(FileRow).ToArray();
        _captureSummary.Text = _capture is null ? "" : DescribeCapture(files);

        _evidenceEmpty.Text = files.Count > 0 ? "左の一覧からファイルを選んでください。" :
            _capture is not null ? "この収集結果に表示するファイルはありません。" :
            Active is not null && Active == _evidenceRun ? "収集または画像追加の結果がここに表示されます。" :
            "収集結果を選ぶと、ファイルを確認できます。";
        RefreshEvidenceActions();
    }

    private ListBoxItem FileRow(TrialArtifact file)
    {
        var name = new TextBlock { Text = file.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var status = new TextBlock
        {
            Text = file.Status == "削除・記録のみ" ? "削除" : file.Status,
            TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center
        };
        string color = file.Status == "収集済み" ? "合格" : file.Status is "収集失敗" or "確認不可" ? "不合格" : "未確定";
        var badge = new Border { Padding = new Thickness(3, 1), CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Center, Child = status,
            [!BackgroundProperty] = DesktopAppearance.Resource(DesktopAppearance.TrialStatusResource(color)) };
        var columns = new Grid { ColumnDefinitions = new("*,70"), ColumnSpacing = 4, MinHeight = 24,
            Margin = new Thickness(4, 1) };
        Place(columns, name, 0); Place(columns, badge, 1);
        var row = new ListBoxItem { Content = new TableRowSurface(_files, columns), Tag = file };
        var title = $"{file.Name} ｜ {file.Status}";
        AutomationProperties.SetName(row, title);
        ToolTip.SetTip(row, file.Error is { } error ? $"{title}\n{error}" : title);
        AttachEvidenceMenu(row, file, _evidenceRun, _capture);
        return row;
    }

    private static string DescribeCapture(IReadOnlyList<TrialArtifact> files) =>
        $"保存 {files.Count(f => f.Status == "収集済み")} 件  ·  削除 {files.Count(f => f.Status == "削除・記録のみ")} 件  ·  未保存 {files.Count(f => f.Status is "収集失敗" or "確認不可")} 件";

    private void ClearPreview()
    {
        _image.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
        _image.IsVisible = _log.IsVisible = false;
        _evidenceEmpty.IsVisible = true;
        _log.Text = "";
    }

    private async Task Collect()
    {
        if (Active is not { } run || _evidenceRun != run)
        {
            return;
        }
        await CollectRun(run);
    }

    /// @brief 手動と判定時の自動収集で同じ比較・保存経路を使う。
    private async Task<bool> CollectRun(TrialRun run)
    {
        if (_busy || RestoreBusy?.Invoke() == true || !await SaveAsync())
        {
            return false;
        }
        var baselines = BaselineIds(run);
        if (baselines.Length == 0)
        {
            _status.Text = "この試行には収集基準がありません。収集元の設定は次の試行から適用されます。";
            return false;
        }
        bool saved = false;
        await Work(async stop =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop);
            _collection = linked;
            RefreshEvidenceActions();
            string id = Guid.NewGuid().ToString("N");
            _status.Text = "差分を収集中…";
            try
            {
                var capture = await Task.Run(() => TrialEvidence.Collect(_checkpoints, baselines, id, CapturePath(id), linked.Token));
                if (capture.Outcome is "収集失敗" or "一部成功")
                {
                    AppLog.Warning("trial.evidence.collection_incomplete");
                }
                else if (capture.Outcome == "中止")
                {
                    AppLog.Info("trial.evidence.collection_cancelled");
                }
                else
                {
                    AppLog.Info("trial.evidence.collected");
                }
                run.Captures.Add(capture); _dirty = true;
                saved = await SaveAsync();
                ShowCapture(run);
                if (saved && !_publishPending)
                {
                    _status.Text = $"{capture.Outcome}（差分 {capture.Files.Count} 件）。";
                }
            }
            finally { _collection = null; }
        });
        return saved;
    }

    private Task ViewHistoricalEvidence()
    {
        if (!_busy && Viewed is { } run)
        {
            ShowCapture(run);
            SetEvidenceExpanded(true);
        }
        return Task.CompletedTask;
    }

    private async Task Search(string? input)
    {
        var query = input?.Trim();
        if (string.IsNullOrEmpty(query)) { _status.Text = "検索語を入力するか、試験規格で文字列を選んでください。"; return; }
        if (query.Contains('\n') || query.Contains('\r')) { _status.Text = "検索する文字列は1行にしてください。"; return; }
        if (_capture is not { } capture) { _status.Text = "先にエビデンスを収集してください。"; return; }
        _query.Text = query;
        SetEvidenceExpanded(true);
        await Work(async stop =>
        {
            var extensions = TrialEvidence.Extensions(_preferences.TextExtensions);
            var result = await Task.Run(() => TrialEvidence.Search(CapturePath(capture.Id), capture.Files, extensions, query, stop), stop);
            if (_capture != capture) return;
            ClearSearch();
            _matches = result.Rows;
            _matchedQuery = query;
            _searchFeedback.IsVisible = true;
            _previousMatch.IsVisible = _nextMatch.IsVisible = result.Rows.Length > 1;
            ToolTip.SetTip(_searchFeedback, $"一致 {result.Rows.Length} 件{(result.Limited ? "（表示上限）" : "")} ／ 検索できないファイル {result.Skipped} 件");
            if (result.Rows.Length == 0)
            {
                _searchFeedback.Text = "一致なし";
                if ((_files.SelectedItem as ListBoxItem)?.Tag is TrialArtifact selected)
                {
                    await Preview(selected);
                }
                return;
            }
            await MoveSearch(1);
        });
    }

    private async Task Preview(TrialArtifact item, int? line = null, string? query = null)
    {
        int generation = ++_previewGeneration;
        var capture = _capture;
        if (capture is null) return;
        ClearPreview();
        ToolTip.SetTip(_log, $"{item.Name} ｜ {item.Status}");
        ToolTip.SetTip(_image, item.Name);
        _evidenceEmpty.Text = item.Error ?? (item.Status == "収集済み" ? "読み込み中…" : "このファイルは保存されていません。");
        if (item.Status != "収集済み") return;
        try
        {
            string path = TrialEvidence.ExistingCopy(CapturePath(capture.Id), item);
            string extension = Path.GetExtension(item.Name);
            if (TrialEvidence.Extensions(_preferences.ImageExtensions).Contains(extension))
            {
                byte[] bytes = await TrialEvidence.ReadBounded(path, TrialEvidence.MaxImageBytes, _lifetime.Token);
                if (generation != _previewGeneration) return;
                using var stream = new MemoryStream(bytes);
                using var codec = SkiaSharp.SKCodec.Create(stream);
                if (codec is null || (long)codec.Info.Width * codec.Info.Height > 45_000_000)
                    throw new IOException("対応外の画像、または画素数の上限超過です。");
                using var imageStream = new MemoryStream(bytes);
                _bitmap = Bitmap.DecodeToWidth(imageStream, Math.Min(1400, codec.Info.Width));
                _image.Source = _bitmap; _image.IsVisible = true; _evidenceEmpty.IsVisible = false;
            }
            else if (TrialEvidence.Extensions(_preferences.TextExtensions).Contains(extension))
            {
                byte[] bytes = await TrialEvidence.ReadBounded(path, TrialEvidence.MaxTextBytes, _lifetime.Token);
                var snippet = await Task.Run(() => LogContext(TrialCsv.Decode(bytes), line, query));
                if (generation != _previewGeneration) return;
                _log.Text = snippet.Text;
                _evidenceEmpty.IsVisible = false;
                _log.IsVisible = true;
                if (snippet.Start >= 0)
                {
                    _log.Focus(); _log.CaretIndex = snippet.Start;
                    _log.SelectionStart = snippet.Start; _log.SelectionEnd = snippet.Start + (query?.Length ?? 0);
                }
            }
            else _evidenceEmpty.Text = "プレビュー対象外です。「設定」で拡張子を指定できます。";
        }
        catch (Exception e) when (generation == _previewGeneration && !_lifetime.IsCancellationRequested) { _evidenceEmpty.Text = e.Message; }
        catch (Exception) when (generation != _previewGeneration || _lifetime.IsCancellationRequested) { }
    }

    internal static (string Text, int Start) LogContext(string text, int? match, string? query)
    {
        using var reader = new StringReader(text);
        var output = new System.Text.StringBuilder();
        int first = Math.Max(1, (match ?? 1) - 12), found = -1;
        for (int n = 1; n < first + 240 && reader.ReadLine() is { } row; n++)
        {
            if (n < first) continue;
            int at = n == match && query is not null ? row.IndexOf(query, StringComparison.OrdinalIgnoreCase) : -1;
            int begin = Math.Max(0, at - 100);
            string label = $"{n,6}  ";
            if (at >= 0) found = output.Length + label.Length + at - begin;
            output.Append(label).Append(row.AsSpan(begin, Math.Min(Math.Max(1000, (query?.Length ?? 0) + 100), row.Length - begin))).Append('\n');
        }
        return (output.ToString(), found);
    }

    private async Task EditPreviewTypes()
    {
        if (_busy) return;
        var text = new TextBox { Text = _preferences.TextExtensions };
        var image = new TextBox { Text = _preferences.ImageExtensions };
        var hint = Label("空白またはカンマ区切り。画像に指定しても未対応の形式は表示できません。");
        var dialog = Dialog("エビデンスのプレビュー設定", 580, 265);
        dialog.Content = new StackPanel { Margin = new Thickness(12), Spacing = 6, Children =
        {
            hint, Label("テキスト・ログ検索対象"), text, Label("画像"), image,
            Button("保存", () => {
                var texts = TrialEvidence.Extensions(text.Text ?? "");
                var images = TrialEvidence.Extensions(image.Text ?? "");
                if (texts.Overlaps(images)) hint.Text = "同じ拡張子を両方に指定できません。";
                else dialog.Close(true);
                return Task.CompletedTask;
            })
        }};
        if (!await dialog.ShowDialog<bool>(this)) return;
        var next = _preferences.WithPreviewTypes(text.Text ?? "", image.Text ?? "");
        try { _store.Save(next); _preferences = next; ShowFiles(); }
        catch (Exception e) { _status.Text = e.Message; }
    }

    private async Task PasteImage()
    {
        if (Active is not { } run || _evidenceRun != run || _busy || RestoreBusy?.Invoke() == true || !await SaveAsync()) return;
        await Work(async stop =>
        {
            // 撮影はせず、手動で貼り付けた画像を確認してから保存する。クリップボードは読み取りのみ。
            var clipboard = Avalonia.Controls.TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null || await Avalonia.Input.Platform.ClipboardExtensions.TryGetBitmapAsync(clipboard) is not Bitmap copied)
            { _status.Text = "クリップボードに画像がありません。"; return; }
            using var bitmap = copied;
            var dialog = Dialog("画像をエビデンスに追加", 650, 470);
            var body = new DockPanel { Margin = new Thickness(8) };
            var note = Bar(Label("社内ルールで保存が許可された画像のみ保存してください。"),
                Button("この画像を保存", () => { dialog.Close(true); return Task.CompletedTask; }));
            DockPanel.SetDock(note, PanelDock.Bottom);
            body.Children.Add(note); body.Children.Add(new Image { Source = bitmap, Stretch = Stretch.Uniform });
            dialog.Content = body;
            if (!await dialog.ShowDialog<bool>(this)) return;
            stop.ThrowIfCancellationRequested();
            string id = Guid.NewGuid().ToString("N");
            var folder = CapturePath(id);
            Directory.CreateDirectory(folder);
            const string image = "clipboard.png";
            bitmap.Save(Path.Combine(folder, image), PngBitmapEncoderOptions.Default);
            run.Captures.Add(new(id, DateTimeOffset.UtcNow, [new(image, image, "収集済み", null, Sha256: TrialEvidence.Digest(Path.Combine(folder, image)))], "手動添付"));
            _dirty = true; await SaveAsync(); ShowCapture(run);
        });
    }
}
