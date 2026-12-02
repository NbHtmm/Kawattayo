using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TrafficLab;

internal sealed record UnknownTerm(string Original, string Candidate);

internal sealed class UnknownTermsEditor : Form
{
    private readonly DataGridView table = ScenarioEditor.Grid();
    private readonly TranslationDictionaries dictionaries;
    internal Dictionary<DictionaryKind, NameDictionary> Result { get; private set; }

    internal UnknownTermsEditor(IEnumerable<UnknownTerm> unknown, TranslationDictionaries dictionaries, bool windows)
    {
        this.dictionaries = dictionaries;
        Text = "未登録語の確認・辞書登録";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(950, 570);
        MinimumSize = new Size(670, 350);
        BackColor = Color.FromArgb(20, 27, 40);
        Font = new Font("Yu Gothic UI", 10);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new Padding(8) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        Controls.Add(layout);
        layout.Controls.Add(new Label { Dock = DockStyle.Fill, ForeColor = Graph.Ink,
            Text = (windows ? "Windowsの単語分割候補です。" : "Windowsの単語分割が使えなかったため、元の断片を表示しています。") +
                "\n分割が違う場合は「登録する日本語」を修正し、不足分は行を追加してください。専門用語は複合語全体で登録できます。\n英訳が空の行は登録されません。登録した語は今回の翻訳から使えます。" }, 0, 0);
        layout.Controls.Add(table, 0, 1);
        table.AccessibleName = "辞書登録する未登録語";
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "元の名称", ReadOnly = true, Width = 220 });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "登録する日本語", Width = 210, MaxInputLength = 120 });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "英訳", Width = 220, MaxInputLength = 120 });
        table.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "専門用語", Width = 110 });
        foreach (var term in unknown) table.Rows.Add(term.Original, term.Candidate, "", false);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        layout.Controls.Add(actions, 0, 2);
        var skip = new Button { Text = "今回は登録しない", AutoSize = true, DialogResult = DialogResult.Cancel };
        var save = new Button { Text = "辞書に登録", AutoSize = true };
        var add = new Button { Text = "行追加", AutoSize = true };
        actions.Controls.AddRange([skip, save, add]);
        CancelButton = skip;
        add.Click += (_, _) => {
            table.EndEdit();
            object original = table.CurrentRow?.Cells[0].Value;
            int index = table.Rows.Add(original, "", "", false);
            table.CurrentCell = table.Rows[index].Cells[1];
            table.BeginEdit(true);
        };
        save.Click += (_, _) => ProtocolFiles.Run(this, "辞書登録", () => {
            Result = Collect();
            DialogResult = DialogResult.OK;
        });
    }

    private Dictionary<DictionaryKind, NameDictionary> Collect()
    {
        table.EndEdit();
        var result = new Dictionary<DictionaryKind, NameDictionary>();
        foreach (var kind in new[] { DictionaryKind.General, DictionaryKind.Technical })
        {
            var incoming = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var old = dictionaries[kind].Rows.ToDictionary(x => x.From, x => x.To, StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in table.Rows)
            {
                var effective = row.Cells[3].Value is true ? DictionaryKind.Technical : DictionaryKind.General;
                if (effective != kind) continue;
                string ja = Convert.ToString(row.Cells[1].Value)?.Trim() ?? "";
                string en = Convert.ToString(row.Cells[2].Value)?.Trim() ?? "";
                if (en.Length == 0) continue;
                if ((old.TryGetValue(ja, out var existing) || incoming.TryGetValue(ja, out existing)) && existing != en)
                    throw new InvalidDataException($"「{ja}」には別の英訳が登録されています。辞書CSVで確認してください。");
                incoming[ja] = en;
            }
            var additions = incoming.Where(x => !old.ContainsKey(x.Key)).Select(x => (x.Key, x.Value)).ToArray();
            if (additions.Length > 0) result.Add(kind, new NameDictionary(dictionaries[kind].Rows.Concat(additions)));
        }
        return result;
    }
}
