using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TrafficLab
{
    internal sealed class Launcher : Form
    {
        private readonly Graph graph = new Graph();
        private readonly Panel inspector = new Panel();
        private readonly ListView history = new ListView();
        private readonly Label status = LabelOf("", 11);
        private readonly Label runningBadge = LabelOf("", 10);
        private readonly RadioButton tcpChoice = new RadioButton(), udpChoice = new RadioButton();
        private readonly Button start = ButtonOf("全ノード起動");
        private readonly Button stop = ButtonOf("すべて停止");
        private readonly Button add = ButtonOf("＋ ノード ▾");
        private readonly Button sample = ButtonOf("サンプル ▾");
        private readonly Button open = ButtonOf("開く…");
        private readonly Button save = ButtonOf("保存…");
        private readonly TimerUi poll = new TimerUi();
        private readonly string workerPath;
        private readonly string registrationDirectory;
        private readonly Action<string> openDefinitions;
        private Session session;
        private bool busy, closeRequested;
        private Label peerStatus;
        private Button pauseButton;
        private int pendingCommand;
        private Button applyButton;
        private TextBox nameBox;

        private sealed class TimerUi : System.Windows.Forms.Timer { public TimerUi() { Interval = 160; } }

        public Launcher(string workerPath, string registrationDirectory = null, Action<string> openDefinitions = null)
        {
            this.workerPath = workerPath;
            this.registrationDirectory = registrationDirectory;
            this.openDefinitions = openDefinitions;
            Text = "通信ラボ  /  Kawattayo Traffic Lab";
            ClientSize = new Size(1260, 830); MinimumSize = new Size(925, 660);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(13, 21, 32); ForeColor = Graph.Ink;
            Font = new Font("Yu Gothic UI", 10f);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 2, RowCount = 5 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 308));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 65));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 162));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            Controls.Add(layout);

            var titleBar = new Panel { Dock = DockStyle.Fill };
            var title = LabelOf("通信ラボ", 20); title.Location = new Point(5, 0); titleBar.Controls.Add(title);
            var intro = LabelOf("ローカル通信テスト   /   127.0.0.1 のみ", 10); intro.ForeColor = Graph.Muted;
            intro.Location = new Point(8, 39); titleBar.Controls.Add(intro);
            layout.Controls.Add(titleBar, 0, 0);
            layout.Controls.Add(runningBadge, 1, 0); runningBadge.Dock = DockStyle.Fill;
            runningBadge.TextAlign = ContentAlignment.MiddleRight; runningBadge.AutoSize = false;

            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
            SetupProtocol(tcpChoice, "TCP", Graph.Tcp, true);
            SetupProtocol(udpChoice, "UDP", Graph.Udp, false);
            toolbar.Controls.AddRange(new Control[] { add, LabelOf("線の種類", 9), tcpChoice, udpChoice, sample, open, save, start, stop });
            foreach (Control c in toolbar.Controls) if (c is Label) c.Margin = new Padding(9, 11, 2, 3);
            start.BackColor = Color.FromArgb(30, 99, 125);
            stop.BackColor = Color.FromArgb(102, 53, 66);
            layout.Controls.Add(toolbar, 0, 1); layout.SetColumnSpan(toolbar, 2);

            var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = graph.BackColor, Margin = new Padding(0, 0, 10, 6) };
            viewport.Controls.Add(graph);
            layout.Controls.Add(viewport, 0, 2);
            inspector.Dock = DockStyle.Fill; inspector.AutoScroll = true;
            inspector.BackColor = Graph.Surface; inspector.Margin = new Padding(0, 0, 0, 6);
            layout.Controls.Add(inspector, 1, 2);

            var logs = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 2, 0, 0) };
            var heading = LabelOf("送受信ログ", 10); heading.Dock = DockStyle.Top; heading.Height = 24; heading.AutoSize = false;
            history.Dock = DockStyle.Fill; history.View = View.Details; history.FullRowSelect = true; history.MultiSelect = false;
            history.BackColor = graph.BackColor; history.ForeColor = Graph.Ink; history.BorderStyle = BorderStyle.FixedSingle;
            history.OwnerDraw = true;
            history.DrawColumnHeader += (s, e) => {
                using (var fill = new SolidBrush(Graph.Surface)) e.Graphics.FillRectangle(fill, e.Bounds);
                var b = e.Bounds; b.Inflate(-5, 0);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, history.Font, b, Graph.Ink, TextFormatFlags.VerticalCenter);
            };
            history.DrawItem += (s, e) => {
                using (var fill = new SolidBrush(e.Item.Selected ? Graph.Border : history.BackColor))
                    e.Graphics.FillRectangle(fill, e.Bounds);
            };
            history.DrawSubItem += (s, e) => {
                var b = e.Bounds; b.Inflate(-4, 0);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, history.Font, b, e.Item.ForeColor,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            history.Columns.Add("時刻", 110); history.Columns.Add("ノード", 150); history.Columns.Add("区分", 84);
            history.Columns.Add("相手ポート", 100); history.Columns.Add("データ / 状態", 660);
            logs.Controls.Add(history); logs.Controls.Add(heading);
            layout.Controls.Add(logs, 0, 3); layout.SetColumnSpan(logs, 2);
            status.AutoEllipsis = true; status.AutoSize = false; status.Dock = DockStyle.Fill; status.TextAlign = ContentAlignment.MiddleLeft;
            layout.Controls.Add(status, 0, 4); layout.SetColumnSpan(status, 2);

            AddMenu(add, Tuple.Create("TCP / UDP 模擬", "Traffic"), Tuple.Create("SNMPエージェント", "SNMP"),
                Tuple.Create("NTP時刻サーバー", "NTP"), Tuple.Create("実アプリ", "External"),
                Tuple.Create("対向模擬（形式・応答）", "Scenario"), Tuple.Create("中継（通信書換）", "Relay"));
            var samples = new ContextMenuStrip();
            samples.Items.Add("TCP / UDP の模擬同士", null, (s,e) => { if (ConfirmReplace()) ChangeModel(Topology.Sample()); });
            samples.Items.Add("実アプリと3種類の対向", null, (s,e) => { if (ConfirmReplace()) ChangeModel(Topology.MixedSample()); });
            samples.Items.Add("対向模擬と中継（ビット詰め・可変長）", null, (s,e) => {
                if (ConfirmReplace()) ChangeModel(Topology.ScenarioSample());
            });
            sample.Click += (s,e) => samples.Show(sample, new Point(0, sample.Height));
            FormClosed += (s,e) => samples.Dispose();
            open.Click += (s, e) => Try(() => {
                using var box = new OpenFileDialog { Title = "通信構成・単体ノード設定を開く", Filter = "通信構成 (*.json)|*.json|単体ノード設定 (node.json)|*.json" };
                if (box.ShowDialog(this) != DialogResult.OK) return;
                if (box.FilterIndex == 2 || Path.GetFileName(box.FileName).Equals("node.json", StringComparison.OrdinalIgnoreCase))
                {
                    OpenPortableNode(box.FileName);
                }
                else if (ConfirmReplace()) ChangeModel(Topology.Load(box.FileName));
            });
            save.Click += (s, e) => Try(() => {
                using (var box = new SaveFileDialog { Filter = "通信構成 (*.json)|*.json", DefaultExt = "json", FileName = "traffic-lab.json" })
                    if (box.ShowDialog(this) == DialogResult.OK) { RefreshFormats(); graph.Model.Save(box.FileName); ShowStatus("構成を保存しました。", false); }
            });
            start.Click += async (s, e) => await StartSession();
            stop.Click += async (s, e) => await StopSession();
            graph.Changed += UpdateInspector;
            graph.Failed += m => ShowStatus(m, true);
            poll.Tick += (s,e) => RefreshSession();
            poll.Start();
            FormClosing += OnClosing;
            FormClosed += (s,e) => poll.Dispose();
            ChangeModel(Topology.Sample());
            SetUi();
        }

        /// @brief 単体ノード画面は TrafficNode.exe だけが所有する。
        private void OpenPortableNode(string profile)
        {
            var launch = new ProcessStartInfo(workerPath) { UseShellExecute = false, CreateNoWindow = true };
            launch.ArgumentList.Add("--gui");
            if (string.Equals(Path.GetFileName(profile), NodeConfiguration.FileName, StringComparison.OrdinalIgnoreCase))
            {
                launch.ArgumentList.Add("--config-dir");
                launch.ArgumentList.Add(Path.GetDirectoryName(Path.GetFullPath(profile)));
            }
            else
            {
                launch.ArgumentList.Add(Path.GetFullPath(profile));
            }
            using var child = Process.Start(launch);
            if (child == null)
            {
                throw new IOException("TrafficNode.exe を起動できませんでした。");
            }
        }

        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (session == null && !busy) return;
            e.Cancel = true;
            closeRequested = true;
            if (!busy) FinishClosing();
        }

        private async void FinishClosing()
        {
            if (session != null) await StopSession();
            if (!busy) Close();
        }

        private void AddMenu(Button button, params Tuple<string, string>[] entries)
        {
            var menu = new ContextMenuStrip();
            foreach (var entry in entries)
            {
                string kind = entry.Item2;
                menu.Items.Add(entry.Item1, null, (s,e) => Try(() => graph.Select(graph.Model.NewNode(kind), null)));
            }
            button.Click += (s,e) => menu.Show(button, new Point(0, button.Height));
            FormClosed += (s,e) => menu.Dispose();
        }

        private void SetupProtocol(RadioButton choice, string name, Color tint, bool selected)
        {
            choice.Text = name; choice.Width = 52; choice.Height = 30;
            choice.Margin = new Padding(3, 3, 0, 4); choice.ForeColor = tint;
            choice.Checked = selected;
            choice.CheckedChanged += (s,e) => { if (choice.Checked) graph.Protocol = name; };
        }

        private static Button ButtonOf(string text)
        {
            var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(77, 31), FlatStyle = FlatStyle.Flat,
                BackColor = Graph.Surface, ForeColor = Graph.Ink, Margin = new Padding(3, 3, 3, 4) };
            b.FlatAppearance.BorderColor = Graph.Border;
            return b;
        }

        private static Label LabelOf(string text, float size)
        {
            return new Label { Text = text, Font = new Font("Yu Gothic UI", size), AutoSize = true, ForeColor = Graph.Ink,
                UseMnemonic = false };
        }

        private void ShowStatus(string message, bool error)
        {
            status.Text = message; status.ForeColor = error ? Graph.Udp : Graph.Muted;
        }

        /// <summary>
        /// 起動・書き出し・保存の前に、各ノードの形式を共有のメッセージ定義で最新にする。
        /// 共有の定義を読めないときは空として扱わず、ノードが持つ写しのまま続けて理由を表示する。
        /// </summary>
        private void RefreshFormats()
        {
            // 定義フォルダーを持たない起動（単独の通信ラボ）では、ノードの写しだけを使う。
            if (string.IsNullOrEmpty(registrationDirectory))
            {
                return;
            }
            MessageLibrary library;
            try
            {
                library = MessageLibrary.Load(registrationDirectory);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                ShowStatus("共有のメッセージ定義を読めないため、各ノードが持つ形式のまま続けます：" + e.Message, true);
                return;
            }
            int changed = library.RefreshNodes(graph.Model.Nodes);
            // 実際に更新したときだけ知らせ、表示中の設定画面にも反映する。
            if (changed > 0)
            {
                ShowStatus($"共有のメッセージ定義から {changed} 個のノードの形式を更新しました。", false);
                UpdateInspector();
            }
        }

        private void Try(Action action)
        {
            try { action(); }
            catch (Exception ex) { ShowStatus(ex.Message, true); }
        }

        private bool ConfirmReplace()
        {
            return graph.Model.Nodes.Count == 0 ||
                MessageBox.Show(this, "現在の構成を置き換えますか？必要なら先に保存してください。", Text,
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;
        }

        private void AddNodeExport(FlowLayoutPanel buttons, Node node)
        {
            if (node.Kind == "External") return;
            var export = ButtonOf("ノードを書き出す…");
            export.Enabled = !busy;
            export.Click += (s, e) => Try(() => {
                RefreshFormats();
                var config = NodeConfiguration.Export(graph.Model, node, (dest, protocol) =>
                    session == null ? dest.Port : session.ResolvePort(dest, protocol));
                if (session != null && session.Peers.TryGetValue(node.Id, out var peer) && node.Port == 0)
                {
                    if (peer.TcpPort != 0) config.TcpListenPort = peer.TcpPort;
                    config.UdpListenPort = peer.UdpPort;
                }
                using var picker = new SaveFileDialog { FileName = $"TrafficNode-{node.Id:00}.zip",
                    Title = "模擬ノードを保存", Filter = "模擬ノード ZIP (*.zip)|*.zip", DefaultExt = "zip" };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                NodeBundle.Write(picker.FileName, workerPath, config);
                ShowStatus("ノードEXEと設定・メッセージ定義を ZIP に書き出しました。", false);
            });
            // 右側のインスペクター内で、他の操作を圧迫しない行に置く。
            buttons.WrapContents = true;
            buttons.MaximumSize = new Size(270, 0);
            buttons.Controls.Add(export);
        }

        private void ChangeModel(Topology t)
        {
            graph.Model = t;
            graph.Select(t.Nodes.FirstOrDefault(), null);
            ShowStatus("箱をドラッグして移動。右端の青い点から別の箱へドラッグすると通信線を追加します。", false);
        }

        private void SetUi()
        {
            graph.Locked = busy || session != null;
            start.Enabled = !graph.Locked; stop.Enabled = !busy && session != null;
            add.Enabled = sample.Enabled = open.Enabled = tcpChoice.Enabled = udpChoice.Enabled = !graph.Locked;
            save.Enabled = !busy;
            runningBadge.Text = busy ? "処理中" : session != null ? "●  セッション稼働中" : "○  構成編集中";
            runningBadge.ForeColor = session != null && !busy ? Graph.Mint : Graph.Muted;
            UpdateInspector();
        }

        private async Task StartSession()
        {
            if (session != null || busy) return;
            // 共有のメッセージ定義にない形式を参照するノードがあれば、起動前に止めて理由を示す。
            try { RefreshFormats(); }
            catch (InvalidDataException ex)
            {
                ShowStatus(ex.Message, true);
                return;
            }
            busy = true;
            history.Items.Clear();
            var candidate = new Session(workerPath);
            SetUi();
            ShowStatus("同梱のノードを起動し、待ち受けを準備しています…", false);
            Exception failed = null;
            try
            {
                await Task.Run(() => candidate.Start(graph.Model));
                session = graph.Session = candidate;
                ShowStatus("稼働中。ノードをクリックすると送信データや周期を変更できます。", false);
            }
            catch (Exception ex) { failed = ex; }
            if (failed != null)
            {
                try { await Task.Run(() => candidate.Dispose()); }
                catch (Exception ex) { ShowStatus(ex.Message, true); }
                ShowStatus(failed.Message, true);
            }
            busy = false; SetUi();
            if (closeRequested) FinishClosing();
        }

        private async Task StopSession()
        {
            if (session == null || busy) return;
            busy = true;
            var item = session; graph.Session = session = null; SetUi();
            try
            {
                await Task.Run(() => item.Dispose());
                ShowStatus("全ノードを停止しました。", false);
            }
            catch (Exception ex) { ShowStatus("停止時のエラー: " + ex.Message, true); }
            finally { busy = false; SetUi(); }
            if (closeRequested) Close();
        }

        private void UpdateInspector()
        {
            foreach (Control old in inspector.Controls.Cast<Control>().ToArray()) old.Dispose();
            peerStatus = null; pauseButton = null; applyButton = null; pendingCommand = 0;
            var pane = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Padding = new Padding(12, 8, 8, 11) };
            inspector.Controls.Add(pane);
            var node = graph.CurrentNode;
            var link = graph.CurrentLink;
            if (link != null)
            {
                pane.Controls.Add(LabelOf("通信線", 14));
                var description = LabelOf(graph.Model.Nodes.Find(n => n.Id == link.From).Name + " → " +
                    graph.Model.Nodes.Find(n => n.Id == link.To).Name, 11);
                description.MaximumSize = new Size(270, 0); pane.Controls.Add(description);
                pane.Controls.Add(LabelOf(link.Protocol, 12));
                AddEndpointDetails(pane, link);
                if (!graph.Locked)
                {
                    var delete = ButtonOf("この線を削除");
                    delete.Click += (s,e) => { graph.Model.Links.Remove(link); graph.Select(null, null); };
                    pane.Controls.Add(delete);
                }
                return;
            }
            if (node == null)
            {
                pane.Controls.Add(LabelOf("ノード / 通信線", 14));
                pane.Controls.Add(LabelOf("図から対象を選択してください。", 10));
                return;
            }
            if (node.Kind != "Traffic") { SetupSpecial(pane, node); return; }
            pane.Controls.Add(LabelOf("TCP / UDP 模擬", 14));
            nameBox = TextBoxOf(node.Name); nameBox.MaxLength = 32; nameBox.ReadOnly = graph.Locked;
            nameBox.AccessibleName = "ノード名";
            pane.Controls.Add(LabelOf("表示名", 10)); pane.Controls.Add(nameBox);
            var port = new NumericUpDown { Width = 155, Maximum = 65535, Value = node.Port, Enabled = !graph.Locked,
                AccessibleName = "待ち受けポート" };
            pane.Controls.Add(LabelOf("待ち受けポート（0 = 自動）", 10)); pane.Controls.Add(port);

            var interval = new NumericUpDown { Width = 155, Minimum = 100, Maximum = 60000, Value = node.Interval, Increment = 100,
                AccessibleName = "送信周期 ミリ秒", Enabled = !busy };
            pane.Controls.Add(LabelOf("送信周期 (ms)", 10)); pane.Controls.Add(interval);
            var data = TextBoxOf(node.Data); data.Multiline = true; data.Height = 70; data.MaxLength = Format.MaxData;
            data.AcceptsReturn = true; data.ScrollBars = ScrollBars.Vertical; data.AccessibleName = "送信データ"; data.ReadOnly = busy;
            pane.Controls.Add(LabelOf("送信データ（UTF-8）", 10)); pane.Controls.Add(data);
            var bytes = LabelOf("", 9); bytes.ForeColor = Graph.Muted;
            Action count = () => { try { bytes.Text = $"{Format.Utf8.GetByteCount(data.Text)} / {Format.MaxData} バイト"; }
                                    catch (ArgumentException) { bytes.Text = "入力途中"; } };
            count(); data.TextChanged += (s,e) => count();
            pane.Controls.Add(bytes);
            var respond = new CheckBox { AutoSize = true, Text = "受信時に設定データを返信", Checked = node.ReplyOnReceive,
                ForeColor = Graph.Ink, Enabled = !graph.Locked };
            pane.Controls.Add(respond);
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            pane.Controls.Add(buttons);
            var apply = ButtonOf("設定を適用"); apply.Enabled = !busy; applyButton = apply;
            buttons.Controls.Add(apply);
            AddNodeExport(buttons, node);
            apply.Click += (s,e) => Try(() => {
                var name = nameBox.Text.Trim();
                if (String.IsNullOrWhiteSpace(name) || name.Any(Char.IsControl)) throw new ArgumentException("ノード名を入力してください。");
                if (port.Value != 0 && graph.Model.Nodes.Any(n => n != node && n.Kind != "External" && n.Port == port.Value))
                    throw new ArgumentException("このポートは別のノードで指定されています。");
                Format.CheckTransmission((int)interval.Value, data.Text);
                if (session != null)
                {
                    var peer = session.Peers[node.Id];
                    if (pendingCommand > peer.Applied || !peer.Alive) throw new InvalidOperationException("ノードの状態を確認してから適用してください。");
                    pendingCommand = peer.Set(new Node { Interval = (int)interval.Value, Data = data.Text }, peer.Paused);
                    UpdateNodeStatus();
                }
                node.Name = name; node.Port = (int)port.Value; node.Interval = (int)interval.Value; node.Data = data.Text; node.ReplyOnReceive = respond.Checked;
                graph.Invalidate(); ShowStatus(node.Name + (session == null ? " の設定を適用しました。" : " に設定を送信しました。"), false);
            });
            if (session != null)
            {
                var peer = session.Peers[node.Id];
                pauseButton = ButtonOf(peer.Paused ? "送信再開" : "送信停止");
                buttons.Controls.Add(pauseButton);
                pauseButton.Click += (s,e) => Try(() => {
                    pendingCommand = peer.Set(node, !peer.Paused);
                    UpdateNodeStatus();
                });
                peerStatus = LabelOf("", 9); peerStatus.ForeColor = Graph.Mint;
                peerStatus.MaximumSize = new Size(270, 0); pane.Controls.Add(peerStatus);
                UpdateNodeStatus();
            }
            else if (!graph.Locked)
            {
                var remove = ButtonOf("ノードを削除");
                remove.Click += (s,e) => {
                    graph.Model.Links.RemoveAll(l => l.From == node.Id || l.To == node.Id);
                    graph.Model.Nodes.Remove(node);
                    graph.Select(null, null);
                };
                buttons.Controls.Add(remove);
            }
        }

        private void AddEndpointDetails(FlowLayoutPanel pane, Link link)
        {
            var from = graph.Model.Nodes.Find(n => n.Id == link.From);
            var to = graph.Model.Nodes.Find(n => n.Id == link.To);
            Peer p;
            int port = session != null && session.Peers.TryGetValue(to.Id, out p)
                ? (link.Protocol == "TCP" ? p.TcpPort : p.UdpPort) : to.Port;
            var endpoint = LabelOf(port == 0 ? "接続先：起動時に決定" : "接続先：127.0.0.1:" + port, 10);
            pane.Controls.Add(endpoint);
            if (port > 0)
            {
                var copy = ButtonOf("接続先をコピー");
                copy.Click += (s,e) => Try(() => Clipboard.SetText("127.0.0.1:" + port));
                pane.Controls.Add(copy);
            }
            if (from.Kind == "External")
            {
                var message = LabelOf("試験対象アプリ側でこの接続先を設定してください。この線は設定図で、通信の実測ではありません。", 10);
                message.MaximumSize = new Size(260, 0); pane.Controls.Add(message);
            }
            if (to.Kind == "SNMP" && from.Kind == "Traffic") pane.Controls.Add(LabelOf("定期照会：GET sysName.0", 10));
            if (to.Kind == "NTP" && from.Kind == "Traffic") pane.Controls.Add(LabelOf("定期照会：NTPv4", 10));
        }

        private void SetupSpecial(FlowLayoutPanel pane, Node node)
        {
            bool external = node.Kind == "External";
            bool snmp = node.Kind == "SNMP";
            bool scripted = Format.Scripted(node.Kind);
            pane.Controls.Add(LabelOf(external ? "実アプリ" : snmp ? "SNMPエージェント" : node.Kind == "Relay" ? "中継（通信書換）" : scripted ? "対向模擬（形式・応答）" : "NTP時刻サーバー", 14));
            var name = TextBoxOf(node.Name); name.MaxLength = 32; name.ReadOnly = graph.Locked;
            pane.Controls.Add(LabelOf("表示名", 10)); pane.Controls.Add(name);
            var port = new NumericUpDown { Width = 155, Maximum = 65535, Value = node.Port, Enabled = !graph.Locked,
                AccessibleName = "待ち受けポート" };
            pane.Controls.Add(LabelOf(external ? "実アプリ側の受信ポート（送信専用は0）" : scripted ? "TCP / UDP 待ち受け（0 = 自動）" : "UDP待ち受け（0 = 自動）", 10));
            pane.Controls.Add(port);
            var app = TextBoxOf(node.Executable ?? "");
            var args = TextBoxOf(node.Arguments ?? "");
            var token = TextBoxOf(node.Community ?? "public");
            var sysName = TextBoxOf(node.Data ?? "");
            var offset = new NumericUpDown { Width = 155, Minimum = -86400, Maximum = 86400, Value = node.TimeOffset,
                Enabled = !graph.Locked, AccessibleName = "時刻差（秒）" };
            if (external)
            {
                var note = LabelOf("EXE指定は任意。実アプリの起動と終了は模擬ノードとは別です。接続先は線を選んで確認できます。", 10);
                note.MaximumSize = new Size(260, 0);
                pane.Controls.Add(note);
                pane.Controls.Add(LabelOf("試験対象EXE", 10)); pane.Controls.Add(app);
                var select = ButtonOf("EXEを選ぶ…");
                select.Enabled = !graph.Locked;
                select.Click += (s,e) => {
                    using (var box = new OpenFileDialog { Filter = "Windows実行ファイル (*.exe)|*.exe", CheckFileExists = true })
                        if (box.ShowDialog(this) == DialogResult.OK) app.Text = box.FileName;
                };
                pane.Controls.Add(select);
                pane.Controls.Add(LabelOf("起動引数（任意）", 10)); pane.Controls.Add(args);
                app.ReadOnly = args.ReadOnly = graph.Locked;
                app.MaxLength = 1024; args.MaxLength = 2048;
            }
            else if (snmp)
            {
                pane.Controls.Add(LabelOf("テスト用コミュニティ", 10)); pane.Controls.Add(token);
                pane.Controls.Add(LabelOf("sysName.0（半角）", 10)); pane.Controls.Add(sysName);
                token.MaxLength = 32; token.ReadOnly = graph.Locked; sysName.MaxLength = 64;
                sysName.ReadOnly = busy || node.SnmpOids != null;
                pane.Controls.Add(LabelOf("v2c / GET・GETNEXT / 読み取り専用", 9));
                var oids = ButtonOf(node.SnmpOids == null ? "応答OID…（標準4項目）" : "応答OID…（" + node.SnmpOids.Count + "件）");
                oids.Enabled = !graph.Locked;
                oids.Click += (_, _) => Try(() => {
                    using var dialog = new OidEditor(node.SnmpOids);
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    node.SnmpOids = dialog.Result;
                    sysName.ReadOnly = node.SnmpOids != null;
                    oids.Text = node.SnmpOids == null ? "応答OID…（標準4項目）" : "応答OID…（" + node.SnmpOids.Count + "件）";
                    ShowStatus("SNMPの応答OIDを更新しました。", false);
                });
                pane.Controls.Add(oids);
            }
            else if (scripted)
            {
                var note = LabelOf(node.Kind == "Relay" ?
                    "実アプリの接続先にこのノードを指定します。中継先は図で接続します。" :
                    "受信メッセージに応じて設定した応答を返します。", 10);
                note.MaximumSize = new Size(254, 0);
                pane.Controls.Add(note);
                var edit = ButtonOf(graph.Locked ? "形式・シーケンスを表示…" : "形式・シーケンスを編集…");
                edit.Click += (_, _) => Try(() => {
                    using var dialog = new ScenarioEditor(node.Scenario, node.Kind == "Relay", graph.Locked, registrationDirectory, openDefinitions);
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    node.Scenario = dialog.Result;
                    ShowStatus("形式とシーケンスを登録しました。", false);
                });
                pane.Controls.Add(edit);
            }
            else
            {
                pane.Controls.Add(LabelOf("PC時刻との差（秒）", 10)); pane.Controls.Add(offset);
                pane.Controls.Add(LabelOf("NTPv3/v4 / Windowsの時刻は変更しません", 9));
            }
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            pane.Controls.Add(buttons);
            var update = ButtonOf("設定を適用"); update.Enabled = !busy && (!graph.Locked || (snmp && node.SnmpOids == null));
            buttons.Controls.Add(update);
            AddNodeExport(buttons, node);
            update.Click += (s,e) => Try(() => {
                string title = name.Text.Trim();
                if (String.IsNullOrWhiteSpace(title) || title.Any(Char.IsControl)) throw new ArgumentException("表示名を入力してください。");
                if (!external && port.Value != 0 && graph.Model.Nodes.Any(n => n != node && n.Kind != "External" && n.Port == port.Value))
                    throw new ArgumentException("このポートは別のノードで指定されています。");
                var candidate = new Node { Kind = node.Kind, Data = snmp ? sysName.Text : node.Data, Community = token.Text,
                    TimeOffset = (int)offset.Value, Executable = app.Text.Trim(), Arguments = args.Text, Interval = node.Interval, Scenario = node.Scenario };
                Format.CheckNode(candidate);
                if (snmp && session != null)
                {
                    var peer = session.Peers[node.Id];
                    if (!peer.Alive || pendingCommand > peer.Applied) throw new InvalidOperationException("ノードの状態を確認してください。");
                    pendingCommand = peer.Set(candidate, peer.Paused);
                }
                node.Name = title; node.Port = (int)port.Value;
                if (external) { node.Executable = candidate.Executable; node.Arguments = candidate.Arguments; }
                if (snmp) { node.Data = candidate.Data; node.Community = candidate.Community; }
                if (!external && !snmp && !scripted) node.TimeOffset = candidate.TimeOffset;
                graph.Invalidate(); ShowStatus("ノード設定を更新しました。", false);
            });
            if (external)
            {
                var launch = ButtonOf("このEXEを起動…"); launch.Enabled = !busy;
                buttons.Controls.Add(launch);
                launch.Click += (s,e) => Try(() => {
                    string path = app.Text.Trim();
                    if (path.Length < 4 || !Char.IsLetter(path[0]) || path[1] != ':' ||
                        (path[2] != '\\' && path[2] != '/') ||
                        !String.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                        throw new ArgumentException("このPC上の既存のEXEを選択してください。");
                    var result = MessageBox.Show(this, "次の試験対象EXEを起動しますか？\n\n" + path, Text,
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                    if (result != DialogResult.OK) return;
                    using (Process.Start(new ProcessStartInfo(path, args.Text) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path) })) { }
                    ShowStatus("実アプリに起動を要求しました。終了は実アプリ側で行ってください。", false);
                });
            }
            else if (session != null)
            {
                var peer = session.Peers[node.Id];
                var toggle = ButtonOf("応答停止"); pauseButton = toggle;
                // The same acknowledgement handling is used by active mock senders.
                applyButton = snmp && node.SnmpOids == null ? update : null;
                buttons.Controls.Add(toggle);
                toggle.Click += (s,e) => Try(() => { pendingCommand = peer.Set(node, !peer.Paused); UpdateNodeStatus(); });
                peerStatus = LabelOf("", 9); peerStatus.ForeColor = Graph.Mint;
                peerStatus.MaximumSize = new Size(270, 0); pane.Controls.Add(peerStatus);
                UpdateNodeStatus();
            }
            if (!graph.Locked)
            {
                var remove = ButtonOf("ノードを削除");
                remove.Click += (s,e) => {
                    graph.Model.Links.RemoveAll(l => l.From == node.Id || l.To == node.Id); graph.Model.Nodes.Remove(node);
                    graph.Select(null, null);
                };
                buttons.Controls.Add(remove);
            }
            pane.Disposed += (s,e) => {
                if (!external) { app.Dispose(); args.Dispose(); }
                if (!snmp) { token.Dispose(); sysName.Dispose(); }
                if (external || snmp || scripted) offset.Dispose();
            };
        }

        private static TextBox TextBoxOf(string text)
        {
            return new TextBox { Text = text, Width = 258, BackColor = Color.FromArgb(17, 25, 38), ForeColor = Graph.Ink,
                BorderStyle = BorderStyle.FixedSingle };
        }

        private void UpdateNodeStatus()
        {
            if (session == null || graph.CurrentNode == null || peerStatus == null || pauseButton == null) return;
            var p = session.Peers[graph.CurrentNode.Id];
            bool svc = Format.Service(graph.CurrentNode.Kind);
            bool response = svc || Format.Scripted(graph.CurrentNode.Kind);
            peerStatus.Text = (p.Alive ? (p.Paused ? (response ? "応答停止中" : "送信停止中 / 受信中") : "稼働中") : "プロセス終了") + Environment.NewLine +
                (svc ? "127.0.0.1:" + p.UdpPort : String.Format("TCP :{0}    UDP :{1}", p.TcpPort, p.UdpPort)) + Environment.NewLine +
                String.Format("送信 {0:N0}    受信 {1:N0}", Interlocked.Read(ref p.Sent), Interlocked.Read(ref p.Received));
            pauseButton.Text = response ? (p.Paused ? "応答再開" : "応答停止") : (p.Paused ? "送信再開" : "送信停止");
            bool pending = pendingCommand > p.Applied;
            if (pending && p.Alive) peerStatus.Text += "　反映待ち…";
            pauseButton.Enabled = p.Alive && !busy && !pending;
            if (applyButton != null) applyButton.Enabled = pauseButton.Enabled;
        }

        private void RefreshSession()
        {
            if (session == null || busy) return;
            history.BeginUpdate();
            try
            {
                TrafficEvent item;
                int budget = 240;
                while (budget-- > 0 && session.Read(out item))
                {
                    var n = graph.Model.Nodes.Find(x => x.Id == item.Id);
                    string data = item.Detail.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
                    data = new string(data.Select(ch => Char.IsControl(ch) ? '�' : ch).ToArray());
                    if (data.Length > 300) data = data.Substring(0, 300) + "…";
                    var row = new ListViewItem(new[] { item.Time.ToString("HH:mm:ss.fff"), n.Name, item.Kind + " " + item.Protocol,
                        item.Port == 0 ? "" : Format.Num(item.Port), data });
                    row.ForeColor = item.Kind == "ERROR" || item.Kind == "WARN" ? Graph.Udp :
                        item.Kind == "RX" ? Graph.Mint : Graph.Ink;
                    history.Items.Insert(0, row);
                }
                while (history.Items.Count > 350) history.Items.RemoveAt(history.Items.Count - 1);
            }
            finally { history.EndUpdate(); }
            if (session.Dropped > 0) runningBadge.Text = "●  稼働中  /  表示省略 " + session.Dropped;
            UpdateNodeStatus();
            graph.Invalidate();
        }
    }
}
