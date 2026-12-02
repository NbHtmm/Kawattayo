using System;
using System.Drawing;
using System.Windows.Forms;

namespace TrafficLab;

internal sealed class TranslationApiEditor : Form
{
    internal TranslationApiEditor(TranslationApiSettings old, Action<TranslationApiSettings> persist = null)
    {
        Text = "AI翻訳の接続設定";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(780, 495);
        MinimumSize = new Size(635, 500);
        Font = new Font("Yu Gothic UI", 10);
        BackColor = Color.FromArgb(20, 27, 40);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 7, Padding = new Padding(10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 173));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        Controls.Add(layout);

        TextBox Field(int row, string label, string value, int maximum)
        {
            layout.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, ForeColor = Graph.Ink,
                TextAlign = ContentAlignment.MiddleLeft }, 0, row);
            var control = new TextBox { Text = value ?? "", Dock = DockStyle.Fill, MaxLength = maximum };
            layout.Controls.Add(control, 1, row);
            return control;
        }

        var url = Field(0, "ベースURL", old.BaseUrl, 512);
        var model = Field(1, "モデル名", old.Model, 160);
        var key = Field(2, "APIキーの環境変数名", old.KeyEnvironment, 80);
        var help = new Label { Dock = DockStyle.Fill, ForeColor = Graph.Ink,
            Text = "OpenAI互換 Chat Completions（通常は /v1）。例: http://127.0.0.1:11434/v1\nキー不要なら空欄。保存するのは変数名だけです。CSV補完は常に通信しません。" };
        layout.Controls.Add(help, 0, 3); layout.SetColumnSpan(help, 2);
        var prompt = Field(4, "翻訳プロンプト（編集可）", old.EffectivePrompt, TranslationApiSettings.PromptLimit);
        prompt.Name = "editableTranslationPrompt";
        prompt.Multiline = prompt.AcceptsReturn = true;
        prompt.ScrollBars = ScrollBars.Vertical;
        var rules = Field(5, "出力ルール（固定）", TranslationApi.FixedRules.ReplaceLineEndings(), 2000);
        rules.Name = "fixedTranslationRules";
        rules.Multiline = rules.ReadOnly = true;
        rules.ScrollBars = ScrollBars.Vertical;
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        layout.Controls.Add(row, 0, 6); layout.SetColumnSpan(row, 2);
        var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel };
        var save = new Button { Text = "保存", AutoSize = true };
        var reset = new Button { Text = "プロンプトを既定に戻す", AutoSize = true };
        reset.Click += (_, _) => prompt.Text = TranslationApiSettings.DefaultPrompt;
        row.Controls.AddRange([cancel, save, reset]);
        CancelButton = cancel;
        save.Click += (_, _) => ProtocolFiles.Run(this, "AI翻訳の接続設定", () => {
            var settings = new TranslationApiSettings(url.Text.Trim(), model.Text.Trim(), key.Text.Trim(), prompt.Text.Trim());
            _ = settings.Endpoint();
            if (persist == null) settings.Save();
            else persist(settings);
            DialogResult = DialogResult.OK;
        });
    }
}
