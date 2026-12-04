using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace TrafficLab;

internal sealed class ScenarioEditor : Form
{
    private readonly FormatDesigner designer;
    private readonly DataGridView rules = Grid();
    private readonly bool relay;
    public ProtocolScenario Result { get; private set; }

    public ScenarioEditor(ProtocolScenario source, bool relay, bool readOnly = false, string registrationDirectory = null)
    {
        this.relay = relay;
        Text = relay ? "中継ノード  /  メッセージとシーケンス" : "対向模擬ノード  /  メッセージとシーケンス";
        AccessibleName = "メッセージとシーケンス";
        Font = new Font("Yu Gothic UI", 10);
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(850, 510);
        ClientSize = new Size(1060, 640);
        BackColor = Color.FromArgb(20, 27, 40);
        ForeColor = Graph.Ink;

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        Controls.Add(layout);
        layout.Controls.Add(tabs, 0, 0);
        designer = new FormatDesigner(readOnly);
        var formatPage = new TabPage("メッセージ形式") { BackColor = Color.FromArgb(20, 27, 40), Padding = new Padding(8) };
        formatPage.Controls.Add(designer);
        tabs.TabPages.Add(formatPage);
        designer.FormatRenamed += UpdateFormatReferences;
        designer.FieldRenamed += UpdateFieldReferences;
        designer.ExportDefinitions += () => ProtocolFiles.SaveDefinitions(this, designer);
        designer.ImportDefinitions += () => ProtocolFiles.LoadDefinitions(this, designer);
        AddTab(tabs, "応答シーケンス", rules,
            "最上段の状態から始まり、同じ状態の行を上から照合します。条件・値はセルをダブルクリックして編集します。\n" +
            (relay ? "中継先は構成図で接続。応答形式が空欄なら転送のみ。書換値は変更するフィールドだけ指定します。"
                   : "応答形式が空欄なら無応答。応答の値は長さフィールド以外をすべて指定します。"));

        Columns(rules, ("状態", 94), ("受信形式", 97), ("ルール名", 120), ("受信条件", 145),
            ("応答形式", 97), (relay ? "要求書換" : "応答値", 164));
        if (relay) Columns(rules, ("応答書換", 164));
        Columns(rules, ("遷移先 (空=維持)", 137));
        rules.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "無応答", Width = 70 });

        foreach (int column in relay ? new[] { 3, 5, 6 } : new[] { 3, 5 })
            rules.Columns[column].ReadOnly = true;
        rules.CellDoubleClick += (_, e) => {
            if (!readOnly && e.RowIndex >= 0 && IsValueColumn(e.ColumnIndex))
                OpenBuilder(rules.Rows[e.RowIndex], e.ColumnIndex);
        };
        rules.KeyDown += (_, e) => {
            var cell = rules.CurrentCell;
            if (!readOnly && e.KeyCode == Keys.F2 && cell != null && IsValueColumn(cell.ColumnIndex))
            {
                e.SuppressKeyPress = true;
                OpenBuilder(rules.Rows[cell.RowIndex], cell.ColumnIndex);
            }
        };

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        layout.Controls.Add(actions, 0, 1);
        var cancel = Button(readOnly ? "閉じる" : "キャンセル"); cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.Add(cancel); CancelButton = cancel;
        var save = Button("登録"); save.Enabled = !readOnly; actions.Controls.Add(save);
        var validate = Button("入力を確認"); validate.Enabled = !readOnly; actions.Controls.Add(validate);
        var sample = Button("サンプルに置換…"); sample.Enabled = !readOnly; actions.Controls.Add(sample);
        var compose = Button("メッセージ作成…"); actions.Controls.Add(compose);
        compose.Click += (_, _) => OpenBuilder();
        var export = Button("コード生成 ▾"); actions.Controls.Add(export);
        var exports = new ContextMenuStrip();
        exports.Items.Add("編集中の定義から C# ソース (.cs)", null, (_, _) => ExportCodec(portable: false));
        exports.Items.Add("編集中の定義から C / C++・Python・C# (.zip)", null, (_, _) => ExportCodec(portable: true));
        if ((registrationDirectory ?? Environment.GetEnvironmentVariable(CaptureRegistrationEditor.DirectoryVariable)) is { Length: > 0 } registrations)
        {
            var register = Button("通信マップに登録…");
            actions.Controls.Add(register);
            register.Click += (_, _) =>
                ProtocolFiles.Run(this, "通信マップに登録", () =>
                {
                    using var editor = new CaptureRegistrationEditor(designer.Snapshot(), registrations);
                    editor.ShowDialog(this);
                });
        }
        exports.Items.Add("定義JSONから多言語コードを生成…", null, (_, _) =>
            ProtocolFiles.Run(this, "コード生成", () => {
                string path = ProtocolFiles.ChooseDefinition(this);
                if (path != null) SaveCodec(ProtocolDocument.Load(path), portable: true);
            }));
        export.Click += (_, _) => exports.Show(export, new Point(0, export.Height));
        export.Disposed += (_, _) => exports.Dispose();
        var editValues = Button("選択セルの値を編集…"); editValues.Enabled = !readOnly; actions.Controls.Add(editValues);
        editValues.Click += (_, _) => {
            var cell = rules.CurrentCell;
            if (cell != null && tabs.SelectedIndex == 1 && IsValueColumn(cell.ColumnIndex))
                OpenBuilder(rules.Rows[cell.RowIndex], cell.ColumnIndex);
        };
        void UpdateEditButton() => editValues.Visible = !readOnly && tabs.SelectedIndex == 1 &&
            rules.CurrentCell != null && IsValueColumn(rules.CurrentCell.ColumnIndex);
        tabs.SelectedIndexChanged += (_, _) => {
            export.Visible = tabs.SelectedIndex == 0;
            UpdateEditButton();
        };
        rules.SelectionChanged += (_, _) => UpdateEditButton();
        UpdateEditButton();
        save.Click += (_, _) => Check(commit: true);
        validate.Click += (_, _) => Check(commit: false);
        sample.Click += (_, _) => {
            if (MessageBox.Show(this, "編集欄をサンプルで置き換えますか？", Text,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK) Populate(ProtocolScenario.Example(relay));
        };
        Populate(source);
        rules.ReadOnly = readOnly;
        rules.AllowUserToDeleteRows = rules.AllowUserToAddRows = !readOnly;
    }

    private static Button Button(string text) => new() { Text = text, AutoSize = true, MinimumSize = new Size(90, 32) };
    internal static DataGridView Grid()
    {
        var grid = new DataGridView {
            Dock = DockStyle.Fill, AllowUserToResizeRows = false, EnableHeadersVisualStyles = false,
            BackgroundColor = Color.FromArgb(20, 27, 40), GridColor = Color.FromArgb(53, 66, 84),
            RowHeadersWidth = 38, EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2,
            ColumnHeadersHeight = 32, RowTemplate = { Height = 29 }
        };
        grid.DefaultCellStyle.BackColor = Color.FromArgb(26, 36, 52);
        grid.DefaultCellStyle.ForeColor = Graph.Ink;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(49, 78, 116);
        grid.DefaultCellStyle.SelectionForeColor = Color.White;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(37, 49, 67);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Graph.Ink;
        grid.RowHeadersDefaultCellStyle.BackColor = grid.ColumnHeadersDefaultCellStyle.BackColor;
        grid.RowHeadersDefaultCellStyle.ForeColor = Graph.Ink;
        return grid;
    }

    private static void Columns(DataGridView grid, params (string Title, int Width)[] columns)
    {
        foreach (var (title, width) in columns)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable });
    }

    private static void AddTab(TabControl tabs, string title, DataGridView grid, string help)
    {
        var page = new TabPage(title) { BackColor = Color.FromArgb(20, 27, 40), Padding = new Padding(8) };
        page.Controls.Add(grid);
        page.Controls.Add(new Label { Text = help, ForeColor = Graph.Ink, Dock = DockStyle.Top, Height = 65 });
        tabs.TabPages.Add(page);
    }

    private void Populate(ProtocolScenario source)
    {
        designer.LoadFormats(source.Formats);
        rules.Rows.Clear();
        foreach (var state in source.States)
            foreach (var rule in state.Rules)
            {
                if (relay) rules.Rows.Add(state.Name, state.RequestFormat, rule.Name, Display(rule.Match), rule.ReplyFormat,
                    Display(rule.Rewrite), Display(rule.RewriteReply), rule.Next, rule.Drop);
                else rules.Rows.Add(state.Name, state.RequestFormat, rule.Name, Display(rule.Match), rule.ReplyFormat,
                    Display(rule.Reply), rule.Next, rule.Drop);
            }
    }

    private static string Display(Dictionary<string, string> d) => d.Count == 0 ? "" : JsonSerializer.Serialize(d);
    private static string Cell(DataGridViewRow row, int column) => Convert.ToString(row.Cells[column].Value) ?? "";
    private static bool Yes(DataGridViewRow row, int column) => row.Cells[column].Value is true;

    private static Dictionary<string, string> Values(DataGridViewRow row, int column)
    {
        string value = Cell(row, column);
        if (string.IsNullOrWhiteSpace(value)) return new();
        using var json = JsonDocument.Parse(value);
        if (json.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("値は JSON のオブジェクトで入力してください。");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in json.RootElement.EnumerateObject())
        {
            string v = field.Value.ValueKind switch {
                JsonValueKind.String => field.Value.GetString(), JsonValueKind.Number => field.Value.GetRawText(),
                _ => throw new InvalidDataException("値は文字列または整数にしてください。")
            };
            if (!result.TryAdd(field.Name, v)) throw new InvalidDataException($"値「{field.Name}」が重複しています。");
        }
        return result;
    }

    private bool IsValueColumn(int column) => column == 3 || column == 5 || (relay && column == 6);

    private void UpdateFormatReferences(string oldName, string newName)
    {
        rules.EndEdit();
        foreach (DataGridViewRow row in rules.Rows)
            if (!row.IsNewRow)
                foreach (int column in new[] { 1, 4 })
                    if (Cell(row, column).Trim() == oldName) row.Cells[column].Value = newName;
    }

    private void UpdateFieldReferences(string format, string oldName, string newName)
    {
        rules.EndEdit();
        foreach (DataGridViewRow row in rules.Rows)
        {
            if (row.IsNewRow) continue;
            foreach (int column in relay ? new[] { 3, 5, 6 } : new[] { 3, 5 })
            {
                int formatColumn = column == 3 || (relay && column == 5) ? 1 : 4;
                if (Cell(row, formatColumn).Trim() != format) continue;
                var values = Values(row, column);
                var affected = values.Keys.Where(k => k == oldName || k.StartsWith(oldName + ".", StringComparison.Ordinal)).ToArray();
                bool changed = false;
                foreach (string key in affected)
                {
                    string replacement = newName + key[oldName.Length..];
                    if (!values.ContainsKey(replacement) && values.Remove(key, out var value))
                    {
                        values.Add(replacement, value);
                        changed = true;
                    }
                }
                if (changed) row.Cells[column].Value = Display(values);
            }
        }
    }

    private void ExportCodec(bool portable)
    {
        ProtocolFiles.Run(this, "コード生成", () => SaveCodec(designer.Snapshot(), portable));
    }

    private void SaveCodec(IReadOnlyList<MessageFormat> definitions, bool portable)
    {
        byte[] content = ProtocolFiles.Generate(definitions, portable);
        using var dialog = new SaveFileDialog {
            Title = "エンコーダー・デコーダーを保存",
            Filter = portable ? "多言語キット (*.zip)|*.zip" : "C# ソースコード (*.cs)|*.cs",
            DefaultExt = portable ? "zip" : "cs", AddExtension = true,
            FileName = portable ? "ProtocolCodec.zip" : "ProtocolCodec.g.cs"
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            ProtocolFiles.WriteAtomic(dialog.FileName, content);
    }

    private void OpenBuilder(DataGridViewRow row = null, int column = -1)
    {
        try
        {
            rules.EndEdit();
            if (row?.IsNewRow == true) return;
            var definitions = designer.Snapshot();
            var schema = new FormatSchema(definitions);
            // Shared types are not standalone packets. The builder edits their leaf values
            // under the field path of each concrete instance.
            var items = definitions.Where(x => !x.IsStructure).Select(x => schema.Expand(x).Format).ToList();
            foreach (var item in items) _ = new MessageCodec(item);
            if (row == null)
            {
                string selected = designer.SelectedName;
                using var draft = new MessageBuilder(items, BuilderMode.Compose, selected);
                draft.ShowDialog(this);
                return;
            }
            bool usesRequest = column == 3 || (relay && column == 5);
            string name = Cell(row, usesRequest ? 1 : 4).Trim();
            var format = items.Find(f => f.Name == name) ??
                throw new InvalidDataException("先にこの行の受信形式または応答形式を指定してください。");
            var mode = column == 3 ? BuilderMode.Match : relay ? BuilderMode.Rewrite : BuilderMode.Reply;
            using var builder = new MessageBuilder([format], mode, name, Values(row, column));
            if (builder.ShowDialog(this) == DialogResult.OK)
                row.Cells[column].Value = Display(builder.Result);
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or JsonException or FormatException or OverflowException)
        {
            MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void Check(bool commit)
    {
        DataGridViewRow current = null;
        TabControl tabs = (TabControl)rules.Parent.Parent;
        try
        {
            rules.EndEdit();
            var scenario = new ProtocolScenario();
            scenario.Formats = designer.Snapshot();
            foreach (DataGridViewRow row in rules.Rows)
            {
                if (row.IsNewRow) continue;
                current = row;
                string name = Cell(row, 0).Trim(), request = Cell(row, 1).Trim();
                var state = scenario.States.Find(x => x.Name == name);
                if (state == null) scenario.States.Add(state = new ScenarioState { Name = name, RequestFormat = request });
                if (state.RequestFormat != request) throw new InvalidDataException("同じ状態には同じ受信形式を指定してください。");
                var rule = new ScenarioRule { Name = Cell(row, 2).Trim(), Match = Values(row, 3),
                    ReplyFormat = Cell(row, 4).Trim(), Next = Cell(row, relay ? 7 : 6).Trim(), Drop = Yes(row, relay ? 8 : 7) };
                if (relay) { rule.Rewrite = Values(row, 5); rule.RewriteReply = Values(row, 6); }
                else rule.Reply = Values(row, 5);
                state.Rules.Add(rule);
            }
            current = null;
            Format.CheckNode(new Node { Kind = relay ? "Relay" : "Scenario", Scenario = scenario });
            if (!commit)
            {
                MessageBox.Show(this, "形式とシーケンスに矛盾はありません。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Result = scenario;
            DialogResult = DialogResult.OK;
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or JsonException or FormatException or OverflowException)
        {
            if (current != null)
            {
                tabs.SelectedTab = (TabPage)current.DataGridView.Parent;
                current.DataGridView.CurrentCell = current.Cells[0];
            }
            MessageBox.Show(this, (current == null ? "" : $"{current.Index + 1} 行目: ") + e.Message, Text,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
