using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TrafficLab;

internal enum BuilderMode { Compose, Reply, Match, Rewrite }

internal sealed class MessageBuilder : Form
{
    private readonly Dictionary<string, MessageFormat> formats;
    private readonly BuilderMode mode;
    private readonly ComboBox formatList = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230, AccessibleName = "形式" };
    private readonly DataGridView grid = ScenarioEditor.Grid();
    private readonly TextBox hex = new() { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical,
        MaxLength = Format.MaxMessageBytes * 4, Font = new Font("Consolas", 11), AccessibleName = "16進データ" };
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button use = new() { AutoSize = true, Text = "反映する" };
    private readonly Button copy = new() { AutoSize = true, Text = "16進をコピー" };
    private MessageFormat current;
    private MessageCodec codec;
    private HashSet<string> lengths;
    private bool applying;
    private readonly Dictionary<string, Dictionary<string, string>> drafts = new(StringComparer.Ordinal);
    public Dictionary<string, string> Result { get; private set; }
    internal byte[] PreviewBytes { get; private set; }

    private bool Partial => mode is BuilderMode.Match or BuilderMode.Rewrite;

    public MessageBuilder(IEnumerable<MessageFormat> items, BuilderMode mode, string selected, Dictionary<string, string> values = null)
    {
        this.mode = mode;
        formats = items.ToDictionary(x => x.Name, StringComparer.Ordinal);
        if (formats.Count == 0) throw new InvalidDataException("先にメッセージ形式を登録してください。");
        Text = mode switch {
            BuilderMode.Match => "受信条件を設定", BuilderMode.Rewrite => "書き換える値を設定",
            BuilderMode.Reply => "応答メッセージを作成", _ => "メッセージを作成"
        };
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(875, 610);
        MinimumSize = new Size(700, 470);
        Font = new Font("Yu Gothic UI", 10);
        BackColor = Color.FromArgb(20, 27, 40);
        ForeColor = Graph.Ink;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(12) };
        foreach (var row in new[] { 42, 48, 0, 28, 90, 44 })
            layout.RowStyles.Add(new RowStyle(row == 0 ? SizeType.Percent : SizeType.Absolute, row == 0 ? 100 : row));
        Controls.Add(layout);
        var header = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        header.Controls.Add(new Label { Text = "メッセージ形式", AutoSize = true, Margin = new Padding(0, 7, 8, 0) });
        header.Controls.Add(formatList);
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(new Label { Dock = DockStyle.Fill, Text = mode switch {
            BuilderMode.Match => "条件に使う項目だけチェックします。未チェックは任意の値に一致します。",
            BuilderMode.Rewrite => "変更したい項目だけチェックします。長さフィールドは自動で計算されます。",
            _ => "値を確定すると配置と16進データを更新します。オフセットは 0 始まりの「バイト:ビット」（ビット0は最上位）です。"
        }}, 0, 1);
        grid.AccessibleName = "メッセージのフィールドと値";
        grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = false;
        grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Use", HeaderText = "指定", Width = 54, Visible = Partial });
        AddColumn("名前", formats.Values.Any(f => f.Fields.Any(x => x.Name.Contains('.'))) ? 236 : 165);
        AddColumn("型 / 幅", 127);
        AddColumn("位置", 85);
        AddColumn("値", 200, editable: true);
        AddColumn("備考", 135);
        grid.Columns[4].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        layout.Controls.Add(grid, 0, 2);
        layout.Controls.Add(status, 0, 3);
        hex.ReadOnly = mode != BuilderMode.Compose;
        hex.BackColor = Color.FromArgb(13, 19, 32);
        hex.ForeColor = Graph.Ink;
        layout.Controls.Add(hex, 0, 4);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var close = new Button { AutoSize = true, Text = mode == BuilderMode.Compose ? "閉じる" : "キャンセル", DialogResult = DialogResult.Cancel };
        CancelButton = close;
        actions.Controls.Add(close);
        layout.Controls.Add(actions, 0, 5);
        if (mode != BuilderMode.Compose) actions.Controls.Add(use);
        use.Click += (_, _) => Commit();
        if (!Partial) actions.Controls.Add(copy);
        copy.Click += (_, _) => {
            grid.EndEdit();
            if (PreviewBytes == null) return;
            try { Clipboard.SetText(AsHex(PreviewBytes)); }
            catch (System.Runtime.InteropServices.ExternalException) { ShowStatus("クリップボードは使用中です。もう一度お試しください。", true); }
        };
        if (mode == BuilderMode.Compose)
        {
            var decode = new Button { AutoSize = true, Text = "16進を読み込む" };
            actions.Controls.Add(decode);
            decode.Click += (_, _) => Decode();
        }
        grid.CurrentCellDirtyStateChanged += (_, _) => {
            if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellValueChanged += (_, e) => {
            if (applying || e.RowIndex < 0 || current == null) return;
            if (Partial && e.ColumnIndex == 4 && !grid.Rows[e.RowIndex].Cells[0].ReadOnly)
            {
                applying = true;
                grid.Rows[e.RowIndex].Cells[0].Value = true;
                applying = false;
            }
            RefreshPreview();
        };
        if (values != null && selected != null)
            drafts[selected] = new(values, StringComparer.Ordinal);
        formatList.Items.AddRange(formats.Keys.Cast<object>().ToArray());
        formatList.Enabled = mode == BuilderMode.Compose;
        formatList.SelectedIndexChanged += (_,_) => {
            if (formatList.SelectedItem is not string name) return;
            if (current != null) drafts[current.Name] = Collect();
            LoadFormat(name);
        };
        formatList.SelectedItem = selected;
        if (formatList.SelectedIndex < 0) formatList.SelectedIndex = 0;
    }

    private void AddColumn(string title, int width, bool editable = false) =>
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, Width = width,
            ReadOnly = !editable, SortMode = DataGridViewColumnSortMode.NotSortable });

    private void LoadFormat(string name)
    {
        applying = true;
        try
        {
            grid.Rows.Clear();
            current = formats[name];
            codec = new MessageCodec(current);
            lengths = current.Fields.Where(f => !string.IsNullOrEmpty(f.LengthFrom))
                .Select(f => f.LengthFrom).ToHashSet(StringComparer.Ordinal);
            // メッセージサイズも、長さと同じく送信時に自動で入る。
            lengths.UnionWith(current.Fields.Where(f => f.SizeStart >= 0).Select(f => f.Name));
            var saved = drafts.GetValueOrDefault(name);
            foreach (var field in current.Fields)
            {
                bool auto = lengths.Contains(field.Name) && mode != BuilderMode.Match;
                var row = grid.Rows[grid.Rows.Add(!Partial || (saved?.ContainsKey(field.Name) ?? false), field.Name,
                    field.Kind == "UInt" ? $"{field.Bits} bit{(field.LittleEndian ? " LE" : "")}" :
                        field.LengthFrom is { Length: > 0 } ? $"{field.Kind} / 可変" : $"{field.Kind} / {field.Bytes} B",
                    "—", auto ? "" : saved?.GetValueOrDefault(field.Name) ?? DefaultValue(field),
                    auto ? "自動計算" : field.LengthFrom is { Length: > 0 } ? $"長さ: {field.LengthFrom}" : "")];
                row.Cells[0].ReadOnly = auto;
                row.Cells[4].ReadOnly = auto;
                if (auto) row.Cells[4].Style.ForeColor = Color.FromArgb(160, 181, 210);
            }
        }
        finally { applying = false; }
        RefreshPreview();
    }

    private static string DefaultValue(MessageField f) => f.Kind switch {
        "UInt" => "0", "Hex" => new string('0', f.Bytes * 2), _ => new string(' ', f.Bytes)
    };

    private Dictionary<string, string> Collect()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DataGridViewRow row in grid.Rows)
            if (!row.Cells[4].ReadOnly && (!Partial || row.Cells[0].Value is true))
                result.Add((string)row.Cells[1].Value, Convert.ToString(row.Cells[4].Value) ?? "");
        return result;
    }

    private void RefreshPreview()
    {
        applying = true;
        PreviewBytes = null;
        copy.Enabled = use.Enabled = false;
        try
        {
            var values = Collect();
            if (Partial)
            {
                codec.Normalize(values, allowLength: mode == BuilderMode.Match);
                hex.Text = "";
                ShowStatus(values.Count == 0 ? "指定なし" : $"{values.Count} 項目を指定", false);
            }
            else
            {
                PreviewBytes = codec.Encode(values);
                using var bytes = new MemoryStream(PreviewBytes, writable: false);
                var actual = codec.Read(bytes, datagram: true).Values;
                int bit = 0;
                for (int i = 0; i < current.Fields.Count; i++)
                {
                    var f = current.Fields[i];
                    var row = grid.Rows[i];
                    if (!actual.TryGetValue(f.Name, out string value))
                    {
                        row.Cells[3].Value = "対象外";
                        if (lengths.Contains(f.Name)) row.Cells[4].Value = "";
                        continue;
                    }
                    row.Cells[3].Value = $"{bit / 8}:{bit % 8}";
                    if (lengths.Contains(f.Name)) row.Cells[4].Value = value;
                    bit += f.Kind == "UInt" ? f.Bits : (f.Kind == "Hex" ? value.Length / 2 :
                        Format.Utf8.GetByteCount(value)) * 8;
                }
                hex.Text = AsHex(PreviewBytes);
                ShowStatus($"{PreviewBytes.Length} バイト", false);
                copy.Enabled = true;
            }
            use.Enabled = true;
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException)
        {
            foreach (DataGridViewRow row in grid.Rows) row.Cells[3].Value = "—";
            if (mode != BuilderMode.Compose) hex.Clear();
            ShowStatus(e.Message, true);
        }
        finally { applying = false; }
    }

    private void Commit()
    {
        grid.EndEdit();
        RefreshPreview();
        if (!use.Enabled) return;
        Result = Collect();
        if (!Partial)
        {
            var fields = codec.Read(new MemoryStream(PreviewBytes, writable: false), datagram: true).Values;
            Result = Result.Where(pair => fields.ContainsKey(pair.Key)).ToDictionary(StringComparer.Ordinal);
        }
        codec.Normalize(Result, allowLength: mode == BuilderMode.Match);
        DialogResult = DialogResult.OK;
    }

    private void Decode()
    {
        try
        {
            string compact = new(hex.Text.Where(c => !char.IsWhiteSpace(c)).ToArray());
            var data = Convert.FromHexString(compact);
            if (data.Length == 0 || data.Length > Format.MaxMessageBytes)
                throw new InvalidDataException($"1～{Format.MaxMessageBytes} バイトの16進データを入力してください。");
            var decoded = codec.Read(new MemoryStream(data, writable: false), datagram: true);
            applying = true;
            try
            {
                foreach (DataGridViewRow row in grid.Rows)
                    if (decoded.Values.TryGetValue((string)row.Cells[1].Value, out string value))
                        row.Cells[4].Value = value;
            }
            finally { applying = false; }
            RefreshPreview();
        }
        catch (Exception e) when (e is InvalidDataException or IOException or FormatException)
        {
            ShowStatus("読み込み失敗: " + e.Message, true);
        }
    }

    private void ShowStatus(string value, bool error)
    {
        status.ForeColor = error ? Graph.Udp : Graph.Mint;
        status.Text = value;
    }

    private static string AsHex(byte[] data) => BitConverter.ToString(data).Replace('-', ' ');
}
