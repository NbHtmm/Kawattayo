using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace TrafficLab;

/// @brief 設定ファイルを編集し、保存した内容で単体ノードを起動する。
internal sealed class PortableNodeRunner : Form
{
    private readonly string workerPath;
    private readonly string registrationDirectory;
    private string configPath;
    private NodeConfiguration config;
    private Node runningSettings;
    private Peer peer;
    private readonly TextBox data = new() { Width = 460, MaxLength = 1200 };
    private readonly NumericUpDown interval = new() { Minimum = 100, Maximum = 60000, Width = 90 };
    private readonly Label status = new() { AutoSize = true };
    private readonly Button start = new() { AutoSize = true, Text = "設定で起動" };
    private readonly Button stop = new() { AutoSize = true, Text = "ノード停止", Enabled = false };
    private readonly Button pause = new() { AutoSize = true, Text = "一時停止", Enabled = false };
    private readonly Button apply = new() { AutoSize = true, Text = "稼働中のノードに適用", Enabled = false };
    private readonly Button edit = new() { AutoSize = true, Text = "メッセージ・シーケンスを編集…" };
    private readonly Button save = new() { AutoSize = true, Text = "ノード設定を保存…" };
    private readonly System.Windows.Forms.Timer poll = new() { Interval = 120 };
    private readonly System.Diagnostics.Stopwatch startup = new();
    private string lastError;
    private int pending;
    private bool dirty;
    private bool disposed;

    internal PortableNodeRunner(string workerPath, string configPath, string registrationDirectory)
    {
        this.workerPath = workerPath;
        this.configPath = configPath;
        this.registrationDirectory = registrationDirectory;
        config = NodeConfiguration.Load(configPath);
        bool traffic = config.Kind == "Traffic";
        bool snmp = config.Kind == "SNMP";
        bool scripted = Format.Scripted(config.Kind);
        Text = "単体ノード操作";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(620, 285);
        BackColor = Graph.Surface;
        ForeColor = Graph.Ink;
        Font = new Font("Yu Gothic UI", 10f);
        var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Dock = DockStyle.Fill, Padding = new Padding(14), AutoScroll = true };
        Controls.Add(body);
        body.Controls.Add(new Label { Text = config.Name + "  /  " + config.Kind + "  /  " + config.ListenAddress, AutoSize = true });
        body.Controls.Add(new Label { Text = "実行中の操作は一時的です。保存した設定は単体起動でも使えます。", AutoSize = true });
        if (traffic || snmp)
        {
            body.Controls.Add(new Label { Text = snmp ? "sysName" : "送信データ", AutoSize = true });
            data.Text = config.Data;
            body.Controls.Add(data);
        }
        if (traffic)
        {
            body.Controls.Add(new Label { Text = "送信周期 (ms)", AutoSize = true });
            interval.Value = config.IntervalMs;
            body.Controls.Add(interval);
        }
        var authoring = new FlowLayoutPanel { AutoSize = true };
        if (scripted) authoring.Controls.Add(edit);
        else edit.Visible = false;
        authoring.Controls.Add(save);
        body.Controls.Add(authoring);
        var actions = new FlowLayoutPanel { AutoSize = true };
        var close = new Button { Text = "停止して閉じる", AutoSize = true };
        actions.Controls.Add(start);
        actions.Controls.Add(stop);
        actions.Controls.Add(pause);
        if (traffic || snmp) actions.Controls.Add(apply);
        else apply.Visible = false;
        actions.Controls.Add(close);
        body.Controls.Add(actions);
        body.Controls.Add(status);

        start.Click += (_, _) => Attempt(Start);
        stop.Click += (_, _) => Stop("ノードを停止しました。");
        close.Click += (_, _) => Close();
        pause.Click += (_, _) => Send(!peer.Paused, false);
        apply.Click += (_, _) => Send(peer.Paused, true);
        edit.Click += (_, _) => Attempt(EditScenario);
        save.Click += (_, _) => Attempt(SaveSettings);
        data.TextChanged += (_, _) => MarkDirty();
        interval.ValueChanged += (_, _) => MarkDirty();
        status.Text = "設定を読み込みました。";
        poll.Tick += (_, _) => RefreshStatus();
        FormClosing += (_, e) =>
        {
            if (dirty && MessageBox.Show(this, "保存していない設定を破棄しますか？", Text,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) e.Cancel = true;
        };
    }

