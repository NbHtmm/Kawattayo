using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace TrafficLab;

/// @brief 1台分のログ。パイプの受信スレッドを止めず、画面側でまとめて描画する。
internal sealed class NodeHistoryPanel : UserControl
{
    private const int DisplayLimit = 500;
    private const int QueueLimit = 1200;
    private readonly ConcurrentQueue<TrafficEvent> incoming = new();
    private readonly Queue<TrafficEvent> history = new();
    private readonly ListView rows = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
        BackColor = Graph.Surface, ForeColor = Graph.Ink, HideSelection = false, AccessibleName = "通信ログ"
    };
    private readonly TextBox details = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
        BackColor = Graph.Surface, ForeColor = Graph.Ink, AccessibleName = "通信ログの内容"
    };
    private readonly Label notice = new() { AutoSize = true, ForeColor = Graph.Muted };
    private readonly CheckBox onlySequence = new() { Text = "シーケンスの記録のみ", AutoSize = true };
    private readonly CheckBox follow = new() { Text = "最新行へ移動", AutoSize = true, Checked = true };
    private int queued;
    private int skipped;

    internal NodeHistoryPanel()
    {
        Dock = DockStyle.Fill;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 59));
        Controls.Add(layout);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        actions.Controls.Add(new Label { Text = "通信ログ", AutoSize = true, Margin = new Padding(3, 5, 10, 0) });
        actions.Controls.Add(onlySequence);
        actions.Controls.Add(follow);
        var clear = new Button { Text = "ログを消去", AutoSize = true };
        actions.Controls.Add(clear);
        actions.Controls.Add(notice);
        layout.Controls.Add(actions, 0, 0);
        rows.Columns.Add("時刻", 103);
        rows.Columns.Add("種別", 117);
        rows.Columns.Add("プロトコル", 90);
        rows.Columns.Add("相手ポート", 95);
        rows.Columns.Add("内容", 360);
        layout.Controls.Add(rows, 0, 1);
        layout.Controls.Add(details, 0, 2);
        rows.SelectedIndexChanged += (_, _) => details.Text = rows.SelectedItems.Count == 1
            ? ((TrafficEvent)rows.SelectedItems[0].Tag).Detail : "";
        onlySequence.CheckedChanged += (_, _) => Rebuild();
        clear.Click += (_, _) =>
        {
            while (incoming.TryDequeue(out _)) Interlocked.Decrement(ref queued);
            history.Clear();
            Interlocked.Exchange(ref skipped, 0);
            notice.Text = "";
            Rebuild();
        };
    }

    internal void Enqueue(TrafficEvent item)
    {
        if (Interlocked.Increment(ref queued) <= QueueLimit) incoming.Enqueue(item);
        else
        {
            Interlocked.Decrement(ref queued);
            Interlocked.Increment(ref skipped);
        }
    }

    internal void Flush()
    {
        if (incoming.IsEmpty) return;
        rows.BeginUpdate();
        try
        {
            for (int i = 0; i < 100 && incoming.TryDequeue(out var item); i++)
            {
                Interlocked.Decrement(ref queued);
                history.Enqueue(item);
                if (history.Count > DisplayLimit)
                {
                    var dropped = history.Dequeue();
                    if (rows.Items.Count != 0 && ReferenceEquals(rows.Items[0].Tag, dropped)) rows.Items.RemoveAt(0);
                }
                Add(item);
            }
            int lost = Volatile.Read(ref skipped);
            notice.Text = lost == 0 ? "" : $"表示省略: {lost}件";
            if (follow.Checked && rows.Items.Count != 0) rows.Items[^1].EnsureVisible();
        }
        finally { rows.EndUpdate(); }
    }

    private void Rebuild()
    {
        rows.BeginUpdate();
        try
        {
            rows.Items.Clear();
            foreach (var item in history) Add(item);
            if (follow.Checked && rows.Items.Count != 0) rows.Items[^1].EnsureVisible();
        }
        finally { rows.EndUpdate(); }
    }

    private void Add(TrafficEvent item)
    {
        if (onlySequence.Checked && item.Kind is not ("RULE" or "FWD" or "BACK")) return;
        var (label, tint) = item.Kind switch
        {
            "RX" => ("受信", Graph.Mint), "TX" => ("送信", Graph.Tcp),
            "RULE" => ("シーケンス", Graph.Ink), "FWD" => ("中継送信", Graph.Tcp), "BACK" => ("中継受信", Graph.Mint),
            "WARN" or "ERROR" => ("エラー", Graph.Udp), "PAUSE" => ("一時停止", Graph.Muted),
            "ACTIVE" => ("動作設定", Graph.Muted), _ => ("起動", Graph.Muted)
        };
        string detail = item.Detail ?? "";
        string port = item.Port == 0 ? "" : item.Port.ToString();
        rows.Items.Add(new ListViewItem([item.Time.ToString("HH:mm:ss.fff"), label, item.Protocol, port,
            detail.Replace('\r', ' ').Replace('\n', ' ')]) { Tag = item, ForeColor = tint });
    }
}
