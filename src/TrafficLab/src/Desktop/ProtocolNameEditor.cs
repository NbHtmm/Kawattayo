using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualBasic.FileIO;

namespace TrafficLab;

internal sealed record NamedRow(string Key, string Kind, string Fallback, ProtocolNames Names, string Id = null, int Index = 0)
{
    internal string ReviewKey => Id ?? Key;
    internal string Input => string.IsNullOrWhiteSpace(Names?.Japanese) ? Fallback : Names.Japanese.Trim();
}

internal sealed class ProtocolNameEditor : Form
{
    private const int Japanese = 2, English = 3, Code = 4, Description = 5;
    private readonly DataGridView grid = ScenarioEditor.Grid();
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = Graph.Ink };
    private static readonly TranslationDictionaries dictionaries = new();
    private static bool autoLoadAttempted;
    private CancellationTokenSource running;
    private readonly TranslationReview review;
    private readonly Button accept = Button("採用");
    private readonly Button reject = Button("不採用");
    private readonly Button acceptAll = Button("未確定を一括採用");
    private readonly Button refreshSelected = Button("選択行をAIで翻訳…");
    private readonly Button ai = Button("AIで候補を作成…");
    private const int Proposal = 6, ReviewState = 7;

    internal ProtocolNames[] Result { get; private set; }

    internal ProtocolNameEditor(IReadOnlyList<NamedRow> rows, TranslationReview review = null)
    {
        this.review = review ?? new TranslationReview();
        bool ownsReview = review == null;
        this.review.Changed += RefreshReview;
        Disposed += (_, _) => {
            this.review.Changed -= RefreshReview;
            if (ownsReview) this.review.Dispose();
        };
        Text = "和名・英名・説明";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1300, 590);
        MinimumSize = new Size(790, 370);
        Font = new Font("Yu Gothic UI", 10);
        BackColor = Color.FromArgb(20, 27, 40);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), RowCount = 5, ColumnCount = 1 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        Controls.Add(layout);
        layout.Controls.Add(new Label { Dock = DockStyle.Fill, ForeColor = Graph.Ink,
            Text = "名前を追加しても、既存の形式キー・フィールドキーや送信バイトは変わりません。\n英名は読みやすい名称、コード名は生成コードの型・メンバー名です。空欄だけ補完します。" }, 0, 0);
        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        layout.Controls.Add(top, 0, 1);
        var translate = Button("CSVで空欄を補完");
        var settings = Button("AI接続設定…");
        var dictionary = Button("辞書CSV ▾");
        var dictionaries = new ContextMenuStrip();
        dictionary.Disposed += (_, _) => dictionaries.Dispose();
        foreach (var (kind, title) in new[] { (DictionaryKind.General, "一般語（日→英）"),
            (DictionaryKind.Technical, "専門用語（日→英）"), (DictionaryKind.Code, "略称（英→コード）") })
        {
            var category = new ToolStripMenuItem(title);
            category.DropDownItems.Add("CSVを読み込む…", null, (_, _) => DictionaryFile(kind, save: false));
            category.DropDownItems.Add("CSVを保存…", null, (_, _) => DictionaryFile(kind, save: true));
            dictionaries.Items.Add(category);
        }
        dictionary.Click += (_, _) => dictionaries.Show(dictionary, new Point(0, dictionary.Height));
        top.Controls.AddRange([translate, ai, settings, dictionary]);
        layout.Controls.Add(grid, 0, 2);
        layout.Controls.Add(status, 0, 3);
        grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = false;
        grid.AccessibleName = "名称と説明の一覧";
        AddColumn("対象", 81, readOnly: true);
        AddColumn("定義キー", 185, readOnly: true);
        AddColumn("日本語名", 148);
        AddColumn("英名", 150);
        AddColumn("コード名", 123);
        AddColumn("説明", 200);
        AddColumn("英名の候補", 190, readOnly: true);
        AddColumn("翻訳状態", 92, readOnly: true);
        grid.Columns[Proposal].DisplayIndex = English + 1;
        grid.Columns[ReviewState].DisplayIndex = English + 2;
        grid.Columns[Description].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        grid.Columns[Description].MinimumWidth = 160;
        grid.RowHeadersVisible = false;
        grid.ShowCellToolTips = true;
        foreach (var row in rows)
        {
            int index = grid.Rows.Add(row.Kind, row.Key, row.Names?.Japanese, row.Names?.English, row.Names?.Code, row.Names?.Description);
            grid.Rows[index].Tag = row;
        }
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        layout.Controls.Add(bottom, 0, 4);
        var cancel = Button("キャンセル"); cancel.DialogResult = DialogResult.Cancel;
        var ok = Button("適用");
        bottom.Controls.AddRange([cancel, ok, acceptAll, reject, accept, refreshSelected]);
        accept.Click += (_, _) => ReviewSelection(all: false);
        acceptAll.Click += (_, _) => ReviewSelection(all: true);
        reject.Click += (_, _) => {
            grid.EndEdit();
            if (grid.CurrentRow is { } row && ProposalFor(row) != null)
            {
                row.Tag = SnapshotRow(row);
                this.review.Discard(((NamedRow)row.Tag).ReviewKey);
            }
        };
        grid.SelectionChanged += (_, _) => UpdateReviewButtons();
        grid.CellValueChanged += (_, e) => {
            if (e.RowIndex < 0 || (e.ColumnIndex != Japanese && e.ColumnIndex != English)) return;
            var row = grid.Rows[e.RowIndex];
            if (row.Tag is not NamedRow key) return;
            // An edit invalidates a request already sent for the old source or English value.
            var snapshot = SnapshotRow(row);
            if (this.review.Find(key.ReviewKey, snapshot.Input, snapshot.Names?.English ?? "") == null &&
                !this.review.IsQueued(key.ReviewKey, snapshot.Input, snapshot.Names?.English ?? ""))
                this.review.Invalidate(key.ReviewKey);
            RefreshReview();
        };
        CancelButton = cancel;
        ok.Click += (_, _) => ProtocolFiles.Run(this, "名称の確認", () => {
            if (!grid.EndEdit()) return;
            var result = new List<ProtocolNames>();
            foreach (DataGridViewRow row in grid.Rows)
            {
                var original = (NamedRow)row.Tag;
                var value = SnapshotRow(row).Names;
                if (value?.Code == null && original.Names?.Code == null && original.Names?.English != value?.English)
                {
                    string stable = StableCode(original, original.Names);
                    value = value == null ? ProtocolNames.Create(null, null, stable, null) : value with { Code = stable };
                }
                ProtocolNames.Validate(value, Cell(row, 1));
                result.Add(value);
            }
            Result = result.ToArray();
            DialogResult = DialogResult.OK;
        });

        async Task Work(Func<CancellationToken, Task> action)
        {
            if (running != null) return;
            grid.EndEdit();
            using var operation = new CancellationTokenSource();
            running = operation;
            grid.Enabled = ok.Enabled = translate.Enabled = settings.Enabled = dictionary.Enabled = false;
            UpdateReviewButtons();
            try { await action(operation.Token); }
            catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or JsonException or
                KeyNotFoundException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException)
            {
                if (!IsDisposed) status.Text = ex is InvalidDataException ? ex.Message :
                    "CSV補完が途中で止まりました。入力済みの値はそのままです。";
            }
            finally
            {
                running = null;
                if (!IsDisposed)
                {
                    grid.Enabled = ok.Enabled = translate.Enabled = settings.Enabled = dictionary.Enabled = true;
                    RefreshReview(copyStatus: false);
                }
            }
        }

        translate.Click += async (_, _) => await Work(FillCsv);
        ai.Click += (_, _) => StartAi(selectedOnly: false);
        refreshSelected.Click += (_, _) => StartAi(selectedOnly: true);
        settings.Click += (_, _) => ProtocolFiles.Run(this, "AI接続設定", () => {
            using var editor = new TranslationApiEditor(TranslationApiSettings.Read());
            if (editor.ShowDialog(this) == DialogResult.OK)
                status.Text = "AI接続設定を保存しました。CSV補完は通信しません。";
        });
        FormClosing += (_, _) => running?.Cancel();
        status.Text = "AI候補は採用するまで定義に反映されません。翻訳中も編集や適用ができます。";
        if (!autoLoadAttempted)
        {
            autoLoadAttempted = true;
            foreach (var kind in Enum.GetValues<DictionaryKind>()) LoadBesideExecutable(kind);
        }
        RefreshReview();
    }

    internal static (string English, string Code) FillKnown(NamedRow row, string japanese, string english, string code,
        NameDictionary terms, NameDictionary aliases)
    {
        string input = string.IsNullOrWhiteSpace(japanese) ? row.Fallback : japanese;
        if (string.IsNullOrWhiteSpace(english) && input.Length <= 120)
            english = terms.TranslateKnown(input) ?? "";
        if (string.IsNullOrWhiteSpace(code)) code = aliases.MakeCode(english) ?? "";
        return (english, code);
    }

    private async Task FillCsv(CancellationToken cancel)
    {
        int changed = 0;
        var pending = FillFromCsv(ref changed);
        if (pending.Count == 0) { status.Text = $"{changed} セルを補完しました。"; return; }

        // Only the offline CSV route prompts for dictionary registration.
        status.Text = "未登録語を切り分けています…";
        var bySpan = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string label in pending.Select(item => item.Input).Distinct(StringComparer.Ordinal))
        {
            var spans = dictionaries.UntranslatedSpans(label);
            foreach (string span in spans.Length > 0 ? spans : new[] { label })
            {
                if (!bySpan.TryGetValue(span, out var originals)) bySpan.Add(span, originals = []);
                originals.Add(label);
            }
        }
        var spansToSplit = bySpan.Keys.ToArray();
        var (tokens, windows) = await JapaneseWordSegments.Split(spansToSplit, cancel);
        cancel.ThrowIfCancellationRequested();
        var candidates = new List<UnknownTerm>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < spansToSplit.Length; i++)
        {
            string span = spansToSplit[i];
            string[] unknown = dictionaries.UnknownParts(tokens[i]);
            foreach (string word in unknown.Length == 0 ? new[] { span } : unknown)
                if (seen.Add(word))
                    candidates.Add(new(string.Join(" / ", bySpan[span].Distinct().Take(3)), word));
        }
        using (var editor = new UnknownTermsEditor(candidates, dictionaries, windows))
        {
            if (editor.ShowDialog(this) == DialogResult.OK)
                foreach (var (kind, table) in editor.Result)
                {
                    string path = Path.Combine(AppContext.BaseDirectory, TranslationDictionaries.FileName(kind));
                    ProtocolFiles.WriteAtomic(path, TranslationDictionaries.CsvBytes(table, kind));
                    dictionaries[kind] = table;
                }
        }
        pending = FillFromCsv(ref changed);
        status.Text = $"CSVで {changed} セルを補完しました。未翻訳: {pending.Count} 件。";
    }

    private void StartAi(bool selectedOnly)
    {
        if (review.Running || running != null || !grid.EndEdit()) return;
        ProtocolFiles.Run(this, "AI翻訳の開始", () =>
        {
            var rows = selectedOnly ? new[] { grid.CurrentRow }.Where(row => row != null)
                : grid.Rows.Cast<DataGridViewRow>();
            var inputs = rows.Where(row => ProposalFor(row) == null)
                .Where(row => selectedOnly || Cell(row, English).Length == 0 ||
                    SnapshotRow(row).Input != ((NamedRow)row.Tag).Input)
                .Select(SnapshotRow)
                .Where(row => row.Input.Length is >= 1 and <= 120)
                .Where(row => row.Input.Any(c => c > 127))
                .Select(row => new TranslationReview.Input(row.ReviewKey, row.Input, row.Names?.English ?? "",
                    dictionaries[DictionaryKind.Technical].PreferredTerms(row.Input))).ToArray();
            if (inputs.Length == 0)
            {
                status.Text = "翻訳対象がありません。既存英名を見直すには対象行を選んでください。";
                return;
            }

            var profile = TranslationApiSettings.Read();
            Uri endpoint = profile.Endpoint();
            int count = inputs.Select(input => input.Japanese).Distinct(StringComparer.Ordinal).Count();
            if (MessageBox.Show(this, $"名称 {count} 件と該当する専門用語を次のAPIに送ります。\n" +
                    $"送信先: {endpoint.GetLeftPart(UriPartial.Authority)}\nモデル: {profile.Model}\n" +
                    "社内の名称を送ってよい接続先か確認してください。",
                    "AI翻訳データの送信", MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            _ = review.Start(inputs, async cancel =>
            {
                if (endpoint.IsLoopback && endpoint.Port == 11434 &&
                    !(await LocalNameTranslator.FindModels(cancel)).Contains(profile.Model, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("そのOllamaモデルのローカルファイルを確認できません。ダウンロード済みのモデル名を指定してください。");
            }, (batch, cancel) => TranslationApi.Translate(profile, batch, cancel));
        });
    }

    private static NamedRow SnapshotRow(DataGridViewRow row) => ((NamedRow)row.Tag) with
    {
        Names = ProtocolNames.Create(Cell(row, Japanese), Cell(row, English), Cell(row, Code), Cell(row, Description))
    };

    private string ProposalFor(DataGridViewRow row)
    {
        var value = SnapshotRow(row);
        return review.Find(value.ReviewKey, value.Input, value.Names?.English ?? "");
    }

    private void RefreshReview() => RefreshReview(copyStatus: true);

    private void RefreshReview(bool copyStatus)
    {
        if (IsDisposed) return;
        foreach (DataGridViewRow row in grid.Rows)
        {
            var value = SnapshotRow(row);
            string proposal = ProposalFor(row);
            var failure = review.FindFailure(value.ReviewKey, value.Input, value.Names?.English ?? "");
            var english = row.Cells[English];
            english.ToolTipText = failure?.Tooltip ?? "";
            english.Style.BackColor = english.Style.SelectionBackColor =
                failure != null ? Color.FromArgb(241, 177, 181) : Color.Empty;
            english.Style.ForeColor = english.Style.SelectionForeColor =
                failure != null ? Color.FromArgb(70, 19, 24) : Color.Empty;
            bool waiting = review.IsQueued(value.ReviewKey, value.Input, value.Names?.English ?? "");
            row.Cells[Proposal].Value = proposal;
            row.Cells[ReviewState].Value = proposal != null ? "未確定" : waiting ? "翻訳中" : failure != null ? "翻訳失敗" :
                value.Names?.English != null && value.Input != ((NamedRow)row.Tag).Input ? "和名変更" : "";
            foreach (int column in new[] { Proposal, ReviewState })
            {
                var style = row.Cells[column].Style;
                style.BackColor = style.SelectionBackColor = proposal != null ? Color.FromArgb(250, 220, 128) : Color.Empty;
                style.ForeColor = style.SelectionForeColor = proposal != null ? Color.FromArgb(47, 35, 8) : Color.Empty;
            }
        }
        if (copyStatus && review.Status.Length > 0 && running == null) status.Text = review.Status;
        UpdateReviewButtons();
    }

    private void UpdateReviewButtons()
    {
        ai.Enabled = !review.Running && running == null;
        refreshSelected.Enabled = ai.Enabled && grid.CurrentRow != null;
        accept.Enabled = reject.Enabled = running == null && grid.CurrentRow is { Tag: NamedRow } row && ProposalFor(row) != null;
        int count = grid.Rows.Cast<DataGridViewRow>().Count(row => ProposalFor(row) != null);
        acceptAll.Text = count == 0 ? "未確定を一括採用" : $"未確定を一括採用 ({count})";
        acceptAll.Enabled = running == null && count != 0;
    }

    private void ReviewSelection(bool all)
    {
        if (!grid.EndEdit()) return;
        var targets = all ? grid.Rows.Cast<DataGridViewRow>().ToArray() : new[] { grid.CurrentRow };
        foreach (var row in targets)
        {
            if (row == null || ProposalFor(row) is not { } proposal) continue;
            var original = (NamedRow)row.Tag;
            var value = SnapshotRow(row).Names;
            if (Cell(row, Code).Length == 0) row.Cells[Code].Value = StableCode(original, value);
            row.Cells[English].Value = proposal;
            // Update the comparison baseline so that accepting clears the inline hint.
            row.Tag = SnapshotRow(row);
            review.Discard(original.ReviewKey);
        }
        RefreshReview(copyStatus: false);
    }

    private static string StableCode(NamedRow row, ProtocolNames names) =>
        NamedCodeGenerator.BaseSymbol(names, row.Fallback, row.Kind == "フィールド" ? "Field" : "Type", row.Index);

    private List<(DataGridViewRow Row, string Input)> FillFromCsv(ref int changed)
    {
        var pending = new List<(DataGridViewRow, string)>();
        foreach (DataGridViewRow row in grid.Rows)
        {
            var key = (NamedRow)row.Tag;
            string japanese = Cell(row, Japanese), english = Cell(row, English);
            string input = japanese.Length == 0 ? key.Fallback : japanese;
            string translated = english.Length == 0 ? dictionaries.Translate(input) : english;
            if (translated != null) Apply(row, translated, ref changed);
            else if (input.Length is >= 1 and <= 120) pending.Add((row, input));
        }
        return pending;
    }

    private static void Apply(DataGridViewRow row, string english, ref int changed)
    {
        if (Cell(row, English).Length == 0) { row.Cells[English].Value = english; changed++; }
        if (Cell(row, Code).Length == 0 && dictionaries[DictionaryKind.Code].MakeCode(english) is { } alias)
        { row.Cells[Code].Value = alias; changed++; }
    }

    private void LoadBesideExecutable(DictionaryKind kind)
    {
        string path = Path.Combine(AppContext.BaseDirectory, TranslationDictionaries.FileName(kind));
        if (!File.Exists(path) && kind == DictionaryKind.Technical)
            path = Path.Combine(AppContext.BaseDirectory, "japanese-to-english.csv");
        if (!File.Exists(path)) return;
        try { dictionaries[kind] = NameDictionary.Read(path, kind == DictionaryKind.Code); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or MalformedLineException)
        {
            status.Text = $"{Path.GetFileName(path)} を読み込めないため同梱の辞書を使用します。";
        }
    }

    private void DictionaryFile(DictionaryKind kind, bool save)
    {
        try
        {
            using FileDialog dialog = save ? new SaveFileDialog { AddExtension = true } : new OpenFileDialog { CheckFileExists = true };
            dialog.Filter = "CSV (*.csv)|*.csv"; dialog.DefaultExt = "csv"; dialog.FileName = TranslationDictionaries.FileName(kind);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (save)
            {
                ProtocolFiles.WriteAtomic(dialog.FileName, TranslationDictionaries.CsvBytes(dictionaries[kind], kind));
                status.Text = "CSVを保存しました。";
            }
            else
            {
                var table = NameDictionary.Read(dialog.FileName, kind == DictionaryKind.Code);
                dictionaries[kind] = table;
                status.Text = $"CSVを読み込みました（{table.Rows.Count()} 件）。既存の入力値は変更していません。";
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or MalformedLineException)
        { MessageBox.Show(this, ex.Message, "辞書CSV", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private static string Cell(DataGridViewRow row, int i) => Convert.ToString(row.Cells[i].Value)?.Trim() ?? "";
    private static Button Button(string label) => new() { Text = label, AutoSize = true };
    private void AddColumn(string label, int width, bool readOnly = false) =>
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = label, Width = width, ReadOnly = readOnly,
            MaxInputLength = label == "説明" ? 500 : 120, SortMode = DataGridViewColumnSortMode.NotSortable });
}
