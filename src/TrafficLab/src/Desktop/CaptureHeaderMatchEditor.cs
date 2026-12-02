using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TrafficLab;

internal sealed class CaptureHeaderMatchEditor : Form
{
    private readonly DataGridView table = new()
    {
        Dock = DockStyle.Fill, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false
    };

    internal CaptureFieldMatch[] Selected { get; private set; } = [];

    internal CaptureHeaderMatchEditor(MessageFormat message, CaptureFieldMatch[] selected)
    {
        Text = "ヘッダの識別条件 · " + (message.Names?.Japanese ?? message.Name);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(665, 385);
        MinimumSize = new Size(550, 295);
        Padding = new Padding(12);
        table.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "識別に使う", FillWeight = 21 });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "ヘッダ項目", FillWeight = 49, ReadOnly = true });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "一致する値 (10進 / 0x付き16進)", FillWeight = 57 });
        foreach (var field in message.Fields.Where(field => field.IsHeader && field.Kind == "UInt"))
        {
            var match = Array.Find(selected, item => item.Field == field.Name);
            int index = table.Rows.Add(match is not null, field.Name + $" ({field.Bits} bit)", match?.Value);
            table.Rows[index].Tag = field.Name;
        }

        var hint = new Label
        {
            Dock = DockStyle.Top, Height = 49,
            Text = table.Rows.Count == 0 ? "メッセージ定義で「ヘッダ」にチェックした UInt 項目がありません。" :
                "メッセージIDなど、固定の値で判定できる項目を選びます。\nシーケンス番号など、チェックしていない項目の値は照合に使いません。"
        };
        var okay = new Button { Text = "適用", AutoSize = true };
        var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 43, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, okay]);
        Controls.Add(table);
        Controls.Add(buttons);
        Controls.Add(hint);
        CancelButton = cancel;
        okay.Click += (_, _) => ProtocolFiles.Run(this, "ヘッダの識別条件", () => Apply(message));
    }

    private void Apply(MessageFormat message)
    {
        if (!table.EndEdit()) return;
        var selected = table.Rows.Cast<DataGridViewRow>().Where(row => row.Cells[0].Value is true)
            .Select(row => new CaptureFieldMatch((string)row.Tag, Convert.ToString(row.Cells[2].Value))).ToArray();
        Selected = CaptureMessageCatalog.CompileFields(message, selected);
        DialogResult = DialogResult.OK;
    }
}
