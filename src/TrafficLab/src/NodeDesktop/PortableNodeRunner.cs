using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Threading;
using System.Windows.Forms;

namespace TrafficLab;

/// @brief TrafficNode 専用の操作ウィンドウ。通信中に閉じた場合は非表示にする。
internal sealed class PortableNodeRunner : Form
{
    private readonly PortableNodeView _node;
    private bool _stopOnClose;
    internal event Action<string> UnattendedFailure;

    internal PortableNodeRunner(string workerPath, string configPath, string registrationDirectory)
    {
        Text = "単体ノード操作";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(840, 605);
        MinimumSize = new Size(690, 480);
        BackColor = Graph.Surface;
        ForeColor = Graph.Ink;
        Font = new Font("Yu Gothic UI", 10f);
        _node = new PortableNodeView(workerPath, configPath, registrationDirectory) { Dock = DockStyle.Fill };
        Controls.Add(_node);
        _node.CloseRequested += StopAndClose;
        _node.UnexpectedExit += message => UnattendedFailure?.Invoke(message);
    }

    internal void StartConfiguredNode() => _node.StartConfiguredNode();

    internal void CopyStatus(NodeControlResponse response)
    {
        _node.CopyStatus(response);
        response.GuiVisible = Visible;
    }

    private void StopAndClose()
    {
        _stopOnClose = true;
        Close();
        _stopOnClose = false;
    }

    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        // ウィンドウの×は通信を止めず、編集中の内容も保持する。OS の終了要求は妨げない。
        if (args.CloseReason == CloseReason.UserClosing && !_stopOnClose && _node.IsRunning)
        {
            Hide();
            args.Cancel = true;
        }
        else if (args.CloseReason == CloseReason.UserClosing)
        {
            args.Cancel = !_node.ConfirmClose();
        }
        base.OnFormClosing(args);
    }
}

/// @brief 設定・操作・ログはホストウィンドウに依存しないノード1台分の部品に置く。
internal sealed class PortableNodeView : UserControl
{
    internal event Action CloseRequested;
    internal event Action<string> UnexpectedExit;
    internal bool IsRunning => peer?.Alive == true;
    private readonly string workerPath;
    private readonly string registrationDirectory;
    private readonly string configPath;
    private string startedPath;
    private NodeConfiguration config;
    private Node runningSettings;
    private Peer peer;
    private readonly TextBox data = new() { Width = 460, MaxLength = Format.MaxData * 2 };
    private readonly NumericUpDown interval = new() { Minimum = 100, Maximum = 60000, Width = 90 };
    private readonly Label status = new() { AutoSize = true };
    private readonly NodeHistoryPanel history = new();
    private readonly Button start = new() { AutoSize = true, Text = "設定で起動" };
    private readonly Button stop = new() { AutoSize = true, Text = "ノード停止", Enabled = false };
    private readonly Button pause = new() { AutoSize = true, Text = "一時停止", Enabled = false };
    private readonly Button apply = new() { AutoSize = true, Text = "稼働中のノードに適用", Enabled = false };
    private readonly Button edit = new() { AutoSize = true, Text = "メッセージ・シーケンスを編集…" };
    private readonly Button reload = new() { AutoSize = true, Text = "設定を再読込", Enabled = false };
    private readonly Button manual = new() { AutoSize = true, Text = "メッセージ送信…", Enabled = false };
    private readonly Button resetManual = new() { AutoSize = true, Text = "手動接続を閉じる", Enabled = false };
    private readonly Button save = new() { AutoSize = true, Text = "ノード設定を保存…" };
    private readonly System.Windows.Forms.Timer poll = new() { Interval = 120 };
    private readonly System.Diagnostics.Stopwatch startup = new();
    private string lastError;
    private int pending;
    private bool dirty;
    private bool controlBusy;
    private bool disposed;