    private void MarkDirty()
    {
        dirty = true;
        if (peer == null) status.Text = "設定を編集しました。起動するには先に保存してください。";
    }

    private void Attempt(Action action)
    {
        try { action(); }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private void EditScenario()
    {
        using var dialog = new ScenarioEditor(config.Scenario, config.Kind == "Relay", readOnly: false, registrationDirectory);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        config.Scenario = dialog.Result;
        MarkDirty();
    }

    private void SaveSettings()
    {
        if (config.Kind is "Traffic" or "SNMP") config.Data = data.Text;
        if (config.Kind == "Traffic") config.IntervalMs = (int)interval.Value;
        config.Validate();
        using var picker = new SaveFileDialog { Title = "単体ノード設定を保存", FileName = Path.GetFileName(configPath),
            InitialDirectory = Path.GetDirectoryName(configPath), Filter = "ノード設定 (*.json)|*.json", DefaultExt = "json" };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        config.Save(picker.FileName);
        configPath = picker.FileName;
        dirty = false;
        status.Text = peer == null ? "設定を保存しました。" : "設定を保存しました。メッセージとシーケンスは次回の起動から有効です。";
    }

    private void Start()
    {
        if (dirty) { status.Text = "未保存の変更があります。先にノード設定を保存してください。"; return; }
        // 再起動時は設定ファイルが正本。前回の一時的なパイプ操作は引き継がない。
        runningSettings = NodeConfiguration.Load(configPath).ToNode();
        if (runningSettings.Kind != config.Kind) throw new InvalidDataException("ノードの種類が変更されました。設定を開き直してください。");
        pending = 0;
        Volatile.Write(ref lastError, null);
        var candidate = new Peer(workerPath, configPath, config.Kind, e => {
            if (e.Kind == "ERROR") Volatile.Write(ref lastError, e.Detail);
        });
        try { candidate.Start(); }
        catch { candidate.Dispose(); throw; }
        peer = candidate;
        start.Enabled = false;
        stop.Enabled = true;
        status.Text = "起動中…";
        startup.Restart();
        poll.Start();
    }

    private void Stop(string message)
    {
        poll.Stop();
        peer?.RequestStop();
        peer?.Dispose();
        peer = null;
        start.Enabled = true;
        stop.Enabled = pause.Enabled = apply.Enabled = false;
        pause.Text = "一時停止";
        status.Text = message;
    }

    private void Send(bool paused, bool changeData)
    {
        try
        {
            var node = runningSettings;
            var draft = new Node { Kind = node.Kind, Data = changeData ? data.Text : node.Data,
                Interval = changeData && node.Kind == "Traffic" ? (int)interval.Value : node.Interval,
                Community = node.Community, TimeOffset = node.TimeOffset, SnmpOids = node.SnmpOids, Scenario = node.Scenario };
            pending = peer.Set(draft, paused);
            runningSettings = draft;
            Volatile.Write(ref lastError, null);
        }
        catch (Exception ex) { Volatile.Write(ref lastError, ex.Message); }
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        string error = Volatile.Read(ref lastError);
        if (!peer.Alive)
        {
            Stop(error ?? "ノードが終了しました。");
            return;
        }
        bool ready = peer.Applied != 0;
        bool applying = pending != 0 && peer.Applied != pending;
        pause.Enabled = apply.Enabled = ready && !applying;
        pause.Text = peer.Paused ? "再開" : "一時停止";
        if (error != null)
            status.Text = error;
        else if (!ready && startup.ElapsedMilliseconds > 5500)
            status.Text = "ノード設定の反映がタイムアウトしました。";
        else if (ready)
            status.Text = $"TCP {peer.TcpPort}  /  UDP {peer.UdpPort}  /  送信 {Interlocked.Read(ref peer.Sent)}  受信 {Interlocked.Read(ref peer.Received)}";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            poll?.Dispose();
            peer?.RequestStop();
            peer?.Dispose();
        }
        base.Dispose(disposing);
    }
}
