using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow
{
    private readonly ComboBox _baseline = new() { MinWidth = 135, MaxWidth = 240 };
    private readonly ComboBox _captures = new() { MinWidth = 125 };
    private readonly ListBox _files = new();
    private readonly ListBox _hits = new();
    private readonly TextBox _query = new() { PlaceholderText = "収集済みログを検索", MinWidth = 150 };
    private readonly TextBox _log = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas") };
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _evidenceTitle = Label("エビデンス");
    private readonly TextBlock _evidenceNote = Label("");
    private readonly TextBlock _captureSummary = Label("");
    private GridLength _expandedEvidenceHeight = new(1, GridUnitType.Star);
    private Action<bool>? _evidenceExpansion;
    private Button _evidenceToggle = null!;
    private readonly TextBlock _historical = Label("");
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
        Avalonia.Automation.AutomationProperties.SetName(_evidenceToggle, "エビデンスの折りたたみ");
        ToolTip.SetTip(_evidenceToggle, "エビデンスを折りたたむ／展開する");
        _evidenceTitle.FontWeight = FontWeight.SemiBold;
        var header = Bar(_evidenceToggle, _evidenceTitle, Label(" 収集基準 "), _baseline,
            Button("基準を再読込", () => { RefreshBaseline(); return Task.CompletedTask; }),
            _captureSummary, Button("差分を収集", Collect), Button("収集を中止", () => { _collection?.Cancel(); return Task.CompletedTask; }), Button("画像を貼り付け…", PasteImage));
        var second = Bar(Label("収集回 "), _captures, Button("今回のエビデンスに戻る", () => { ShowCapture(Current); return Task.CompletedTask; }), _historical);
        var panes = new Grid { ColumnDefinitions = new("0.9*,5,3.4*") };
        Place(panes, _files, 0); Place(panes, Split(false), 1);
        var preview = new Grid();
        preview.Children.Add(_log); preview.Children.Add(_image);
        _image.IsVisible = false;
        _hits.IsVisible = false; _hits.MaxHeight = 110;
        Place(panes, new DockPanel { Children = {
            Top(Bar(_query, Button("検索", () => Search(_query.Text)), Button("検索結果を閉じる", () => { _hits.IsVisible = false; return Task.CompletedTask; }))),
            Top(_evidenceNote), Top(_hits), preview } }, 2);
        _evidenceBody.Children.Add(Top(second)); _evidenceBody.Children.Add(panes);
        return new Border { [!Border.BorderBrushProperty] = DesktopAppearance.Resource(DesktopAppearance.PanelBorder), BorderThickness = new Thickness(1), Margin = new Thickness(2),
            Child = new DockPanel { Children = { Top(new Border { [!Border.BackgroundProperty] = DesktopAppearance.Resource(DesktopAppearance.PanelHeader), Child = header }), _evidenceBody } } };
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
        defectFromCriteria.Click += async (_, _) => await AddDefect();
        var defectFromProcedure = new MenuItem { Header = "選択箇所から不具合を追加…" };
        defectFromProcedure.Click += async (_, _) => await AddDefect();
        _criteria.ContextMenu = new ContextMenu { Items = { find, defectFromCriteria } };
        _procedure.ContextMenu = new ContextMenu { Items = { defectFromProcedure } };
        _baseline.SelectionChanged += (_, _) =>
        {
            if (_refreshing || _changingEvidence || Active is not null) return;
            _selectedBaseline = ((_baseline.SelectedItem as ListBoxItem)?.Tag as CheckpointInfo)?.Id;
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
            // ファイルを直接選んだ場合、以前の検索ヒットを現在の表示対象として強調しない。
            _hits.SelectedItem = null;
            await Preview(item);
        };
        _hits.SelectionChanged += async (_, _) =>
        {
            if ((_hits.SelectedItem as ListBoxItem)?.Tag is not TrialMatch hit) return;
            _changingEvidence = true;
            try { _files.SelectedItem = _files.Items.OfType<ListBoxItem>().FirstOrDefault(x => Equals(x.Tag, hit.File)); }
            finally { _changingEvidence = false; }
            await Preview(hit.File, hit.Line, _query.Text);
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
                options.Add(new() { Content = "試験開始時の状態（自動）" });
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
        finally { _changingEvidence = false; }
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
        _historical.Text = run is not null && run != Current ? "履歴の閲覧中（収集不可）" : "";
        _evidenceTitle.Text = run is null ? "エビデンス" : $"エビデンス（第{run.Number}回）";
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
        _hits.ItemsSource = null; _hits.IsVisible = false;
        ClearPreview();
        var files = _capture?.Files ?? [];
        _files.ItemsSource = files.Select(f =>
        {
            var title = $"{f.Name}  [{f.Status}]";
            var row = new ListBoxItem { Content = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = f };
            ToolTip.SetTip(row, f.Error is { } error ? $"{title}\n{error}" : title);
            return row;
        }).ToArray();
        _evidenceNote.Text = _capture is null ? "まだエビデンスがありません。" : "ファイルを選択すると内容を表示します。";
        _captureSummary.Text = _capture is null ? "" :
            $" 差分 {files.Count}　新規 {files.Count(f => f.ChangeKind == "Added")}　更新 {files.Count(f => f.ChangeKind == "Updated")}　失敗等 {files.Count(f => f.Status is "収集失敗" or "確認不可")}　削除 {files.Count(f => f.Status == "削除・記録のみ")} ";
    }

    private void ClearPreview()
    {
        _image.Source = null; _bitmap?.Dispose(); _bitmap = null; _image.IsVisible = false; _log.IsVisible = true; _log.Text = "";
    }

    private async Task Collect()
    {
        if (Active is not { } run || _evidenceRun != run || _busy || RestoreBusy?.Invoke() == true || !Save()) return;
        var baselines = BaselineIds(run);
        if (baselines.Length == 0) { _status.Text = "この試行には収集基準がありません。収集元の設定は次の試行から適用されます。"; return; }
        await Work(async stop =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop);
            _collection = linked;
            string id = Guid.NewGuid().ToString("N");
            _status.Text = "差分を収集中…";
            try
            {
                var capture = await Task.Run(() => TrialEvidence.Collect(_checkpoints, baselines, id, _store.CapturePath(id), linked.Token));
                run.Captures.Add(capture); _dirty = true;
                bool saved = Save(); ShowCapture(run);
                if (saved) _status.Text = $"{capture.Outcome}（差分 {capture.Files.Count} 件）。";
            }
            finally { _collection = null; }
        });
    }

    private Task ViewHistoricalEvidence()
    {
        if (!_busy && Viewed is { } run) ShowCapture(run);
        return Task.CompletedTask;
    }

    private async Task Search(string? input)
    {
        var query = input?.Trim();
        if (string.IsNullOrEmpty(query)) { _status.Text = "検索する文字列を選択してください。"; return; }
        if (query.Contains('\n') || query.Contains('\r')) { _status.Text = "検索する文字列は1行にしてください。"; return; }
        if (_capture is not { } capture) { _status.Text = "先にエビデンスを収集してください。"; return; }
        _query.Text = query;
        SetEvidenceExpanded(true);
        await Work(async stop =>
        {
            var extensions = TrialEvidence.Extensions(_preferences.TextExtensions);
            var result = await Task.Run(() => TrialEvidence.Search(_store.CapturePath(capture.Id), capture.Files, extensions, query, stop), stop);
            if (_capture != capture) return;
            _hits.ItemsSource = result.Rows.Select(m => new ListBoxItem { Content = $"{m.File.Name}:{m.Line}  {m.Context}", Tag = m }).ToArray();
            _hits.IsVisible = result.Rows.Length > 0;
            if (result.Rows.Length > 0) _hits.SelectedIndex = 0;
            _status.Text = $"検索結果 {result.Rows.Length} 件{(result.Limited ? "（表示上限）" : "")} ／ 読取不能・上限超過 {result.Skipped} 件";
        });
    }

    private async Task Preview(TrialArtifact item, int? line = null, string? query = null)
    {
        int generation = ++_previewGeneration;
        var capture = _capture;
        if (capture is null) return;
        ClearPreview(); _evidenceNote.Text = $"{item.Name} ｜ {item.Status} ｜ {capture.At:HH:mm:ss} {item.Error}";
        if (item.Status != "収集済み") return;
        try
        {
            string path = TrialEvidence.ExistingCopy(_store.CapturePath(capture.Id), item);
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
                _image.Source = _bitmap; _image.IsVisible = true; _log.IsVisible = false;
            }
            else if (TrialEvidence.Extensions(_preferences.TextExtensions).Contains(extension))
            {
                byte[] bytes = await TrialEvidence.ReadBounded(path, TrialEvidence.MaxTextBytes, _lifetime.Token);
                var snippet = await Task.Run(() => LogContext(TrialCsv.Decode(bytes), line, query));
                if (generation != _previewGeneration) return;
                _log.Text = snippet.Text;
                if (snippet.Start >= 0)
                {
                    _log.Focus(); _log.CaretIndex = snippet.Start;
                    _log.SelectionStart = snippet.Start; _log.SelectionEnd = snippet.Start + (query?.Length ?? 0);
                }
            }
            else _evidenceNote.Text += " ｜ プレビュー対象外（設定から拡張子を追加できます）";
        }
        catch (Exception e) when (generation == _previewGeneration && !_lifetime.IsCancellationRequested) { _evidenceNote.Text += " ｜ " + e.Message; }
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
        var next = new TrialPreferences { LastProject = _preferences.LastProject,
            TextExtensions = text.Text ?? "", ImageExtensions = image.Text ?? "" };
        try { _store.Save(next); _preferences = next; ShowFiles(); }
        catch (Exception e) { _status.Text = e.Message; }
    }

    private async Task PasteImage()
    {
        if (Active is not { } run || _evidenceRun != run || _busy || RestoreBusy?.Invoke() == true || !Save()) return;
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
            DockPanel.SetDock(note, Dock.Bottom);
            body.Children.Add(note); body.Children.Add(new Image { Source = bitmap, Stretch = Stretch.Uniform });
            dialog.Content = body;
            if (!await dialog.ShowDialog<bool>(this)) return;
            stop.ThrowIfCancellationRequested();
            string id = Guid.NewGuid().ToString("N");
            var folder = _store.CapturePath(id);
            Directory.CreateDirectory(folder);
            const string image = "clipboard.png";
            bitmap.Save(Path.Combine(folder, image), PngBitmapEncoderOptions.Default);
            run.Captures.Add(new(id, DateTimeOffset.UtcNow, [new(image, image, "収集済み", null)], "手動添付"));
            _dirty = true; Save(); ShowCapture(run);
        });
    }
}