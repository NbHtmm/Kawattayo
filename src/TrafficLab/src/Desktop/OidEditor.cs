using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace TrafficLab;

internal sealed class OidEditor : Form
{
    private readonly DataGridView table = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = true, AllowUserToDeleteRows = true,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersWidth = 44,
        BackgroundColor = Graph.Surface, BorderStyle = BorderStyle.None
    };

    internal List<SnmpOidEntry> Result { get; private set; }

    internal OidEditor(List<SnmpOidEntry> current)
    {
        Text = "SNMP / 応答するOID";
        ClientSize = new Size(720, 370);
        MinimumSize = new Size(580, 300);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Graph.Surface;
        var help = new Label
        {
            Dock = DockStyle.Top, Height = 48, Padding = new Padding(10, 6, 8, 0),
            ForeColor = Graph.Ink,
            Text = "ここで登録したOIDだけ応答します。空のまま適用すると標準4項目を使います。\r\nGETNEXTは数値順で次のOIDを返します。最大32件。"
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4) };
        var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel };
        var ok = new Button { Text = "適用", AutoSize = true };
        var reset = new Button { Text = "標準4項目に戻す", AutoSize = true };
        buttons.Controls.AddRange([ok, cancel, reset]);
        reset.Click += (_, _) => table.Rows.Clear();
        ok.Click += (_, _) => Apply();
        AcceptButton = ok; CancelButton = cancel;

        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "OID", FillWeight = 110, MaxInputLength = 220 });
        table.Columns.Add(new DataGridViewComboBoxColumn
        {
            HeaderText = "型", FillWeight = 74, FlatStyle = FlatStyle.Flat,
            DataSource = new[] { "OctetString", "Integer32", "Gauge32", "Counter32", "TimeTicks", "ObjectIdentifier" }
        });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "値", FillWeight = 125, MaxInputLength = 256 });
        table.DefaultCellStyle.BackColor = Graph.Surface;
        table.DefaultCellStyle.ForeColor = Graph.Ink;
        table.DefaultValuesNeeded += (_, e) => e.Row.Cells[1].Value = "OctetString";
        if (current != null)
            foreach (var row in current) table.Rows.Add(row.Oid, row.Type, row.Value);
        Controls.Add(table);
        Controls.Add(help);
        Controls.Add(buttons);
    }

    private void Apply()
    {
        if (!table.EndEdit()) return;
        var rows = new List<SnmpOidEntry>();
        foreach (DataGridViewRow line in table.Rows)
        {
            if (line.IsNewRow) continue;
            var oid = Convert.ToString(line.Cells[0].Value)?.Trim();
            var value = Convert.ToString(line.Cells[2].Value) ?? "";
            var type = Convert.ToString(line.Cells[1].Value);
            if (string.IsNullOrEmpty(oid) && value.Length == 0) continue;
            rows.Add(new SnmpOidEntry { Oid = oid, Type = type, Value = value });
        }
        try { SnmpOidTable.Validate(rows); }
        catch (ArgumentException ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        Result = rows.Count == 0 ? null : rows;
        DialogResult = DialogResult.OK;
    }
}