    internal PortableNodeView(string workerPath, string configPath, string registrationDirectory)
    {
        this.workerPath = workerPath;
        this.configPath = configPath;
        this.registrationDirectory = registrationDirectory;
        config = NodeConfiguration.Load(configPath);
        bool traffic = config.Kind == "Traffic";
        bool snmp = config.Kind == "SNMP";
        bool scripted = Format.Scripted(config.Kind);
        BackColor = Graph.Surface;
        ForeColor = Graph.Ink;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, traffic ? 251 : 188));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);
        var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Dock = DockStyle.Fill, AutoScroll = true };
        layout.Controls.Add(body, 0, 0);
        layout.Controls.Add(history, 0, 1);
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
        authoring.Controls.Add(reload);
        authoring.Controls.Add(manual);
        authoring.Controls.Add(resetManual);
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
        close.Click += (_, _) => CloseRequested?.Invoke();
        pause.Click += (_, _) => Send(!peer.Paused, false);
        apply.Click += (_, _) => Send(peer.Paused, true);
        edit.Click += (_, _) => Attempt(EditScenario);
        save.Click += (_, _) => Attempt(SaveSettings);
        reload.Click += async (_, _) => await ReloadRunning();
        manual.Click += async (_, _) => await SendOnce();
        resetManual.Click += async (_, _) =>
        {
            var current = peer;
            if (current == null || controlBusy) return;
            try
            {
                await current.ControlAsync(new NodeControlRequest { Operation = "resetManual" });
                if (!disposed && peer == current) StatusMessage("手動接続を閉じました。");
            }
            catch (Exception ex) { if (!disposed && peer == current) StatusMessage(ex.Message); }
        };
        data.TextChanged += (_, _) => MarkDirty();
        interval.ValueChanged += (_, _) => MarkDirty();
        status.Text = "設定を読み込みました。";
        poll.Tick += OnPoll;
    }

    private void OnPoll(object sender, EventArgs args)
    {
        // 画面が閉じている間はログを有限のキューに残し、リストの再描画は行わない。
        if (Visible)
        {
            history.Flush();
        }
        RefreshStatus();
    }

    internal bool ConfirmClose() => !dirty || MessageBox.Show(FindForm(), "保存していない設定を破棄しますか？",
        "未保存の設定", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;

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
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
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
        if (picker.ShowDialog(FindForm()) != DialogResult.OK) return;
        config.Save(picker.FileName);
        // 別名保存を行っても、パイプの対象を勝手に切り替えない。
        if (!string.Equals(configPath, Path.GetFullPath(picker.FileName), StringComparison.OrdinalIgnoreCase))
        {
            status.Text = "別名で保存しました。コピーを使うには別のノードとして開いてください。";
            return;
        }
        dirty = false;
        status.Text = peer == null ? "設定を保存しました。" : "設定を保存しました。稼働中のノードには「設定を再読込」で反映できます。";
    }

    private void Start() => StartConfiguredNode();

    internal void StartConfiguredNode()
    {
        // 起動要求が重なっても現在の子ノードを使う。
        if (IsRunning)
        {
            return;
        }
        if (dirty)
        {
            throw new InvalidOperationException("未保存の変更があります。先にノード設定を保存してください。");
        }
        if (peer != null)
        {
            Stop("終了したノードを片付けました。");
        }
        // 再起動時は設定ファイルが正本。前回の一時的なパイプ操作は引き継がない。
        runningSettings = NodeConfiguration.Load(configPath).ToNode();
        if (runningSettings.Kind != config.Kind) throw new InvalidDataException("ノードの種類が変更されました。設定を開き直してください。");
        pending = 0;
        Volatile.Write(ref lastError, null);
        var candidate = new Peer(workerPath, configPath, config.Kind, e => {
            history.Enqueue(e);
            if (e.Kind == "ERROR") Volatile.Write(ref lastError, e.Detail);
        });
        try { candidate.Start(); }
        catch { candidate.Dispose(); throw; }
        peer = candidate;
        startedPath = Path.GetFullPath(configPath);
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
        history.Flush();
        start.Enabled = true;
        stop.Enabled = pause.Enabled = apply.Enabled = reload.Enabled = manual.Enabled = resetManual.Enabled = false;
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

    private async Task ReloadRunning()
    {
        var current = peer;
        if (current == null || controlBusy) return;
        if (dirty) { status.Text = "先に編集中の設定を保存してください。"; return; }
        if (!string.Equals(startedPath, Path.GetFullPath(configPath), StringComparison.OrdinalIgnoreCase))
        { status.Text = "別名で保存した設定を使うには、ノードを再起動してください。"; return; }
        try
        {
            var candidate = NodeConfiguration.Load(startedPath);
            controlBusy = true;
            RefreshStatus();
            await current.ControlAsync(new NodeControlRequest { Operation = "reload" });
            if (peer != current || disposed) return;
            config = candidate;
            runningSettings = candidate.ToNode();
            if (config.Kind is "Traffic" or "SNMP") data.Text = config.Data;
            if (config.Kind == "Traffic") interval.Value = config.IntervalMs;
            dirty = false;
            StatusMessage("設定を再読込しました。");
        }
        catch (Exception ex) { if (!disposed && peer == current) StatusMessage(ex.Message); }
        finally
        {
            controlBusy = false;
            if (!disposed && peer == current) RefreshStatus();
        }
    }

    private async Task SendOnce()
    {
        var current = peer;
        if (current == null || controlBusy) return;
        try
        {
            controlBusy = true;
            RefreshStatus();
            var state = await current.ControlAsync(new NodeControlRequest { Operation = "status" });
            if (peer != current || disposed) return;
            if (state.Destinations is not { Count: > 0 }) { StatusMessage("設定にTCP/UDPの送信先がありません。"); return; }
            using var dialog = new ManualNodeMessageDialog(state.Destinations, config.Scenario);
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK || peer != current) return;
            var response = await current.ControlAsync(dialog.Request);
            if (!disposed && peer == current) StatusMessage($"{response.BytesSent} バイト送信しました。");
        }
        catch (Exception ex) { if (!disposed && peer == current) StatusMessage(ex.Message); }
        finally
        {
            controlBusy = false;
            if (!disposed && peer == current) RefreshStatus();
        }
    }

    internal void CopyStatus(NodeControlResponse response)
    {
        response.Running = IsRunning;
        response.Ready = peer != null && peer.Applied != 0;
        response.Paused = peer?.Paused ?? false;
        response.TcpPort = peer?.TcpPort ?? 0;
        response.UdpPort = peer?.UdpPort ?? 0;
        if (IsRunning)
        {
            response.ProcessId = peer.Process.Id;
        }
    }

    private long showStatusUntil;
    private void StatusMessage(string message)
    {
        status.Text = message;
        showStatusUntil = Environment.TickCount64 + 4500;
    }

    private void RefreshStatus()
    {
        string error = Volatile.Read(ref lastError);
        if (!peer.Alive)
        {
            string failure = error ?? "ノードが終了しました。";
            Stop(failure);
            UnexpectedExit?.Invoke(failure);
            return;
        }
        bool ready = peer.Applied != 0;
        bool applying = pending != 0 && peer.Applied != pending;
        pause.Enabled = apply.Enabled = reload.Enabled = manual.Enabled = resetManual.Enabled = ready && !applying && !controlBusy;
        pause.Text = peer.Paused ? "再開" : "一時停止";
        if (error != null)
            status.Text = error;
        else if (!ready && startup.ElapsedMilliseconds > 5500)
            status.Text = "ノード設定の反映がタイムアウトしました。";
        else if (ready && Environment.TickCount64 >= showStatusUntil)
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
