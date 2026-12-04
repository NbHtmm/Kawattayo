using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace TrafficLab;

/// @brief 共通制御APIへ1回分の送信だけを依頼する。
internal sealed class ManualNodeMessageDialog : Form
{
    internal NodeControlRequest Request { get; private set; }

    internal ManualNodeMessageDialog(IReadOnlyList<NodeControlDestination> destinations, ProtocolScenario scenario)
    {
        Text = "メッセージを1回送信";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(580, 320);
        BackColor = Graph.Surface;
        ForeColor = Graph.Ink;
        Font = new Font("Yu Gothic UI", 10f);
        var body = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(13), AutoScroll = true };
        Controls.Add(body);
        var target = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 470, AccessibleName = "接続先" };
        foreach (var destination in destinations)
            target.Items.Add($"{destination.Protocol}  {destination.Address}:{destination.Port}");
        target.SelectedIndex = 0;
        body.Controls.Add(new Label { Text = "送信先", AutoSize = true });
        body.Controls.Add(target);
        var formats = scenario?.Formats.Where(f => !f.IsStructure).ToArray() ?? [];
        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 470, AccessibleName = "形式" };
        mode.Items.Add("UTF-8 テキスト");
        mode.Items.Add("16進数（区切りなし）");
        foreach (var format in formats) mode.Items.Add("登録済み: " + (format.Names?.Japanese ?? format.Name));
        mode.SelectedIndex = 0;
        body.Controls.Add(new Label { Text = "メッセージの形式", AutoSize = true });
        body.Controls.Add(mode);
        var hint = new Label { Text = "送りたいテキストを入力します。", AutoSize = true };
        body.Controls.Add(hint);
        var entry = new TextBox { Width = 500, Height = 75, Multiline = true, MaxLength = 10000, AccessibleName = "送信内容" };
        body.Controls.Add(entry);
        mode.SelectedIndexChanged += (_, _) => hint.Text = mode.SelectedIndex >= 2
            ? "フィールド値を JSON で入力します。例: {\u0022type\u0022:\u00221\u0022}"
            : mode.SelectedIndex == 1 ? "16進数を入力します。例: 0A1B" : "送りたいテキストを入力します。";
        var keep = new CheckBox { Text = "続けて同じ接続を使い、返信も記録する", Checked = true, AutoSize = true };
        body.Controls.Add(keep);
        var error = new Label { AutoSize = true, ForeColor = Graph.Udp };
        body.Controls.Add(error);
        var actions = new FlowLayoutPanel { AutoSize = true };
        var send = new Button { Text = "送信", AutoSize = true };
        var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel };
        actions.Controls.Add(send);
        actions.Controls.Add(cancel);
        body.Controls.Add(actions);
        CancelButton = cancel;
        send.Click += (_, _) =>
        {
            var request = new NodeControlRequest { Operation = keep.Checked ? "sendStep" : "sendOnce", Destination = target.SelectedIndex };
            try
            {
                if (mode.SelectedIndex >= 2)
                {
                    request.FormatName = formats[mode.SelectedIndex - 2].Name;
                    request.Fields = JsonSerializer.Deserialize<Dictionary<string, string>>(entry.Text)
                        ?? throw new JsonException("フィールド値が空です。");
                }
                else if (mode.SelectedIndex == 1) request.Hex = entry.Text.Trim();
                else request.Text = entry.Text;
                Request = request;
                DialogResult = DialogResult.OK;
            }
            catch (JsonException) { error.Text = "フィールド値は名前と文字列の JSON オブジェクトで入力してください。"; }
        };
    }
}
