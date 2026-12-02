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

    private readonly Dictionary<string, CaptureFieldMatch[]> identifiers = new(StringComparer.Ordinal);

    internal CaptureRegistrationEditor(IReadOnlyList<MessageFormat> definitions, string directory)
    {
        var expanded = ProtocolDocument.Resolve(definitions);
        TitleAndLayout();
        rows.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "メッセージ", ReadOnly = true, FillWeight = 40 });
        rows.Columns.Add(new DataGridViewComboBoxColumn { HeaderText = "通信", DataSource = new[] { "両方", "TCP", "UDP" }, FillWeight = 18 });
        rows.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "どちらかのポート", FillWeight = 22 });
        rows.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "先頭の16進データ", FillWeight = 30 });
        rows.Columns.Add(new DataGridViewButtonColumn { HeaderText = "ヘッダの識別条件", FillWeight = 24 });
        foreach (var definition in expanded)
        {
            int row = rows.Rows.Add(definition.Names?.Japanese ?? definition.Names?.English ?? definition.Name, "両方", "", "", "選択…");
            rows.Rows[row].Tag = definition;
        }
        rows.CellContentClick += (_, args) =>
        {
            if (args.RowIndex >= 0 && args.ColumnIndex == 4)
                ProtocolFiles.Run(this, "ヘッダの識別条件", () => SelectIdentifiers(rows.Rows[args.RowIndex]));
        };
        var info = new Label { Text = "「選択…」でヘッダ内の項目にチェックし、メッセージIDなどの値を入力します。\n" +
            "ポートや先頭バイトの条件も併用できます。複数指定した条件はすべて一致が必要です。",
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

    private void SelectIdentifiers(DataGridViewRow row)
    {
        var definition = (MessageFormat)row.Tag;
        using var dialog = new CaptureHeaderMatchEditor(definition, identifiers.GetValueOrDefault(definition.Name) ?? []);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        identifiers[definition.Name] = dialog.Selected;
        row.Cells[4].Value = dialog.Selected.Length == 0 ? "選択…" : $"{dialog.Selected.Length} 項目…";
    }

    private void TitleAndLayout()
    {
        Text = "通信マップにメッセージを登録";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(840, 430);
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
            var definition = (MessageFormat)row.Tag;
            var selected = identifiers.GetValueOrDefault(definition.Name);
            if (string.IsNullOrEmpty(portText) && string.IsNullOrEmpty(prefix) && selected is not { Length: > 0 }) continue;
            int? port = null;
            if (!string.IsNullOrEmpty(portText))
            {
                if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ||
                    parsed is < 1 or > 65535)
                    throw new InvalidDataException("ポートは 1～65535 の整数で指定してください。");
                port = parsed;
            }
            string protocol = row.Cells[1].Value as string;
            rules.Add(new(definition.Name, protocol is "TCP" or "UDP" ? protocol : null, port, prefix, selected));
        }
        if (rules.Count == 0) throw new InvalidDataException("少なくとも1行にヘッダの識別条件、ポート、または先頭の16進データを指定してください。");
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
