using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TrafficLab;

// Reproducible loopback demonstration. Screenshot targets are only the two demo-owned windows.
internal static class WarehouseDemo
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect bounds);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);

    internal static int Run(Launcher app, string root, string python, string mapPath)
    {
        int result = 0;
        app.Shown += (_, _) => app.BeginInvoke((Action)(async () =>
        {
            try { await RunAsync(app, root, python, mapPath); }
            catch (Exception ex) { File.WriteAllText(Path.Combine(root, "complex-error.txt"), ex.ToString()); result = 1; }
            finally { app.Close(); }
        }));
        Application.Run(app);
        return result;
    }

    private static async Task RunAsync(Launcher app, string root, string python, string mapPath)
    {
        var topology = new Topology();
        Node Add(string kind, string name, int x, int y)
        {
            var n = topology.NewNode(kind);
            n.Name = name; n.X = x; n.Y = y; n.Port = 0;
            return n;
        }
        var cpp = Add("External", "C++ client", 45, 88);
        var cs = Add("External", "C# client", 45, 220);
        var py = Add("External", "Python client", 45, 352);
        var direct = Add("Scenario", "直接対向 / 負荷応答", 415, 80);
        var relay = Add("Relay", "TCP / UDP 中継", 415, 264);
        var upstream = Add("Scenario", "中継先 / Warehouse", 695, 264);
        string json = File.ReadAllText(Path.Combine(root, "Warehouse-scenario.json"));
        direct.Scenario = ProtocolScenario.FromJson(json);
        upstream.Scenario = ProtocolScenario.FromJson(json);
        relay.Scenario = ProtocolScenario.FromJson(json);
        foreach (var state in relay.Scenario.States)
            foreach (var rule in state.Rules) rule.Reply.Clear();
        foreach (var port in new[] { "TCP", "UDP" })
        {
            foreach (var src in new[] { cpp, cs, py })
            {
                topology.AddLink(src.Id, direct.Id, port);
                topology.AddLink(src.Id, relay.Id, port);
            }
            topology.AddLink(relay.Id, upstream.Id, port);
        }
        string config = Path.Combine(root, "Warehouse-complex-topology.json");
        topology.Save(config);
        typeof(Launcher).GetMethod("ChangeModel", Private).Invoke(app, [Topology.Load(config)]);
        if (typeof(Launcher).GetField("graph", Private).GetValue(app) is not Graph graph) throw new InvalidOperationException("graph");
        await (Task)typeof(Launcher).GetMethod("StartSession", Private).Invoke(app, null);
        if (graph.Session == null) throw new InvalidOperationException("session missing");
        graph.Select(relay, null);
        Process map = null;
        string mapNote = "not requested";
        try
        {
            if (File.Exists(mapPath))
            {
                var anchor = graph.Session.Peers[relay.Id].Process;
                var start = new ProcessStartInfo(mapPath) { UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(mapPath) };
                int directPid = graph.Session.Peers[direct.Id].Process.Id;
                foreach (string arg in new[] { "--demo-live-map", root, anchor.Id.ToString(), directPid.ToString() })
                    start.ArgumentList.Add(arg);
                map = Process.Start(start);
                mapNote = "started";
                await Task.Delay(650);
            }
            const int cycles = 10;
            async Task<string[]> Call(string executable, string prefix, Node target, string transport)
            {
                var peer = graph.Session.Peers[target.Id];
                int port = transport == "TCP" ? peer.TcpPort : peer.UdpPort;
                var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
                if (prefix != null) info.ArgumentList.Add(prefix);
                foreach (var arg in new[] { transport, port.ToString(), cycles.ToString(), "45" }) info.ArgumentList.Add(arg);
                using var process = Process.Start(info) ?? throw new InvalidOperationException("client not started");
                var output = process.StandardOutput.ReadToEndAsync();
                var errors = process.StandardError.ReadToEndAsync();
                using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(65));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException) { if (!process.HasExited) process.Kill(); throw; }
                var lines = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (process.ExitCode != 0 || lines.Length != 30 * cycles || !lines.All(l => l.StartsWith("PASS\t")))
                    throw new InvalidOperationException($"{target.Name} {transport} {executable}: {lines.Length} / {30 * cycles} {await errors}");
                string route = target == direct ? "direct" : "relay";
                return lines.Select(line => route + "\t" + line).ToArray();
            }
            var jobs = (from target in new[] { direct, relay } from transport in new[] { "TCP", "UDP" }
                        from client in new[] { (Path.Combine(root, "client.exe"), (string)null),
                           (Path.Combine(root, "bin", "Release", "net10.0", "Demo.exe"), (string)null),
                           (python, "client.py") }
                        select Call(client.Item1, client.Item2, target, transport)).ToArray();
            for (int i = 1; i <= 2; i++)
            {
                await Task.Delay(i == 1 ? 4000 : 4700);
                graph.Select(i == 1 ? relay : direct, null);
                using var bitmap = new Bitmap(app.Width, app.Height);
                app.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                bitmap.Save(Path.Combine(root, $"lab-live-{i}.png"), ImageFormat.Png);

            }
            try { await Task.WhenAll(jobs); }
            catch
            {
                File.WriteAllLines(Path.Combine(root, "complex-client-errors.txt"),
                    jobs.Where(j => j.IsFaulted).Select(j => j.Exception?.GetBaseException().Message ?? ""));
                throw;
            }
            var lines = jobs.SelectMany(x => x.Result).ToArray();
            if (map != null)
            {
                mapNote = File.Exists(Path.Combine(root, "kawattayo-live-2.png")) ? "2 live socket snapshots captured." :
                    (map.HasExited ? $"Capture helper exited: {map.ExitCode}" : "Capture helper did not produce both images.");
            }
            File.WriteAllLines(Path.Combine(root, "complex-results.tsv"),
                new[] { "route\tresult\tclient\ttransport\tid\tcase\trequest_hex\tresponse_hex" }.Concat(lines));
            var counters = topology.Nodes.Where(n => n.Kind != "External").Select(n =>
            {
                var p = graph.Session.Peers[n.Id];
                return $"{n.Name}: pid={p.Process.Id}, tcp={p.TcpPort}, udp={p.UdpPort}, rx={p.Received}, tx={p.Sent}";
            });
            File.WriteAllLines(Path.Combine(root, "complex-summary.txt"),
                new[] { $"PASS {lines.Length} round trips; 12 simultaneous clients; 30 cases x {cycles} cycles.",
                    "Map: " + mapNote }.Concat(counters));
        }
        finally
        {
            if (map != null)
            {
                if (!map.HasExited) map.CloseMainWindow();
                map.Dispose();
            }
            await (Task)typeof(Launcher).GetMethod("StopSession", Private).Invoke(app, null);
        }
    }

    private static string CaptureMap(Process map, string path)
    {
        map.Refresh();
        if (map.HasExited) return "Map exited: " + map.ExitCode;
        IntPtr hwnd = map.MainWindowHandle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return "Map window not found";
        using var bitmap = new Bitmap(r.Right - r.Left, r.Bottom - r.Top);
        using var canvas = Graphics.FromImage(bitmap);
        IntPtr dc = canvas.GetHdc();
        bool ok;
        try { ok = PrintWindow(hwnd, dc, 2); }
        finally { canvas.ReleaseHdc(dc); }
        if (!ok) return "Map window capture failed";
        bitmap.Save(path, ImageFormat.Png);
        return "Captured actual map window";
    }
}
