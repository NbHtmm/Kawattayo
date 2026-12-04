using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace TrafficLab
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string workerPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TrafficNode.exe");
            if (args.Length == 2 && args[0] == "--self-test")
            {
                try {
                    var results = Test(workerPath);
                    ScenarioTests.Run(workerPath);
                    ProtocolDocumentTests.Run();
                    ProtocolNameTests.Run();
                    TranslationFlowTests.Run();
                    StructureTests.Run(workerPath).GetAwaiter().GetResult();
                    File.WriteAllText(args[1], results + Environment.NewLine +
                        "PASS: Message codec, scenario persistence, direct responder, TCP/UDP relay and field rewriting, wide bit fields and reused nested structures through UDP/TCP. Protocol JSON round trip, branch vectors and rejection cases.", Format.Utf8);
                    return 0;
                }
                catch (Exception ex) { File.WriteAllText(args[1], ex.ToString(), Format.Utf8); return 1; }
            }
            if (args.Length == 2 && args[0] is "--export-codec-sample" or "--export-portable-codec-sample")
            {
                try
                {
                    var definitions = StructureTests.Example().Formats.Concat(StructureTests.BitExample().Formats)
                        .Concat(ProtocolScenario.Example(false).Formats).Append(ScenarioTests.WideFormat()).ToList();
                    definitions.Add(new MessageFormat { Name = "日本語 \"frame\"", Fields = [
                        new MessageField { Name = "キー\\1", Bits = 8 }
                    ] });
                    definitions.Add(new MessageFormat { Name = "le-test", Fields = [
                        new MessageField { Name = "number", Bits = 16, LittleEndian = true },
                        new MessageField { Name = "data", Kind = "Hex", Bytes = 2 }
                    ] });
                    definitions.AddRange(ProtocolNameTests.Sample());
                    if (args[0] == "--export-portable-codec-sample")
                        File.WriteAllBytes(args[1], PortableCodecGenerator.Generate(definitions));
                    else File.WriteAllText(args[1], CodecSourceGenerator.Generate(definitions), Format.Utf8);
                    return 0;
                }
                catch (Exception e) { File.WriteAllText(args[1] + ".error.txt", e.ToString(), Format.Utf8); return 1; }
            }
            if (args.Length == 2 && args[0] == "--test-translation-flow")
            {
                try { TranslationFlowTests.RunWindows(args[1]); return 0; }
                catch (Exception e) { File.WriteAllText(args[1], e.ToString(), Format.Utf8); return 1; }
            }
            if (args.Length == 2 && args[0] == "--test-local-translation")
            {
                try { ProtocolNameTests.RunLocal(args[1]); return 0; }
                catch (Exception e) { File.WriteAllText(args[1], e.ToString(), Format.Utf8); return 1; }
            }
            if (args.Length > 0 && args[0] == "--generate-codec")
                return ProtocolFiles.GenerateFromCommandLine(args);
            ApplicationConfiguration.Initialize();
            using (var app = new Launcher(workerPath))
            {
                if (args.Length == 4 && args[0] == "--warehouse-demo")
                    return WarehouseDemo.Run(app, args[1], args[2], args[3]);
                if (args.Length == 2 && args[0] == "--render-test")
                {
                    int result = 0;
                    app.Shown += (s,e) => app.BeginInvoke((Action)(async () => {
                        try {
                            TestGraphGesture(app);
                            using (var editor = new OidEditor([new SnmpOidEntry {
                                Oid = "1.3.6.1.2.1.1.10.0", Type = "Integer32", Value = "7" }]))
                            {
                                typeof(OidEditor).GetMethod("Apply", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(editor, null);
                                Require(editor.Result?.Single().Value == "7", "GUI OID editor preserves configured type/value");
                            }
                            using (var editor = new ScenarioEditor(ProtocolScenario.Example(true), true))
                            {
                                editor.CreateControl();
                                typeof(ScenarioEditor).GetMethod("Check", BindingFlags.NonPublic | BindingFlags.Instance)
                                    .Invoke(editor, new object[] { true });
                                Require(editor.Result?.States.Count == 2, "GUI scenario editor preserves formats and rules");
                            }
                            TestFormatDesigner();
                            ProtocolDocumentTests.RunEditor();
                            ProtocolNameTests.RunEditor();
                            ProtocolNameTests.RunTranslationReview();
                            TranslationFlowTests.RunSettingsEditor();
                            await TranslationScreenshots.Capture(app, args[1]);
                            RenderStructureEditor(app, Path.ChangeExtension(args[1], ".structures.png"));
                            TestMessageBuilder();
                            var start = (System.Threading.Tasks.Task)typeof(Launcher).GetMethod("StartSession",
                                BindingFlags.NonPublic | BindingFlags.Instance).Invoke(app, null);
                            await start;
                            var g = (Graph)typeof(Launcher).GetField("graph", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
                            Require(g.Session != null && g.Session.Peers.Count == 3, "GUI start");
                            await System.Threading.Tasks.Task.Delay(420);
                            var pause = (Button)typeof(Launcher).GetField("pauseButton", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
                            pause.PerformClick();
                            await System.Threading.Tasks.Task.Delay(420);
                            Require(g.Session.Peers[g.CurrentNode.Id].Paused, "GUI pause control");
                            pause.PerformClick();
                            await System.Threading.Tasks.Task.Delay(420);
                            Require(!g.Session.Peers[g.CurrentNode.Id].Paused, "GUI resume control");
                            var stop = (System.Threading.Tasks.Task)typeof(Launcher).GetMethod("StopSession",
                                BindingFlags.NonPublic | BindingFlags.Instance).Invoke(app, null);
                            await stop;
                            var mixed = Topology.MixedSample();
                            mixed.Nodes.Single(n => n.Kind == "SNMP").Port = 0;
                            mixed.Nodes.Single(n => n.Kind == "NTP").Port = 0;
                            typeof(Launcher).GetMethod("ChangeModel", BindingFlags.NonPublic | BindingFlags.Instance)
                                .Invoke(app, new object[] { mixed });
                            var agent = mixed.Nodes.Single(n => n.Kind == "SNMP");
                            mixed.AddLink(mixed.Nodes[1].Id, agent.Id, "UDP");
                            g.Select(agent, null);
                            await (System.Threading.Tasks.Task)typeof(Launcher).GetMethod("StartSession",
                                BindingFlags.NonPublic | BindingFlags.Instance).Invoke(app, null);
                            Require(g.Session != null && g.Session.Peers.Count == 3 &&
                                g.Session.Peers[agent.Id].UdpPort > 0, "GUI mixed topology start");
                            await System.Threading.Tasks.Task.Delay(500);
                            var serviceToggle = (Button)typeof(Launcher).GetField("pauseButton",
                                BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
                            Require(serviceToggle.Text == "応答停止", "GUI SNMP controls");
                            serviceToggle.PerformClick();
                            await System.Threading.Tasks.Task.Delay(300);
                            Require(g.Session.Peers[agent.Id].Paused && serviceToggle.Text == "応答再開", "GUI SNMP pause");
                            serviceToggle.PerformClick();
                            await System.Threading.Tasks.Task.Delay(350);
                            Require(!g.Session.Peers[agent.Id].Paused, "GUI SNMP resume");
                            g.Select(null, mixed.Links.First(l => l.From == mixed.Nodes[0].Id && l.Protocol == "SNMP"));
                            using (var image = new Bitmap(app.Width, app.Height))
                            {
                                app.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height));
                                image.Save(args[1], ImageFormat.Png);
                            }
                        } catch (Exception ex) {
                            File.WriteAllText(args[1] + ".error.txt", ex.ToString(), Format.Utf8);
                            result = 1;
                        } finally { app.Close(); }
                    }));
                    Application.Run(app);
                    return result;
                }
                Application.Run(app);
                return 0;
            }
        }

        private static void TestFormatDesigner()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var model = ProtocolScenario.Example(false);
            using var designer = new FormatDesigner(false);
            using var window = new Form { Width = 1060, Height = 590 };
            window.Controls.Add(designer);
            window.CreateControl();
            designer.LoadFormats(model.Formats);
            var type = typeof(FormatDesigner);
            var fields = (DataGridView)type.GetField("fields", flags).GetValue(designer);
            var preview = (FormatPreviewPanel)type.GetField("preview", flags).GetValue(designer);
            var hex = (RichTextBox)typeof(FormatPreviewPanel).GetField("hex", flags).GetValue(preview);
            var bits = (Label[])typeof(FormatPreviewPanel).GetField("bits", flags).GetValue(preview);
            Require(designer.SelectedName == "request" && (string)fields.Rows[1].Cells[7].Value == "0:3" &&
                !fields.Rows[0].Cells[1].ReadOnly && fields.Rows[2].Cells[8].ReadOnly &&
                bits[2].Text.EndsWith("type") && bits[3].Text.EndsWith("flags"), "inline editor and bit ownership");
            fields.Rows[0].Cells[8].Value = "1";
            fields.Rows[1].Cells[8].Value = "1";
            fields.Rows[3].Cells[8].Value = "é";
            Require(hex.Text == "0000  21 02 C3 A9", "inline preview uses UTF-8 byte count, not character count");
            preview.ChooseBit(3);
            Require(fields.CurrentRow == fields.Rows[1], "bit selects owning field");
            preview.ChooseByte(9);
            Require(fields.CurrentRow == fields.Rows[2] && preview.SelectedByte == 1, "hex selects length field");
            fields.CurrentCell = fields.Rows[0].Cells[1];
            type.GetMethod("ShiftField", flags).Invoke(designer, new object[] { 1 });
            Require(designer.Snapshot()[0].Fields[0].Name == "flags" && model.Formats[0].Fields[0].Name == "type" &&
                (string)fields.Rows[1].Cells[7].Value == "0:5", "field reorder preserves original and updates positions");

            var extension = designer.Snapshot();
            extension[0].Fields.Add(new MessageField { Name = "tail", Kind = "UInt", Bits = 8 });
            designer.LoadFormats(extension);
            fields.Rows[3].Cells[8].Value = "012345678901234";
            Require((string)fields.Rows[4].Cells[7].Value == "17:0", "actual offset after variable data");
            preview.ChooseByte(hex.GetFirstCharIndexFromLine(1) + 9);
            Require(fields.CurrentRow == fields.Rows[4] && preview.SelectedByte == 17, "hex mapping after line break");
            fields.Rows[1].Cells[8].Value = "99";
            Require(hex.TextLength == 0 && designer.Snapshot()[0].Fields[1].Bits == 3,
                "invalid sample clears stale bytes without changing the schema");
            designer.LoadFormats([ScenarioTests.WideFormat()]);
            fields.Rows[0].Cells[8].Value = "0x3FEDCBA987654";
            fields.Rows[1].Cells[8].Value = ScenarioTests.WideId;
            fields.Rows[2].Cells[8].Value = "341";
            fields.CurrentCell = fields.Rows[1].Cells[1];
            Require((string)fields.Rows[1].Cells[7].Value == "6:2" && (string)fields.Rows[2].Cells[7].Value == "18:6" &&
                preview.SelectedByte == 6 && hex.Text.StartsWith("0000  FF B7 2E A6"), "wide field GUI offset and bytes");
            preview.ChooseByte(hex.GetFirstCharIndexFromLine(1) + 9);
            Require(preview.SelectedByte == 17 && fields.CurrentRow == fields.Rows[1], "inspect a later byte of the same wide field");
            preview.ChooseByte(hex.GetFirstCharIndexFromLine(1) + 12);
            preview.ChooseBit(7);
            Require(preview.SelectedByte == 18 && fields.CurrentRow == fields.Rows[2], "shared boundary byte has owners on both fields");
        }

        private static void RenderStructureEditor(Form owner, string path)
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var scenario = StructureTests.Example();
            using var editor = new ScenarioEditor(scenario, false);
            editor.ClientSize = new Size(1060, 735);
            editor.Show(owner);
            editor.Refresh();
            var designer = (FormatDesigner)typeof(ScenarioEditor).GetField("designer", flags).GetValue(editor);
            var grid = (DataGridView)typeof(FormatDesigner).GetField("fields", flags).GetValue(designer);
            var preview = (FormatPreviewPanel)typeof(FormatDesigner).GetField("preview", flags).GetValue(designer);
            var tree = (TreeView)typeof(FormatPreviewPanel).GetField("tree", flags).GetValue(preview);
            grid.CurrentCell = grid.Rows[0].Cells[1];
            Require(tree.Nodes["origin"].Nodes["time"].Nodes["hour"].Tag is int &&
                tree.Nodes["destination"].Nodes["position"].Nodes["latitude"].Tag is int &&
                (string)grid.Rows[1].Cells[7].Value == "7:0", "shared definitions and nested tree shown in editor");
            preview.ChooseByte(24); // byte 6 belongs to the origin group
            Require(preview.SelectedByte == 6 && grid.CurrentRow == grid.Rows[0], "nested byte selects its parent row");
            grid.CurrentCell = grid.Rows[1].Cells[1];
            grid.CurrentCell = grid.Rows[0].Cells[1];
            tree.Nodes["origin"].Nodes["time"].Expand();
            tree.TopNode = tree.Nodes["origin"];
            using (var screenshot = new Bitmap(editor.Width, editor.Height))
            {
                editor.DrawToBitmap(screenshot, new Rectangle(0, 0, screenshot.Width, screenshot.Height));
                screenshot.Save(path, ImageFormat.Png);
            }

            var expanded = new FormatSchema(scenario.Formats).Expand(scenario.Formats[0]).Format;
            using var builder = new MessageBuilder([expanded], BuilderMode.Reply, "report", StructureTests.ExampleValues());
            Require(builder.PreviewBytes.SequenceEqual(Convert.FromHexString("0D7A34D0090C0F0DAC35160A141E")),
                "message builder accepts values for both instances");
            var rules = (DataGridView)typeof(ScenarioEditor).GetField("rules", flags).GetValue(editor);
            var hour = grid.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells[0].Value, "clock") && Equals(r.Cells[1].Value, "hour"));
            hour.Cells[1].Value = "hours";
            typeof(FormatDesigner).GetMethod("PropagateFieldRename", flags).Invoke(designer, [hour, "hour"]);
            Require(Convert.ToString(rules.Rows[0].Cells[3].Value).Contains("origin.time.hours") &&
                Convert.ToString(rules.Rows[0].Cells[5].Value).Contains("destination.time.hours"),
                "renamed common field updates existing rules for both instances");
            typeof(ScenarioEditor).GetMethod("Check", flags).Invoke(editor, [true]);
            Require(editor.Result?.Formats.Count == 4 && editor.Result.Compile(false).Initial.Name == "start",
                "GUI validates and registers structure definitions");

            var bitScenario = StructureTests.BitExample();
            using var bitEditor = new ScenarioEditor(bitScenario, false);
            bitEditor.Show(owner);
            bitEditor.Refresh();
            var bitDesigner = (FormatDesigner)typeof(ScenarioEditor).GetField("designer", flags).GetValue(bitEditor);
            var bitGrid = (DataGridView)typeof(FormatDesigner).GetField("fields", flags).GetValue(bitDesigner);
            var bitPreview = (FormatPreviewPanel)typeof(FormatDesigner).GetField("preview", flags).GetValue(bitDesigner);
            var bitHex = (RichTextBox)typeof(FormatPreviewPanel).GetField("hex", flags).GetValue(bitPreview);
            Require((string)bitGrid.Rows[1].Cells[7].Value == "0:2" && (string)bitGrid.Rows[2].Cells[7].Value == "0:5",
                "sub-byte structures start at their actual offsets");
            bitGrid.CurrentCell = bitGrid.Rows[4].Cells[1];
            bitGrid.Rows[4].Cells[8].Value = "1";
            bitGrid.Rows[5].Cells[8].Value = "1";
            Require(bitHex.Text == "0000  A0" && (string)bitGrid.Rows[5].Cells[7].Value == "0:1",
                "standalone sub-byte preview shows the correct layout");
            using (var screenshot = new Bitmap(bitEditor.Width, bitEditor.Height))
            {
                bitEditor.DrawToBitmap(screenshot, new Rectangle(0, 0, screenshot.Width, screenshot.Height));
                screenshot.Save(Path.ChangeExtension(path, ".bits.png"), ImageFormat.Png);
            }

            var topology = new Topology();
            var reportNode = topology.NewNode("Scenario");
            reportNode.Name = "座標・時刻の共通型";
            reportNode.Scenario = scenario;
            var bitNode = topology.NewNode("Scenario");
            bitNode.Name = "3ビット型の再利用";
            bitNode.Scenario = bitScenario;
            topology.Save(Path.Combine(Path.GetDirectoryName(path) ?? "", "TrafficLab-StructureExample.json"));
        }

        private static void TestMessageBuilder()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var formats = ProtocolScenario.Example(false).Formats;
            var type = typeof(MessageBuilder);
            using (var dialog = new MessageBuilder(formats, BuilderMode.Compose, "request"))
            {
                var grid = (DataGridView)type.GetField("grid", flags).GetValue(dialog);
                grid.Rows[0].Cells[4].Value = "1";
                grid.Rows[1].Cells[4].Value = "1";
                grid.Rows[3].Cells[4].Value = "OK";
                Require(dialog.PreviewBytes.SequenceEqual(new byte[] { 0x21, 2, 0x4F, 0x4B }) &&
                    (string)grid.Rows[2].Cells[4].Value == "2" && (string)grid.Rows[1].Cells[3].Value == "0:3",
                    "GUI encode and offsets");
                grid.Rows[0].Cells[4].Value = "8";
                Require(dialog.PreviewBytes == null, "GUI rejects out-of-range bit values");
                var hex = (TextBox)type.GetField("hex", flags).GetValue(dialog);
                hex.Text = "60 00";
                type.GetMethod("Decode", flags).Invoke(dialog, null);
                Require((string)grid.Rows[0].Cells[4].Value == "3" && dialog.PreviewBytes.SequenceEqual(new byte[] {0x60, 0}),
                    "GUI paste and decode");
            }
            using (var dialog = new MessageBuilder(formats, BuilderMode.Rewrite, "request"))
            {
                var grid = (DataGridView)type.GetField("grid", flags).GetValue(dialog);
                grid.Rows[3].Cells[4].Value = "改";
                type.GetMethod("Commit", flags).Invoke(dialog, null);
                Require(dialog.Result.Count == 1 && dialog.Result["body"] == "改" &&
                    grid.Rows[2].Cells[4].ReadOnly, "GUI partial field editor and automatic length");
            }
        }

        private static void TestGraphGesture(Launcher app)
        {
            var g = (Graph)typeof(Launcher).GetField("graph", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
            var a = g.Model.Nodes[0]; var c = g.Model.Nodes[2];
            InvokeMouse(g, "OnMouseDown", a.X + 138, a.Y + 28);
            InvokeMouse(g, "OnMouseMove", c.X + 30, c.Y + 18);
            InvokeMouse(g, "OnMouseUp", c.X + 30, c.Y + 18);
            Require(g.Model.Links.Any(x => x.From == a.Id && x.To == c.Id && x.Protocol == "TCP"), "GUI pin drag");
            g.Model.Links.Remove(g.CurrentLink);
            int originalX = a.X;
            InvokeMouse(g, "OnMouseDown", a.X + 18, a.Y + 18);
            InvokeMouse(g, "OnMouseMove", a.X + 38, a.Y + 18);
            InvokeMouse(g, "OnMouseUp", a.X + 18, a.Y + 18);
            Require(a.X == originalX + 20, "GUI node drag");
            g.Select(a, null);
        }

        private static void InvokeMouse(Graph graph, string method, int x, int y)
        {
            typeof(Graph).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(graph, new object[] { new MouseEventArgs(MouseButtons.Left, 1, x, y, 0) });
        }

        private static void Require(bool value, string name) { if (!value) throw new InvalidOperationException("FAIL: " + name); }

        private static bool Wait(Func<bool> check, int ms = 5000)
        {
            var timer = Stopwatch.StartNew();
            do { if (check()) return true; Thread.Sleep(20); } while (timer.ElapsedMilliseconds < ms);
            return check();
        }

        private static string Test(string workerPath)
        {
            var t = Topology.Sample();
            var a = t.Nodes[0]; var b = t.Nodes[1]; var c = t.Nodes[2];
            a.Interval = b.Interval = 120;
            using (var session = new Session(workerPath))
            {
                session.Start(t).GetAwaiter().GetResult();
                var p = session.Peers[a.Id]; var q = session.Peers[b.Id]; var r = session.Peers[c.Id];
                Require(session.Peers.Values.Select(x => x.Process.Id).Distinct().Count() == 3, "distinct PIDs");
                string saved = Path.Combine(Path.GetTempPath(), "trafficlab-" + Guid.NewGuid().ToString("N") + ".json");
                try {
                    t.Save(saved); t.Save(saved);
                    Require(Topology.Load(saved).Links.Count == 4, "save/load and replace");
                } finally { File.Delete(saved); }
                foreach (var peer in session.Peers.Values)
                    Require(peer.Path == Path.GetFullPath(workerPath), "original companion executable");
                var items = new List<TrafficEvent>();
                Action drain = () => { TrafficEvent item; while (session.Read(out item)) items.Add(item); };
                Func<int, string, string, bool> seen = (id, protocol, detail) => {
                    drain();
                    return items.Any(x => x.Id == id && x.Kind == "RX" && x.Protocol == protocol && x.Detail == detail);
                };
                Require(Wait(() => seen(b.Id, "TCP", a.Data) && seen(c.Id, "UDP", a.Data) &&
                    seen(a.Id, "UDP", b.Data) && seen(c.Id, "TCP", b.Data)), "TCP/UDP transfer in all four directions");
                p.Set(a, true);
                Require(Wait(() => p.Paused), "pause acknowledgement");
                Thread.Sleep(180); // Allow traffic already in flight to settle.
                long beforeSend = Interlocked.Read(ref p.Sent), beforeReceive = Interlocked.Read(ref p.Received);
                Thread.Sleep(650);
                Require(beforeSend == Interlocked.Read(ref p.Sent), "pause stopped outgoing traffic");
                Require(Interlocked.Read(ref p.Received) > beforeReceive, "paused node still receives");
                a.Data = "変更済み\r\n日本語データ";
                a.Interval = 200;
                p.Set(a, true);
                Thread.Sleep(230);
                Require(beforeSend == Interlocked.Read(ref p.Sent), "live edit did not resume paused sender");
                p.Set(a, false);
                Require(Wait(() => !p.Paused && seen(b.Id, "TCP", a.Data) && seen(c.Id, "UDP", a.Data)), "resume and live Unicode data");
                Require(session.Peers.Values.All(x => x.Alive), "same processes still running");
                var processes = session.Peers.Values.Select(x => Process.GetProcessById(x.Process.Id)).ToArray();
                try {
                    session.Dispose();
                    Require(processes.All(x => x.WaitForExit(1500)), "all workers stopped on pipe EOF");
                    Require(File.Exists(workerPath), "companion preserved after stop");
                } finally { foreach (var process in processes) process.Dispose(); }
            }
            var occupied = new TcpListener(IPAddress.Loopback, 0);
            occupied.ExclusiveAddressUse = true; occupied.Start();
            try
            {
                a.Port = ((IPEndPoint)occupied.LocalEndpoint).Port;
                using (var conflict = new Session(workerPath))
                {
                    bool failed = false;
                    try { conflict.Start(t).GetAwaiter().GetResult(); }
                    catch (IOException) { failed = true; }
                    Require(failed, "occupied port is reported");
                }
            } finally { occupied.Stop(); }
            MixedTests.Run(workerPath);
            return "PASS: external TCP/UDP request/reply, SharpSnmpLib SNMP v2c GET/GETNEXT, configured/numeric OID views and reject cases, NTP v3/v4 simulated offset, internal service probes.\r\nPASS: one companion EXE and three distinct PIDs, topology save/load, four live TCP/UDP routes, pause with receive continuing, live Unicode settings, resume, pipe EOF cleanup, port conflict.";
        }
    }
}
