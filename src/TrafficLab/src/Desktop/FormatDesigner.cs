using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TrafficLab;

// The grid is the draft. Preview values and offsets never enter the saved scenario.
internal sealed class FormatDesigner : UserControl
{
    private const int FormatColumn = 0, NameColumn = 1, KindColumn = 2, BitsColumn = 3, BytesColumn = 4,
        LengthColumn = 5, EndianColumn = 6, PositionColumn = 7, SampleColumn = 8, SharedColumn = 9, WhenFieldColumn = 10, WhenEqualsColumn = 11, ReviewColumn = 12, HeaderColumn = 13;
    private readonly DataGridView fields = ScenarioEditor.Grid();
    private readonly FormatPreviewPanel preview = new();
    private readonly Label layoutHelp = new() { Dock = DockStyle.Fill, ForeColor = Graph.Ink };
    private readonly TranslationReview translationReview = new();
    private readonly Dictionary<string, ProtocolNames> typeNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> wireLimits = new(StringComparer.Ordinal);
    private MessageFormat[] loadedEnums = [];
    private readonly bool readOnly;
    private readonly RowStyle previewHeight = new(SizeType.Absolute, 156);
    private bool updating;
    private string previousName;
    private int editingNameRow = -1;
    private DataGridViewRow[] displayedRows = [];
    private int[] expandedRows = [];
    private bool selectingFromPreview;
    private string previewLeaf;
    internal string SelectedName => fields.CurrentRow is { IsNewRow: false } row ? Cell(row, FormatColumn).Trim() : null;
    internal event Action ExportDefinitions;
    internal event Action ImportDefinitions;
    internal event Action<string, string> FormatRenamed;
    internal event Action<string, string, string> FieldRenamed;

