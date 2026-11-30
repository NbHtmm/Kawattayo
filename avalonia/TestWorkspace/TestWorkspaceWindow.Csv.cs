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
        Add("テンプレート生成…", GenerateTemplate);
        Add("バックアップから復元…", () => Import(true));
        return new Button { Content = "試験項目インポート ▾", Flyout = menu, Padding = new Thickness(8, 4),
            Margin = new Thickness(0, 0, 4, 0) };

        void Add(string title, Func<Task> action)
        {
            var item = new MenuItem { Header = title };
            item.Click += async (_, _) => await action();
            menu.Items.Add(item);
        }
    }

    private void LoadLast()
    {
        try { _preferences = _store.Preferences(); RefreshGitButton(); }
        catch (Exception e) { _status.Text = $"設定を読み込めません。結果CSVは直接開けます：{e.Message}"; return; }
        try
        {
            if (_preferences.LastResultPath.Length != 0)
            {
                (_project, _resultRevision) = TrialResultFiles.Read(_preferences.LastResultPath);
                BuildTree(); Refresh();
                ToolTip.SetTip(_saved, _project.ResultPath);
            }
            else if (_preferences.LastProject.Length != 0 && _store.Load(_preferences.LastProject) is { } previous &&
                     File.Exists(previous.CsvPath))
            {
                // 初回移行では既存の結果CSVを優先し、SQLiteで上書きしない。
                OpenSpecification(previous.CsvPath, TrialResultFiles.ReadBytes(previous.CsvPath));
            }
        }
        catch (Exception e) { _status.Text = $"前回の試験を開けません。CSVまたはバックアップを選択してください：{e.Message}"; }
    }

    private async Task Import(bool restore)
    {
        if (_busy || !Save()) return;
        if (HasOpenTrial) { _status.Text = "実施中の試験を完了または中止してから別のCSVを開いてください。"; return; }
        await Work(async stop =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new()
            {
                Title = restore ? "復元する結果CSVのバックアップ" : "試験項目または結果CSVを選択",
                AllowMultiple = false,
                FileTypeFilter = [new(restore ? "結果CSVのバックアップ" : "CSV") { Patterns = restore ? ["*.csv.bak"] : ["*.csv"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            var bytes = await Task.Run(() => TrialResultFiles.ReadBytes(path), stop);
            if (restore)
            {
                // 元のCSVとバックアップを温存するため、復元版は新しい名前に書き出す。
                var restored = TrialResultCsv.Parse(bytes, "");
                var recovered = await PickCsvDestination("復元した結果CSVの保存先", "復元_result.csv");
                if (recovered is null) return;
                restored.ResultPath = recovered;
                var revision = TrialResultFiles.Save(restored, null);
                ShowProject(restored, revision, "バックアップから復元しました。");
            }
            else if (TrialResultCsv.IsResult(bytes))
            {
                ShowProject(TrialResultCsv.Parse(bytes, path), TrialResultFiles.Revision(bytes), "結果CSVを開きました。");
            }
            else
            {
                OpenSpecification(path, bytes);
            }
        });
    }

    private void OpenSpecification(string path, byte[] bytes)
    {
        var result = TrialResultFiles.ResultPath(path);
        if (File.Exists(result))
        {
            var (project, revision) = TrialResultFiles.Read(result);
            ShowProject(project, revision, "既にある結果CSVを開きました。");
            return;
        }

        var cases = TrialCsv.Parse(bytes);
        TrialProject? next = null;
        string? warning = null;
        try { next = _store.Load(TestWorkspaceStore.ProjectKey(path, bytes)); }
        catch (Exception e) { warning = $"旧DBは読み込めませんでした：{e.Message}"; }
        next ??= new TrialProject { CsvPath = path, Cases = cases };
        next.ResultPath = result;
        var created = TrialResultFiles.Save(next, null);
        ShowProject(next, created, warning ?? "結果CSVを作成しました。元のCSVは変更していません。");
    }

    private void ShowProject(TrialProject project, string revision, string message)
    {
        _project = project; _resultRevision = revision; _case = null; _dirty = false;
        _preferences.LastResultPath = project.ResultPath;
        BuildTree(); Refresh();
        ToolTip.SetTip(_saved, project.ResultPath);
        try { _store.Save(_preferences); }
        catch (Exception) { message += " 前回のファイル設定は保存できませんでした。CSVは次回も直接開けます。"; }
        _status.Text = $"{message} （{project.Cases.Length}件） {Path.GetFileName(project.ResultPath)}";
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
        if (_busy || _project is not { } project || !Save()) return;
        if (existing is not null && Active is not null)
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
            : "変更は結果CSVに保存します。元のCSVと試験番号は変えません。");
        var body = new StackPanel { Margin = new Thickness(12), Spacing = 6, Children = { hint } };
        for (int i = 0; i < fields.Length; i++) { body.Children.Add(Label(TrialCsv.Headers[i])); body.Children.Add(fields[i]); }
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
        if (existing is not null) updated[Array.IndexOf(previous, existing)] = edited;
        else updated.Insert(_case is null ? updated.Count : Array.IndexOf(previous, _case) + 1, edited);
        project.Cases = updated.ToArray();
        _dirty = true;
        if (!Save()) { project.Cases = previous; _dirty = false; return; }
        _case = edited; BuildTree(); Refresh();
        _status.Text = "試験項目を結果CSVに保存しました。";
    }

    private async Task DeleteCase()
    {
        if (_busy || _project is not { } project || _case is not { } item || !Save()) return;
        if (Active is not null) { _status.Text = "実施中の試験項目は削除できません。"; return; }
        var dialog = Dialog("試験項目を削除", 540, 190);
        var confirm = Button("項目を削除する", () => { dialog.Close(true); return Task.CompletedTask; });
        dialog.Content = new StackPanel { Margin = new Thickness(12), Spacing = 8, Children = {
            Label($"{item.Id} の項目と実施履歴を結果CSVから削除します。元のCSVと収集済みファイルは変更しません。"), confirm } };
        if (!await dialog.ShowDialog<bool>(this)) return;

        var previous = project.Cases;
        project.Cases = previous.Where(c => c != item).ToArray();
        project.Runs.Remove(item.Id, out var runs);
        _dirty = true;
        if (!Save())
        {
            project.Cases = previous;
            if (runs is not null) project.Runs[item.Id] = runs;
            _dirty = false;
            return;
        }
        _case = null; BuildTree(); Refresh();
        _status.Text = "試験項目を削除しました。直前の状態は .bak に残っています。";
    }
}
