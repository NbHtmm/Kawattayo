using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TrafficLab
{
    internal sealed class TrafficEvent
    {
        public int Id;
        public DateTime Time;
        public string Kind, Protocol, Detail;
        public int Port;
    }

    internal sealed class Peer : IDisposable
    {
        public readonly int Id;
        public readonly string Filename;
        public readonly string Path;
        public readonly Process Process;
        public int TcpPort, UdpPort;
        public volatile bool Paused; public volatile int Applied; private int sequence;
        public long Sent, Received;
        public readonly TaskCompletionSource<bool> Ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Action<TrafficEvent> emit;
        private readonly object pipe = new object();
        private bool started;
        private readonly bool scripted;

        public Peer(int id, string path, int port, string kind, bool rawTcp, Action<TrafficEvent> emit)
        {
            scripted = Format.Scripted(kind);
            Id = id; Path = path; Filename = System.IO.Path.GetFileName(path); this.emit = emit;
            Process = new Process { StartInfo = new ProcessStartInfo(path, Format.Num(port) + " " + kind + " " + (rawTcp ? "raw" : "framed")) {
                WorkingDirectory = System.IO.Path.GetDirectoryName(path), UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = Format.Utf8,
                StandardOutputEncoding = Format.Utf8, StandardErrorEncoding = Format.Utf8
            }, EnableRaisingEvents = true };
            Process.OutputDataReceived += (s, e) => {
                if (e.Data != null) Read(e.Data);
                else Ready.TrySetException(new IOException(Filename + " が起動処理を完了しませんでした。"));
            };
            Process.ErrorDataReceived += (s, e) => {
                if (String.IsNullOrEmpty(e.Data)) return;
                string message;
                try { message = Format.Decode(e.Data); } catch (FormatException) { message = e.Data; }
                Log("ERROR", "", 0, message);
                Ready.TrySetException(new IOException(Filename + ": " + message));
            };
        }

        public void Start()
        {
            if (!Process.Start()) throw new IOException(Filename + " を起動できません。");
            started = true;
            Process.BeginErrorReadLine();
            Process.BeginOutputReadLine();
        }

        public bool Alive { get { return started && !Process.HasExited; } }
        public void Command(string command)
        {
            lock (pipe) { Process.StandardInput.WriteLine(command); Process.StandardInput.Flush(); }
        }

        public int Set(Node node, bool paused)
        {
            Format.CheckNode(node);
            int id = Interlocked.Increment(ref sequence);
            Command("SET " + Format.Num(node.Interval) + " " + (paused ? "1" : "0") + " " + Format.Encode(node.Kind == "NTP" || Format.Scripted(node.Kind) ? "-" : node.Data) + " " + Format.Num(id));
            return id;
        }

        private void Log(string kind, string protocol, int port, string detail)
        {
            emit(new TrafficEvent { Id = Id, Time = DateTime.Now, Kind = kind, Port = port, Protocol = protocol, Detail = detail });
        }

        private void Read(string line)
        {
            var f = line.Split(' ');
            int port;
            if (f.Length == 3 && f[0] == "READY" && Int32.TryParse(f[1], out TcpPort) && Int32.TryParse(f[2], out UdpPort))
            {
                Log("READY", "", 0, TcpPort == 0 ? String.Format("PID {0}  UDP {1}", Process.Id, UdpPort) : String.Format("PID {0}  TCP {1} / UDP {2}", Process.Id, TcpPort, UdpPort));
                Ready.TrySetResult(true);
            }
            else if (f.Length == 3 && f[0] == "STATE" && Int32.TryParse(f[2], out port))
            {
                Paused = f[1] == "1";
                Applied = port;
                Log(Paused ? "PAUSE" : "ACTIVE", "", 0, Paused ? "送信を停止（受信は継続）" : "送信設定を適用");
            }
            else if (f.Length == 4 && Int32.TryParse(f[2], out port))
            {
                try {
                    byte[] bytes = Convert.FromBase64String(f[3]);
                    string detail;
                    try { detail = Format.Utf8.GetString(bytes); }
                    catch (DecoderFallbackException) { detail = BitConverter.ToString(bytes, 0, Math.Min(60, bytes.Length)); }
                    if (scripted && f[0] is ("RX" or "TX" or "FWD" or "BACK"))
                        detail = Convert.ToHexString(bytes);
                    if (f[0] == "RX") Interlocked.Increment(ref Received);
                    if (f[0] == "TX") Interlocked.Increment(ref Sent);
                    Log(f[0], f[1], port, detail);
                } catch (FormatException) { }
            }
        }

        public void RequestStop()
        {
            if (!started) return;
            lock (pipe) {
                try { if (Alive) Process.StandardInput.Close(); } catch (IOException) { } catch (InvalidOperationException) { }
            }
        }

        public void Dispose()
        {
            try {
                if (started && !Process.WaitForExit(1000))
                {
                    if (!Process.HasExited) Process.Kill(); // This handle only refers to our own child.
                    Process.WaitForExit(1000);
                }
            } catch (InvalidOperationException) { }
            finally { Process.Dispose(); }
        }
    }

    internal sealed class Session : IDisposable
    {
        public readonly ConcurrentQueue<TrafficEvent> Events = new ConcurrentQueue<TrafficEvent>();
        public readonly Dictionary<int, Peer> Peers = new Dictionary<int, Peer>();
        public readonly string Folder;
        private readonly string template;
        private bool disposed;
        private int queued;
        public int Dropped;

        public Session(string templatePath)
        {
            template = templatePath;
            Folder = Path.Combine(Path.GetTempPath(), "KawattayoTrafficLab", Guid.NewGuid().ToString("N"));
        }

        private void Emit(TrafficEvent e)
        {
            if (Interlocked.Increment(ref queued) <= 4096) Events.Enqueue(e);
            else { Interlocked.Decrement(ref queued); Interlocked.Increment(ref Dropped); }
        }

        public bool Read(out TrafficEvent e)
        {
            if (!Events.TryDequeue(out e)) return false;
            Interlocked.Decrement(ref queued);
            return true;
        }

        public async Task Start(Topology topology, CancellationToken cancellationToken = default)
        {
            topology.Validate(true);
            var managed = topology.Nodes.Where(n => n.Kind != "External").ToArray();
            if (managed.Length == 0) throw new InvalidOperationException("先に模擬ノードを追加してください。");
            var externalIds = new HashSet<int>(topology.Nodes.Where(n => n.Kind == "External").Select(n => n.Id));
            var rawReceivers = new HashSet<int>(topology.Links.Where(l => l.Protocol == "TCP" && externalIds.Contains(l.From)).Select(l => l.To));
            rawReceivers.UnionWith(managed.Where(n => Format.Scripted(n.Kind) || (n.Kind == "Traffic" &&
                (n.ReplyOnReceive || topology.Links.Any(l => l.To == n.Id && topology.Nodes.Any(r => r.Id == l.From && r.Kind == "Relay"))))).Select(n => n.Id));
            if (!File.Exists(template)) throw new FileNotFoundException("同じフォルダーに TrafficNode.exe が必要です。");
            Directory.CreateDirectory(Folder);
            foreach (var n in managed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.Combine(Folder, String.Format("TrafficNode-{0:00}.exe", n.Id));
                File.Copy(template, path, false);
                var peer = new Peer(n.Id, path, n.Port, n.Kind, rawReceivers.Contains(n.Id), Emit);
                Peers.Add(n.Id, peer);
                peer.Start();
            }
            var ready = Task.WhenAll(Peers.Values.Select(p => p.Ready.Task));
            if (await Task.WhenAny(ready, Task.Delay(5500, cancellationToken)).ConfigureAwait(false) != ready)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var failed = Peers.Values.FirstOrDefault(p => p.Ready.Task.IsFaulted);
                if (failed != null) await failed.Ready.Task.ConfigureAwait(false);
                throw new TimeoutException("待ち受け準備のタイムアウト。ポートの競合やEXE起動制限を確認してください。");
            }
            await ready.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            // Every listener must be ready before any sender can start.
            foreach (var l in topology.Links)
            {
                Peer from;
                if (!Peers.TryGetValue(l.From, out from)) continue; // External software owns its own sockets and routing.
                var dest = topology.Nodes.Find(n => n.Id == l.To);
                Peer receiver;
                int port = Peers.TryGetValue(l.To, out receiver)
                    ? (l.Protocol == "TCP" ? receiver.TcpPort : receiver.UdpPort) : dest.Port;
                if (topology.Nodes.Find(n => n.Id == l.From).Kind == "Relay")
                {
                    from.Command("ROUTE " + l.Protocol + " " + Format.Num(port));
                    continue;
                }
                bool raw = externalIds.Contains(l.To) || rawReceivers.Contains(l.To);
                from.Command("LINK " + l.Protocol + " " + Format.Num(port) + " " + (raw ? "raw" : "framed") +
                    " " + (l.Protocol == "SNMP" ? Format.Encode(dest.Community) : "-"));
            }
            foreach (var n in managed)
            {
                if (Format.Service(n.Kind))
                    Peers[n.Id].Command("SERVICE " + Format.Encode(n.Kind == "SNMP" ? n.Community : "public") + " " + Format.Num(n.TimeOffset));
                if (n.Kind == "Traffic" && n.ReplyOnReceive) Peers[n.Id].Command("REPLY 1");
                if (n.Kind == "SNMP" && n.SnmpOids != null)
                    Peers[n.Id].Command("OIDS " + SnmpOidTable.Encode(n.SnmpOids));
                if (Format.Scripted(n.Kind))
                    Peers[n.Id].Command("SCENARIO " + Format.Encode(n.Scenario.ToJson()));
                if (Format.Service(n.Kind) || Format.Scripted(n.Kind)) Peers[n.Id].Set(n, false);
            }
            foreach (var n in managed.Where(n => n.Kind == "Traffic")) Peers[n.Id].Set(n, false);

            // READY only means that sockets were bound. Also wait for validation/application of each node's settings.
            var startup = Stopwatch.StartNew();
            while (Peers.Values.Any(p => p.Applied == 0))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var failed = Peers.Values.FirstOrDefault(p => !p.Alive);
                if (failed != null) throw new IOException(failed.Filename + " が初期設定を適用できませんでした。");
                if (startup.ElapsedMilliseconds > 5000) throw new TimeoutException("ノードの設定反映がタイムアウトしました。");
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var p in Peers.Values) p.RequestStop();
            foreach (var p in Peers.Values) p.Dispose();
            foreach (var peer in Peers.Values)
                try { File.Delete(peer.Path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { if (Directory.Exists(Folder)) Directory.Delete(Folder, false); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