    public FormatDesigner(bool readOnly)
    {
        this.readOnly = readOnly;
        Dock = DockStyle.Fill;
        BackColor = Color.FromArgb(20, 27, 40);
        ForeColor = Graph.Ink;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(previewHeight);
        Controls.Add(layout);
        SetLayoutHelp(hasLayoutOptions: false);
        layout.Controls.Add(layoutHelp, 0, 0);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        void AddAction(string label, Action action, bool availableWhenRunning = false)
        {
            var button = new Button { Text = label, AutoSize = true, Enabled = !readOnly || availableWhenRunning };
            button.Click += (_, _) => action();
            actions.Controls.Add(button);
        }
        AddAction("＋ 項目", AddField);
        AddAction("↑ 上へ", () => ShiftField(-1));
        AddAction("↓ 下へ", () => ShiftField(1));
        AddAction("形式名を変更…", RenameFormat);
        AddAction("定義JSONを開く…", () => ImportDefinitions?.Invoke());
        AddAction("定義JSONを保存…", () => ExportDefinitions?.Invoke(), availableWhenRunning: true);
        AddAction("和名・英名・説明…", EditNames);
        layout.Controls.Add(actions, 0, 1);

        fields.AccessibleName = "メッセージ形式の一覧";
        fields.AllowUserToAddRows = fields.AllowUserToDeleteRows = !readOnly;
        fields.MultiSelect = false;
        fields.ShowCellErrors = true;
        AddColumn("形式名", 102);
        AddColumn("フィールド名", 115);
        fields.Columns.Add(new DataGridViewComboBoxColumn { HeaderText = "型", Width = 64,
            DataSource = new[] { "UInt", "Hex", "Text", "Struct", "Repeat", "Padding" }, DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing });
        AddColumn("幅 (bit)", 64);
        AddColumn("固定長 (B)", 76);
        AddColumn("参照先", 89);
        fields.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "LE", Width = 43 });
        AddColumn("位置", 55, locked: true);
        AddColumn("サンプル値", 106);
        fields.Columns[SampleColumn].MinimumWidth = 106;
        fields.Columns[SampleColumn].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        fields.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "共通型", Width = 64,
            ToolTipText = "同じ形式名の行を、別の形式の Struct から参照できる共通型にします。" });
        AddColumn("条件の UInt", 95);
        AddColumn("一致する値", 90);
        AddColumn("英名の確認", 86, locked: true);
        fields.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "ヘッダ", Width = 63,
            ToolTipText = "マークしたフィールド（Structの場合は配下の項目）を、通信マップの識別条件に選べます。" });
        fields.Columns[ReviewColumn].DisplayIndex = 2;
        fields.Columns[HeaderColumn].DisplayIndex = 2;
        fields.Columns[ReviewColumn].Visible = false;
        translationReview.Changed += RefreshReviewStatus;
        Disposed += (_, _) => translationReview.Dispose();
        fields.Columns[WhenFieldColumn].ToolTipText = "同じ形式の上にある通常の UInt。空欄なら常に含めます。";
        fields.Columns[WhenEqualsColumn].ToolTipText = "10進または 0x 付き16進の値。例: 種別 1 と 2 で別の Struct を選びます。";
        if (readOnly)
            foreach (DataGridViewColumn col in fields.Columns)
                if (col.Index != SampleColumn) col.ReadOnly = true;
        layout.Controls.Add(fields, 0, 2);
        layout.Controls.Add(preview, 0, 3);

        fields.CurrentCellDirtyStateChanged += (_, _) => {
            if (fields.IsCurrentCellDirty && fields.CurrentCell is DataGridViewCheckBoxCell or DataGridViewComboBoxCell)
                fields.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        ((DataGridViewTextBoxColumn)fields.Columns[SampleColumn]).MaxInputLength = Format.MaxData * 4;
        fields.CellFormatting += (_, e) => {
            if (e.RowIndex >= 0 && e.ColumnIndex == SampleColumn &&
                fields.Rows[e.RowIndex].Cells[SampleColumn].Tag is string autoValue)
            {
                e.Value = $"自動: {autoValue}";
                e.CellStyle.ForeColor = Color.LightSkyBlue;
                e.FormattingApplied = true;
            }
        };
        fields.EditingControlShowing += (_, e) => {
            if (e.Control is not TextBox input) return;
            // DataGridView reuses the input control; turn suggestions off for other columns.
            input.AutoCompleteMode = AutoCompleteMode.None;
            input.AutoCompleteSource = AutoCompleteSource.None;
            if (fields.CurrentCell?.ColumnIndex != LengthColumn || SelectedName is not { Length: > 0 } name) return;
            var current = fields.CurrentRow;
            var rows = RowsFor(name).ToArray();
            string[] available;
            if (Cell(current, KindColumn) == "Struct")
                available = DataRows().Where(r => r.Cells[SharedColumn].Value is true)
                    .Select(r => Cell(r, FormatColumn).Trim()).Where(key => key.Length > 0 && key != name)
                    .Distinct(StringComparer.Ordinal).ToArray();
            else
            {
                var used = rows.Where(r => r != current && Cell(r, KindColumn) != "Struct")
                    .Select(r => Cell(r, LengthColumn).Trim()).ToHashSet(StringComparer.Ordinal);
                available = rows.TakeWhile(r => r != current).Where(r => Cell(r, KindColumn) is "" or "UInt")
                    .Select(r => Cell(r, NameColumn).Trim()).Where(key => key.Length > 0 && !used.Contains(key))
                    .Distinct(StringComparer.Ordinal).ToArray();
            }
            input.AutoCompleteCustomSource = new AutoCompleteStringCollection();
            input.AutoCompleteCustomSource.AddRange(available);
            input.AutoCompleteSource = AutoCompleteSource.CustomSource;
            input.AutoCompleteMode = AutoCompleteMode.Suggest;
        };
        fields.CellBeginEdit += (_, e) => {
            if (e.ColumnIndex != NameColumn) return;
            editingNameRow = e.RowIndex;
            previousName = Cell(fields.Rows[e.RowIndex], NameColumn).Trim();
        };
        fields.CellEndEdit += (_, e) => {
            if (e.ColumnIndex != NameColumn || editingNameRow != e.RowIndex) return;
            editingNameRow = -1;
            var row = fields.Rows[e.RowIndex];
            if (previousName != Cell(row, NameColumn).Trim() && row.Cells[NameColumn].Tag is string id)
                translationReview.Invalidate(id);
            PropagateFieldRename(row, previousName);
            RefreshPreview();
        };
        fields.CellValueChanged += (_, e) => {
            if (updating || e.RowIndex < 0 || e.ColumnIndex is PositionColumn or ReviewColumn) return;
            if (e.ColumnIndex == SharedColumn && fields.Rows[e.RowIndex] is { IsNewRow: false } row)
                UpdateSharedType(row);
            RefreshPreview();
        };
        fields.CurrentCellChanged += (_, _) => {
            if (!selectingFromPreview) previewLeaf = null;
            RefreshPreview();
        };
        fields.UserDeletedRow += (_, e) => {
            if (e.Row.Cells[NameColumn].Tag is string id) translationReview.Invalidate(id);
            string format = Cell(e.Row, FormatColumn).Trim();
            if (format.Length > 0 && !RowsFor(format).Any())
            {
                translationReview.Invalidate(TypeReviewKey(format));
                wireLimits.Remove(format);
            }
            RefreshReviewStatus();
            RefreshPreview();
        };
        preview.FieldSelected += i => {
            if (i < 0 || i >= expandedRows.Length) return;
            previewLeaf = preview.GetFieldName(i);
            selectingFromPreview = true;
            try { fields.CurrentCell = displayedRows[expandedRows[i]].Cells[NameColumn]; }
            finally { selectingFromPreview = false; }
            RefreshPreview();
        };
    }

    private void SetLayoutHelp(bool hasLayoutOptions, bool hasEnums = false)
    {
        string state = readOnly ? "表示のみです（編集はできません）。" : "セルを直接編集できます。";
        layoutHelp.Text = state + "同じ形式名の行を上から順に送受信します。\n" +
            (hasEnums
                ? "列挙と参照は保持します。列挙表や非表示の項目設定は「かわったよ」のメッセージ定義で編集してください。"
                : hasLayoutOptions
                ? "パディング・終端・最小長の設定値は保持します。設定の変更は「かわったよ」のメッセージ定義で行ってください。"
                : "Struct の参照先には「共通型」にチェックした形式名を指定します。可変長には先行する UInt の項目名を指定します。");
    }

    private void AddColumn(string title, int width, bool locked = false) =>
        fields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, Width = width,
            ReadOnly = locked, SortMode = DataGridViewColumnSortMode.NotSortable });

    private static string Cell(DataGridViewRow row, int column) => Convert.ToString(row.Cells[column].Value) ?? "";
    private static int IntValue(DataGridViewRow row, int column, int fallback)
    {
        string value = Cell(row, column).Trim();
        if (value.Length == 0) return fallback;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return n;
        throw new InvalidDataException($"{row.Index + 1} 行目の「{row.Cells[column].OwningColumn.HeaderText}」には整数を指定してください。");
    }

    // この表に列のない値（繰り返し・初期値・可変長制約・終端・パディング）は読み込み時の値を引き継ぐ。
    // 編集はメッセージ定義の画面で行う。
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGridViewRow, MessageField> loadedFields = new();

    private static MessageField ReadField(DataGridViewRow row)
    {
        var field = ReadColumns(row);
        if (loadedFields.TryGetValue(row, out var loaded))
        {
            field.Default = loaded.Default;
            field.Identify = loaded.Identify && field.Kind == "UInt";
            if (field.Kind == "UInt")
            {
                field.EnumType = loaded.EnumType;
                field.Ranges = loaded.Ranges is null ? null : new(loaded.Ranges, StringComparer.Ordinal);
                field.MinValue = loaded.MinValue;
                field.MaxValue = loaded.MaxValue;
            }
            if (field.Kind is "Hex" or "Text")
            {
                field.TerminatorHex = loaded.TerminatorHex;
                if (!string.IsNullOrEmpty(field.LengthFrom) || field.TerminatorHex is not null)
                {
                    field.MinBytes = loaded.MinBytes;
                    field.MaxBytes = loaded.MaxBytes;
                }
            }
            if (field.Kind == "Padding") field.AlignmentBytes = loaded.AlignmentBytes;
            if (field.Kind == "Repeat") { field.Count = loaded.Count; field.CountFrom = loaded.CountFrom; field.MaxCount = loaded.MaxCount; }
        }
        return field;
    }

    private static MessageField ReadColumns(DataGridViewRow row) => new() {
        Name = Cell(row, NameColumn).Trim(),
        Names = row.Tag as ProtocolNames,
        Kind = Cell(row, KindColumn) is { Length: > 0 } kind ? kind : "UInt",
        Bits = IntValue(row, BitsColumn, 8), Bytes = IntValue(row, BytesColumn, 0),
        LengthFrom = Cell(row, KindColumn) is "Struct" or "Repeat" ? null : Cell(row, LengthColumn).Trim(),
        Structure = Cell(row, KindColumn) is "Struct" or "Repeat" && Cell(row, LengthColumn).Trim() is { Length: > 0 } type ? type : null,
        WhenField = Cell(row, WhenFieldColumn).Trim(),
        WhenEquals = Cell(row, WhenEqualsColumn).Trim(),
        IsHeader = row.Cells[HeaderColumn].Value is true,
        LittleEndian = row.Cells[EndianColumn].Value is true
    };

    private IEnumerable<DataGridViewRow> DataRows() => fields.Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow);
    private IEnumerable<DataGridViewRow> RowsFor(string format) => DataRows().Where(r => Cell(r, FormatColumn).Trim() == format);

    internal List<MessageFormat> Snapshot()
    {
        fields.EndEdit();
        return ReadDefinitions();
    }

    private List<MessageFormat> ReadDefinitions() => DataRows()
        .GroupBy(r => Cell(r, FormatColumn).Trim(), StringComparer.Ordinal)
        .Select(group =>
        {
            bool shared = group.Any(row => row.Cells[SharedColumn].Value is true);
            return new MessageFormat { Name = group.Key, Names = typeNames.GetValueOrDefault(group.Key),
                Fields = group.Select(ReadField).ToList(), IsStructure = shared,
                MaxWireBytes = !shared && wireLimits.TryGetValue(group.Key, out long max) ? max : null };
        }).Concat(loadedEnums.Select(MessageLibrary.Copy)).ToList();

    private void UpdateSharedType(DataGridViewRow row)
    {
        string name = Cell(row, FormatColumn).Trim();
        if (name.Length == 0) return;
        bool shared = row.Cells[SharedColumn].Value is true;
        updating = true;
        try { foreach (var item in RowsFor(name)) item.Cells[SharedColumn].Value = shared; }
        finally { updating = false; }
    }

    internal void LoadFormats(IEnumerable<MessageFormat> formats)
    {
        var definitions = formats.ToList();
        var allFields = definitions.SelectMany(format => format.Fields).ToArray();
        var enums = definitions.Where(format => format.IsEnum).Select(MessageLibrary.Copy).ToArray();
        SetLayoutHelp(allFields.Any(field => field.Kind == "Padding" || field.TerminatorHex is not null ||
            field.MinBytes.HasValue || MessageCodec.HasNumericRange(field)),
            enums.Length != 0 || allFields.Any(field => !string.IsNullOrEmpty(field.EnumType)));
        updating = true;
        try
        {
            editingNameRow = -1;
            translationReview.Reset();
            fields.Rows.Clear();
            typeNames.Clear();
            wireLimits.Clear();
            loadedEnums = enums;
            foreach (var format in definitions.Where(format => !format.IsEnum))
            {
                if (format.Names != null) typeNames[format.Name] = format.Names;
                if (format.MaxWireBytes.HasValue) wireLimits[format.Name] = format.MaxWireBytes.Value;
                foreach (var field in format.Fields)
                {
                    int index = fields.Rows.Add(format.Name, field.Name, field.Kind, field.Kind == "UInt" || (field.Kind == "Repeat" && string.IsNullOrEmpty(field.Structure)) ? field.Bits : null,
                        field.Bytes == 0 ? null : field.Bytes, field.Structure ?? field.LengthFrom, field.LittleEndian,
                        null, null, format.IsStructure, field.WhenField, field.WhenEquals, null, field.IsHeader);
                    fields.Rows[index].Tag = field.Names;
                    loadedFields.AddOrUpdate(fields.Rows[index], field);
                    // The grid cannot set these extra parameters; keep their source kind and length mode intact.
                    if (field.Kind == "Padding" || field.TerminatorHex is not null || field.MinBytes.HasValue ||
                        MessageCodec.HasNumericRange(field) || !string.IsNullOrEmpty(field.EnumType))
                    {
                        var cells = fields.Rows[index].Cells;
                        foreach (int column in new[] { KindColumn, BitsColumn, BytesColumn, LengthColumn, EndianColumn })
                            cells[column].ReadOnly = true;
                    }
                }
            }
            if (fields.Rows.Count > 0) fields.CurrentCell = fields.Rows[0].Cells[NameColumn];
        }
        finally { updating = false; }
        RefreshReviewStatus();
        RefreshPreview();
    }

    private static string FieldReviewKey(DataGridViewRow row)
    {
        var cell = row.Cells[NameColumn];
        if (cell.Tag is not string key) cell.Tag = key = "field:" + Guid.NewGuid().ToString("N");
        return key;
    }

    private static string TypeReviewKey(string key) => "type:" + key;

    private void RefreshReviewStatus()
    {
        if (IsDisposed || updating) return;
        bool visible = false;
        foreach (var group in DataRows().GroupBy(row => Cell(row, FormatColumn).Trim(), StringComparer.Ordinal))
        {
            int State(string key, string fallback, ProtocolNames names)
            {
                string input = string.IsNullOrWhiteSpace(names?.Japanese) ? fallback : names.Japanese.Trim();
                string english = names?.English?.Trim() ?? "";
                return translationReview.Find(key, input, english) != null ? 2 :
                    translationReview.FindFailure(key, input, english) != null ? 3 :
                    translationReview.IsQueued(key, input, english) ? 1 : 0;
            }
            int typeState = State(TypeReviewKey(group.Key), group.Key, typeNames.GetValueOrDefault(group.Key));
            foreach (var row in group)
            {
                int own = row.Cells[NameColumn].Tag is string key ? State(key, Cell(row, NameColumn).Trim(), row.Tag as ProtocolNames) : 0;
                int state = typeState == 2 || own == 2 ? 2 : Math.Max(typeState, own);
                typeState = 0;
                visible |= state != 0;
                var cell = row.Cells[ReviewColumn];
                cell.Value = state == 3 ? "翻訳失敗" : state == 2 ? "未確定" : state == 1 ? "翻訳中" : null;
                cell.Style.BackColor = cell.Style.SelectionBackColor = state == 3 ? Color.FromArgb(241, 177, 181) :
                    state == 2 ? Color.FromArgb(250, 220, 128) : Color.Empty;
                cell.Style.ForeColor = cell.Style.SelectionForeColor = state == 3 ? Color.FromArgb(70, 19, 24) :
                    state == 2 ? Color.FromArgb(47, 35, 8) : Color.Empty;
            }
        }
        fields.Columns[ReviewColumn].Visible = visible;
    }

    private void EditNames()
    {
        fields.EndEdit();
        var rows = new List<NamedRow>();
        var targets = new List<Action<ProtocolNames>>();
        int typeIndex = 0;
        foreach (var format in DataRows().Where(r => Cell(r, FormatColumn).Trim().Length > 0)
            .GroupBy(r => Cell(r, FormatColumn).Trim(), StringComparer.Ordinal))
        {
            string key = format.Key;
            rows.Add(new(key, format.Any(r => r.Cells[SharedColumn].Value is true) ? "共通型" : "メッセージ",
                key, typeNames.GetValueOrDefault(key), TypeReviewKey(key), typeIndex++));
            targets.Add(value => { if (value == null) typeNames.Remove(key); else typeNames[key] = value; });
            int fieldIndex = 0;
            foreach (var row in format)
            {
                string name = Cell(row, NameColumn).Trim();
                int index = fieldIndex++;
                if (name.Length == 0) continue;
                rows.Add(new(key + " / " + name, "フィールド", name, row.Tag as ProtocolNames, FieldReviewKey(row), index));
                targets.Add(value => row.Tag = value);
            }
        }
        if (rows.Count == 0)
        {
            MessageBox.Show(this, "先にメッセージ形式を入力してください。", "和名・英名・説明");
            return;
        }
        using var editor = new ProtocolNameEditor(rows, translationReview);
        if (editor.ShowDialog(this) == DialogResult.OK)
            for (int i = 0; i < targets.Count; i++) targets[i](editor.Result[i]);
        RefreshReviewStatus();
    }

    private void AddField()
    {
        fields.EndEdit();
        string name = SelectedName;
        var shared = fields.CurrentRow?.Cells[SharedColumn].Value is true;
        int index = fields.Rows.Add(name, "", "UInt", null, null, null, false, null, null, shared);
        fields.CurrentCell = fields.Rows[index].Cells[name is { Length: > 0 } ? NameColumn : FormatColumn];
        fields.BeginEdit(true);
    }

    private void ShiftField(int direction)
    {
        fields.EndEdit();
        if (SelectedName is not { } format || fields.CurrentRow is not { } selected) return;
        var rows = RowsFor(format).ToArray();
        int neighbor = Array.IndexOf(rows, selected) + direction;
        if (neighbor < 0 || neighbor >= rows.Length) return;
        var other = rows[neighbor];
        int column = fields.CurrentCell.ColumnIndex;
        updating = true;
        try
        {
            for (int i = 0; i < fields.Columns.Count; i++)
                (selected.Cells[i].Value, other.Cells[i].Value) = (other.Cells[i].Value, selected.Cells[i].Value);
            (selected.Tag, other.Tag) = (other.Tag, selected.Tag);
            // Metadata and edit restrictions belong to the logical field, not to its row index.
            loadedFields.TryGetValue(selected, out var selectedField);
            loadedFields.TryGetValue(other, out var otherField);
            if (otherField is null) loadedFields.Remove(selected); else loadedFields.AddOrUpdate(selected, otherField);
            if (selectedField is null) loadedFields.Remove(other); else loadedFields.AddOrUpdate(other, selectedField);
            foreach (int i in new[] { KindColumn, BitsColumn, BytesColumn, LengthColumn, EndianColumn })
                (selected.Cells[i].ReadOnly, other.Cells[i].ReadOnly) = (other.Cells[i].ReadOnly, selected.Cells[i].ReadOnly);
            (selected.Cells[NameColumn].Tag, other.Cells[NameColumn].Tag) =
                (other.Cells[NameColumn].Tag, selected.Cells[NameColumn].Tag);
            fields.CurrentCell = other.Cells[column];
        }
        finally { updating = false; }
        RefreshReviewStatus();
        RefreshPreview();
    }

    private void RenameFormat()
    {
        fields.EndEdit();
        if (SelectedName is not { Length: > 0 } oldName) return;
        using var dialog = new Form { Text = "形式名を変更", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(370, 100), FormBorderStyle = FormBorderStyle.FixedDialog, Font = Font,
            BackColor = BackColor, ForeColor = ForeColor, MinimizeBox = false, MaximizeBox = false,
            ShowInTaskbar = false, Padding = new Padding(12) };
        var input = new TextBox { Text = oldName, Dock = DockStyle.Top, AccessibleName = "新しい形式名",
            BackColor = Color.FromArgb(26, 36, 52), ForeColor = ForeColor };
        var ok = new Button { Text = "変更", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom, Height = 30 };
        dialog.Controls.AddRange([input, ok]);
        dialog.AcceptButton = ok;
        input.SelectAll();
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string name = input.Text.Trim();
        if (name == oldName) return;
        if (name.Length == 0 || RowsFor(name).Any() || loadedEnums.Any(table => table.Name == name))
        {
            MessageBox.Show(this, "空欄や使用中の形式名には変更できません。", "形式名を変更");
            return;
        }
        updating = true;
        try
        {
            foreach (var row in RowsFor(oldName).ToArray()) row.Cells[FormatColumn].Value = name;
            foreach (var row in DataRows())
                if (Cell(row, KindColumn) == "Struct" && Cell(row, LengthColumn).Trim() == oldName)
                    row.Cells[LengthColumn].Value = name;
            if (typeNames.Remove(oldName, out var metadata)) typeNames[name] = metadata;
            if (wireLimits.Remove(oldName, out long maximum)) wireLimits[name] = maximum;
            translationReview.Invalidate(TypeReviewKey(oldName));
            FormatRenamed?.Invoke(oldName, name);
        }
        finally { updating = false; }
        RefreshReviewStatus();
        RefreshPreview();
    }

    private void PropagateFieldRename(DataGridViewRow row, string oldName)
    {
        string format = Cell(row, FormatColumn).Trim(), name = Cell(row, NameColumn).Trim();
        if (string.IsNullOrEmpty(oldName) || name.Length == 0 || oldName == name || format.Length == 0) return;
        var peers = RowsFor(format).Where(r => r != row).ToArray();
        if (peers.Any(r => Cell(r, NameColumn).Trim() == name || Cell(r, NameColumn).Trim() == oldName)) return;
        updating = true;
        try
        {
            foreach (var other in peers)
            {
                if (Cell(other, KindColumn) != "Struct" && Cell(other, LengthColumn).Trim() == oldName)
                    other.Cells[LengthColumn].Value = name;
                if (Cell(other, WhenFieldColumn).Trim() == oldName)
                    other.Cells[WhenFieldColumn].Value = name;
            }
            // Update each instance path used by an existing sequence, including parent structures.
            var members = DataRows().Where(r => Cell(r, KindColumn) == "Struct")
                .Select(r => (Owner: Cell(r, FormatColumn).Trim(), Field: Cell(r, NameColumn).Trim(),
                    Reference: Cell(r, LengthColumn).Trim())).ToLookup(x => x.Reference, StringComparer.Ordinal);
            int visited = 0;
            void RenameInstances(string owner, string from, string to, int depth)
            {
                if (depth > FormatSchema.MaxDepth || ++visited > 24 * FormatSchema.MaxLeaves) return;
                FieldRenamed?.Invoke(owner, from, to);
                foreach (var parent in members[owner])
                  if (parent.Field.Length > 0) RenameInstances(parent.Owner, parent.Field + "." + from,
                      parent.Field + "." + to, depth + 1);
            }
            RenameInstances(format, oldName, name, 0);
        }
        finally { updating = false; }
    }

    private void RefreshPreview()
    {
        if (updating || fields.Columns.Count <= SampleColumn) return;
        updating = true;
        try
        {
            foreach (var row in displayedRows)
            {
                if (row.DataGridView != fields) continue;
                row.Cells[PositionColumn].Value = null;
                row.Cells[SampleColumn].ReadOnly = false;
                row.Cells[SampleColumn].Tag = null;
                row.Cells[SampleColumn].ToolTipText = "";
            }
            displayedRows = SelectedName is { Length: > 0 } formatName ? RowsFor(formatName).ToArray() : [];
            if (displayedRows.Length == 0)
            {
                expandedRows = [];
                previewHeight.Height = 156;
                preview.HideTree();
                preview.ShowEmpty("項目を選ぶと、ここにサンプルの16進データが表示されます。");
                return;
            }
            var definitions = ReadDefinitions();
            var definition = definitions.Find(f => f.Name == SelectedName);
            var expanded = new FormatSchema(definitions).Expand(definition);
            expandedRows = expanded.RootRows;
            var layout = FormatSample.Build(expanded.Format, expandedRows.Select(r =>
                definition.Fields[r].Kind == "Struct" ? null : displayedRows[r].Cells[SampleColumn].Value as string).ToArray(),
                sharedPreview: definition.IsStructure);
            var active = layout.Fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            expandedRows = expandedRows.Where((_, i) => active.Contains(expanded.Format.Fields[i].Name)).ToArray();
            for (int i = 0; i < expandedRows.Length; i++)
            {
                int root = expandedRows[i];
                if (i > 0 && expandedRows[i - 1] == root) continue;
                var range = layout.Fields[i];
                var row = displayedRows[root];
                bool grouped = definition.Fields[root].Kind == "Struct";
                row.Cells[PositionColumn].Value = $"{range.Start / 8}:{range.Start % 8}";
                row.Cells[SampleColumn].ReadOnly = range.Automatic || grouped;
                row.Cells[SampleColumn].Tag = range.Automatic && !grouped ? range.Value : null;
                row.Cells[SampleColumn].ToolTipText = grouped ? "子項目の値は「メッセージ作成…」で入力できます。" :
                    range.Automatic ? "バイト数を自動計算: " + range.Value : "未入力の場合のサンプル: " + range.Value;
            }
            int selected = Array.IndexOf(displayedRows, fields.CurrentRow);
            int first = Array.IndexOf(expandedRows, selected);
            int count = selected < 0 ? 0 : expandedRows.Count(r => r == selected);
            int leaf = previewLeaf == null ? -1 : Array.FindIndex(layout.Fields, f => f.Name == previewLeaf);
            bool showTree = definition.Fields.Any(f => f.Kind == "Struct");
            previewHeight.Height = showTree ? Math.Clamp(Height - 300, 156, 240) : 156;
            if (showTree) preview.ShowTree(layout.Fields.Select(f => f.Name).ToArray());
            else preview.HideTree();
            preview.ShowSample(definition.Name, layout, leaf < 0 ? first : leaf, leaf < 0 ? count : 1);

        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException)
        {
            expandedRows = [];
            preview.HideTree();
            previewHeight.Height = 156;
            preview.ShowEmpty(e.Message, error: true);
        }
        finally { updating = false; }
    }
}
