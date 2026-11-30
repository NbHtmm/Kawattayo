using Avalonia;
using Avalonia.Controls;

using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow
{
    private Button CreateImportMenu()
    {
        var menu = new MenuFlyout();
        Add("CSVを選択…", () => Import(false));
        Add("差分取り込み…", () => Import(false, true));
        Add("テンプレート生成…", GenerateTemplate);
        Add("バックアップから復元…", () => Import(true));
        return new Button { Content = "試験項目インポート ▾", Flyout = menu, Padding = new Thickness(8, 4),
            Margin = new Thickness(0, 0, 4, 0) };

        void Add(string title, Func<Task> action)
        {
            var item = new MenuItem { Header = title };
            item.Click += async (_, _) => await RunUiAction(action);
            menu.Items.Add(item);
        }
    }

    private async Task LoadLast()
    {
        try { _preferences = _store.Preferences(); RefreshGitButton(); }
        catch (Exception e) { _status.Text = $"設定を読み込めません。結果CSVは直接開けます：{e.Message}"; return; }
        try
        {
            if (_preferences.LastResultPath.Length != 0)
            {
                var previousResult = await Task.Run(() => _projects.Open(_preferences.LastResultPath));
                await ShowProjectAsync(previousResult, "前回の試験票を開きました。", previousResult.Generation == 0);
            }
            else if (_preferences.LastProject.Length != 0 && _store.Load(_preferences.LastProject) is { } previous &&
                     File.Exists(previous.CsvPath))
            {
                // 初回移行では既存の結果CSVを優先し、SQLiteで上書きしない。
                await OpenSpecification(previous.CsvPath, TrialResultFiles.ReadBytes(previous.CsvPath));
            }
        }
        catch (Exception e) { _status.Text = $"前回の試験を開けません。CSVまたはバックアップを選択してください：{e.Message}"; }
    }

    private async Task Import(bool restore, bool compare = false)
    {
        if (_busy || !await SaveAsync()) return;
        if (HasOpenTrial) { _status.Text = "実施中の試験を完了または中止してから別のCSVを開いてください。"; return; }
        await Work(async stop =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new()
            {
                Title = restore ? "復元用CSVまたはバックアップを選択" : compare ? "改訂した試験仕様CSVを選択" : "試験項目または結果CSVを選択",
                AllowMultiple = false,
                FileTypeFilter = [new(restore ? "結果CSVのバックアップ" : "CSV") { Patterns = restore ? ["*.csv", "*.csv.bak"] : compare ? ["*.csv"] : ["*.csv", "*.kwtest"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            if (!restore && !compare && Path.GetExtension(path).Equals(".kwtest", StringComparison.OrdinalIgnoreCase))
            {
                var existing = await Task.Run(() => _projects.Open(Path.ChangeExtension(path, ".csv")), stop);
                await ShowProjectAsync(existing, "試験DBを開きました。");
                return;
            }
            var bytes = await Task.Run(() => TrialResultFiles.ReadBytes(path), stop);
            if (restore)
                await RestoreTrial(path, bytes);
            else if (compare)
            {
                if (_project is not { } current) throw new IOException("先に比較元の試験票を開いてください。");
                var source = await ReadSpecification(bytes, allowEmpty: true, stop);
                var next = await ReviewImport(current, source);
                if (next is not null) await ShowProjectAsync(next, "CSVの差分を適用しました。", true);
            }
            else if (TrialResultCsv.IsProjection(bytes) || TrialResultCsv.IsResult(bytes))
            {
                var existing = await Task.Run(() => _projects.Open(path), stop);
                await ShowProjectAsync(existing, "試験票を開きました。", existing.Generation == 0);
            }
            else await OpenSpecification(path, bytes);
        });
    }

    private async Task<TrialCase[]> ReadSpecification(byte[] bytes, bool allowEmpty, CancellationToken stop)
    {
        var settings = _preferences.CsvImport;
        try
        {
            var result = await Task.Run(() => TrialCsv.Parse(bytes, allowEmpty, settings), stop);
            AppLog.Info("trial.csv.specification.parsed");
            return result;
        }
        catch (Exception error) when (error is IOException or ArgumentException)
        {
            AppLog.Warning("trial.csv.specification.invalid", error);
            throw;
        }
    }

    private async Task OpenSpecification(string path, byte[] bytes)
    {
        var result = TrialResultFiles.ResultPath(path);
        var source = await ReadSpecification(bytes, allowEmpty: false, _lifetime.Token);
        if (File.Exists(TrialSheetFiles.Database(result)) || File.Exists(result))
        {
            var project = await Task.Run(() => _projects.Open(result));
            if (project.Source.Select(c => c with { ItemKey = "", Revision = 1 }).SequenceEqual(source))
            {
                await ShowProjectAsync(project, "既存の試験票を開きました。", project.Generation == 0);
                return;
            }
            var next = await ReviewImport(project, source);
            if (next is not null) await ShowProjectAsync(next, "CSVの差分を適用しました。", true);
            return;
        }
        var created = _store.Load(TestWorkspaceStore.ProjectKey(path, bytes)) ??
            new TrialProject { CsvPath = path, Cases = source };
        created.ResultPath = result;
        TrialSheetFiles.NormalizeLegacy(created);
        await ShowProjectAsync(created, "試験票を作成しました。元のCSVは変更していません。", true);
    }

    private async Task ShowProjectAsync(TrialProject project, string message, bool save = false)
    {
        if (save)
        {
            // Opening a different project must not replace the current UI until its DB commit succeeds.
            await Task.Run(() =>
            {
                if (project.Generation == 0)
                {
                    TrialSheetFiles.ImportLegacyEvidence(project, _store.LegacyCapturePath);
                }
                _projects.Save(project);
            });
        }
        _project = project; _case = null; _dirty = false; _publishPending = true;
        _preferences.LastResultPath = project.ResultPath;
        _status.Text = $"{message} （{project.Cases.Length}件） {Path.GetFileName(project.ResultPath)}";
        await SaveAsync();
        BuildTree(); Refresh();
        ToolTip.SetTip(_saved, project.ResultPath);
        try { _store.Save(_preferences); }
        catch (IOException) { /* The project can still be opened directly. */ }
    }

    private async Task RestoreTrial(string path, byte[] bytes)
    {
        if (!TrialSheetFiles.IsRecovery(bytes))
        {
            var legacy = TrialResultCsv.Parse(bytes, "");
            var recovered = await PickCsvDestination("復元した結果CSVの保存先", "復元_result.csv");
            if (recovered is null) return;
            if (File.Exists(recovered) || File.Exists(TrialSheetFiles.Database(recovered)))
                throw new IOException("復元先には新しい名前を指定してください。");
            legacy.ResultPath = recovered;
            TrialSheetFiles.NormalizeLegacy(legacy);
            await ShowProjectAsync(legacy, "旧バックアップから復元しました。", true);
            return;
        }
        string recovery = path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ? path[..^4] : path;
        const string suffix = ".recovery.csv";
        if (!recovery.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            throw new IOException("復元用CSVは試験票のフォルダに元の名前で置いてください。");
        string result = recovery[..^suffix.Length] + ".csv";
        var destination = await PickCsvDestination("復元した結果CSVの保存先", "復元_result.csv");
        if (destination is null) return;
        var p = await Task.Run(() => TrialSheetFiles.RestoreToNew(bytes, result, destination, _lifetime.Token));
        await ShowProjectAsync(p, "復元用CSVから新しい試験票を復元しました。", true);
    }

    private async Task GenerateTemplate()
    {
        if (_busy) return;
        await Work(_ => GenerateTemplateCore());
    }

    private async Task GenerateTemplateCore()
    {
        var path = await PickCsvDestination("試験項目テンプレートの保存先", "試験項目テンプレート.csv");
        if (path is null) return;
        TrialResultFiles.Write(path, TrialCsv.EncodeRows([TrialCsv.Headers]));
        _status.Text = $"ヘッダー付きテンプレートを作成しました：{Path.GetFileName(path)}";
    }

    private async Task<string?> PickCsvDestination(string title, string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new() { Title = title, SuggestedFileName = suggestedName,
            DefaultExtension = "csv", FileTypeChoices = [new("CSV") { Patterns = ["*.csv"] }] });
        if (file?.TryGetLocalPath() is not { } path) return null;
        if (!string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
            throw new IOException("保存先の拡張子は .csv にしてください。");
        return path;
    }

    private Task InsertCase() => ChangeCase(null);

    private Task EditCase() => _case is { } item ? ChangeCase(item) : Task.CompletedTask;

    private async Task ChangeCase(TrialCase? existing)
    {
        if (_busy || _project is not { } project || !await SaveAsync()) return;
        if (HasOpenTrial)
        {
            _status.Text = "試験記録と手順・規格がずれないよう、実施中は項目を編集できません。";
            return;
        }

        var dialog = Dialog(existing is null ? "試験項目を挿入" : "試験項目を編集", 670, 660);
        var values = existing is null ? new string[7] : new[] { existing.Id, existing.Major, existing.Middle,
            existing.Minor, existing.Title, existing.Procedure, existing.Criteria };
        var fields = values.Select((value, index) => new TextBox { Text = value ?? "", IsReadOnly = index == 0 && existing is not null,
            AcceptsReturn = index >= 5, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinHeight = index >= 5 ? 80 : 28 }).ToArray();
        for (int i = 0; i < fields.Length; i++)
            Avalonia.Automation.AutomationProperties.SetAutomationId(fields[i], $"TrialCaseField{i}");
        fields[0].PlaceholderText = "例：1-2-3-4";
        var hint = Label(existing is null ? "選択中の項目の直後に挿入します。未選択なら末尾に追加します。"
            : "変更は試験票に保存します。元のCSVは変更しません。");
        var body = new StackPanel { Margin = new Thickness(12), Spacing = 6, Children = { hint } };
        for (int i = 0; i < fields.Length; i++) { body.Children.Add(Label(TrialCsv.Headers[i])); body.Children.Add(fields[i]); }
        var editorial = new CheckBox { Content = "表記のみ修正（再試験不要）", IsVisible = existing is not null };
        body.Children.Add(editorial);
        TrialCase? edited = null;
        body.Children.Add(Button("保存", () =>
        {
            try
            {
                var ids = project.Cases.Where(c => c != existing).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                edited = TrialCsv.CreateCase(fields.Select(x => x.Text ?? "").ToArray(), ids, 1);
                dialog.Close(true);
            }
            catch (IOException e) { hint.Text = e.Message; }
            return Task.CompletedTask;
        }));
        dialog.Content = new ScrollViewer { Content = body };
        if (!await dialog.ShowDialog<bool>(this) || edited is null) return;

        var previous = project.Cases;
        var updated = previous.ToList();
        edited = existing is not null ? TrialReconcile.Revise(existing, edited, editorial.IsChecked == true) : TrialReconcile.NewItem(edited);
        if (existing is not null) updated[Array.IndexOf(previous, existing)] = edited;
        else updated.Insert(_case is null ? updated.Count : Array.IndexOf(previous, _case) + 1, edited);
        project.Cases = existing is null ? TrialReconcile.Renumber(updated, previous) : updated.ToArray();
        _dirty = true;
        if (!await SaveAsync()) { project.Cases = previous; _dirty = false; return; }
        _case = project.Cases.Single(c => c.Key == edited.Key); BuildTree(); Refresh();
        if (!_publishPending) _status.Text = "試験項目を保存しました。";
    }

    private async Task DeleteCase()
    {
        if (_busy || _project is not { } project || _case is not { } item || !await SaveAsync()) return;
        if (HasOpenTrial) { _status.Text = "試験の実施中は項目を削除できません。"; return; }
        var dialog = Dialog("試験項目を削除", 540, 190);
        var confirm = Button("項目を削除する", () => { dialog.Close(true); return Task.CompletedTask; });
        dialog.Content = new StackPanel { Margin = new Thickness(12), Spacing = 8, Children = {
            Label($"{item.Id} の項目を現行一覧から外します。実施履歴とエビデンスは退避し、残った項目を再採番します。"), confirm } };
        if (!await dialog.ShowDialog<bool>(this)) return;

        var previous = project.Cases;
        var oldArchived = project.Archived;
        project.Archived = [..project.Archived, item];
        project.Cases = TrialReconcile.Renumber(previous.Where(c => c != item), previous);
        _dirty = true;
        if (!await SaveAsync())
        {
            project.Cases = previous;
            project.Archived = oldArchived;
            _dirty = false;
            return;
        }
        _case = null; BuildTree(); Refresh();
        if (!_publishPending) _status.Text = "試験項目を現行一覧から外しました。履歴と証跡は保存されています。";
    }
}
