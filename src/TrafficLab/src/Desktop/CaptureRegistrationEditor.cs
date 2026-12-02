using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TrafficLab;

internal sealed class CaptureRegistrationEditor : Form
{
    internal const string DirectoryVariable = "KAWATTAYO_TRAFFICLAB_REGISTRATIONS";

    private readonly DataGridView rows = new() {
        Dock = DockStyle.Fill, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false
    };

    internal CaptureRegistrationEditor(IReadOnlyList<MessageFormat> definitions, string directory)
    {
        _ = ProtocolDocument.Resolve(definitions);
        TitleAndLayout();
        rows.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "メッセージ", ReadOnly = true, FillWeight = 40 });
        rows.Columns.Add(new DataGridViewComboBoxColumn { HeaderText = "通信", DataSource = new[] { "両方", "TCP", "UDP" }, FillWeight = 18 });
        rows.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "どちらかのポート", FillWeight = 22 });
        rows.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "先頭の16進データ", FillWeight = 30 });
        foreach (var definition in definitions.Where(d => !d.IsStructure))
        {
            int row = rows.Rows.Add(definition.Names?.Japanese ?? definition.Names?.English ?? definition.Name, "両方", "", "");
            rows.Rows[row].Tag = definition.Name;
        }
        var info = new Label { Text = "登録する行にポートか先頭のバイト列を設定します（例：ポート 9100 / 先頭 A1 05）。\n" +
            "両方を指定した場合は両方が一致し、定義で全データをデコードできるパケットだけに表示します。",
            AutoSize = false, Dock = DockStyle.Top, Height = 52 };
        var save = new Button { Text = "登録して閉じる", AutoSize = true };
        var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, save]);
        Controls.Add(rows);
        Controls.Add(buttons);
        Controls.Add(info);
        CancelButton = cancel;
        save.Click += (_, _) => ProtocolFiles.Run(this, "通信マップに登録", () => Save(definitions, directory));
    }

    private void TitleAndLayout()
    {
        Text = "通信マップにメッセージを登録";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(685, 430);
        MinimumSize = new Size(550, 350);
        Padding = new Padding(12);
    }

    private void Save(IReadOnlyList<MessageFormat> definitions, string directory)
    {
        if (!rows.EndEdit()) return;
        var rules = new List<CaptureMessageRule>();
        foreach (DataGridViewRow row in rows.Rows)
        {
            var portText = Convert.ToString(row.Cells[2].Value, CultureInfo.InvariantCulture)?.Trim();
            var prefix = Convert.ToString(row.Cells[3].Value, CultureInfo.InvariantCulture)?.Trim();
            if (string.IsNullOrEmpty(portText) && string.IsNullOrEmpty(prefix)) continue;
            int? port = null;
            if (!string.IsNullOrEmpty(portText))
            {
                if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ||
                    parsed is < 1 or > 65535)
                    throw new InvalidDataException("ポートは 1～65535 の整数で指定してください。");
                port = parsed;
            }
            rules.Add(new((string)row.Tag, row.Cells[1].Value as string is "TCP" or "UDP" ? (string)row.Cells[1].Value : null, port, prefix));
        }
        if (rules.Count == 0) throw new InvalidDataException("少なくとも1行にポートか先頭の16進データを指定してください。");
        byte[] data = CaptureMessageCatalog.Write(definitions, rules.ToArray());
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        Directory.CreateDirectory(root);
        using var dialog = new SaveFileDialog {
            Filter = "通信マップ登録 (*.tlcapture.json)|*.tlcapture.json", DefaultExt = "tlcapture.json",
            AddExtension = true, InitialDirectory = root, FileName = "messages.tlcapture.json"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string file = Path.GetFullPath(dialog.FileName);
        if (!string.Equals(Path.GetDirectoryName(file), root, StringComparison.OrdinalIgnoreCase) ||
            !file.EndsWith(".tlcapture.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"通信マップの共有フォルダ（{root}）に登録してください。");
        ProtocolFiles.WriteAtomic(file, data);
        DialogResult = DialogResult.OK;
    }
}
