using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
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
        private readonly ConcurrentDictionary<int, TaskCompletionSource<NodeControlResponse>> controlRequests = new();
        private readonly bool scripted;

        internal Peer(int id, string path, string configurationDirectory, string kind, Action<TrafficEvent> emit)
            : this(id, path, kind, emit, ["--config-dir", configurationDirectory, "--control-stdin", "--prepare"]) { }

        internal Peer(string path, string configPath, string kind, Action<TrafficEvent> emit)
            : this(1, path, kind, emit, ConfigurationArguments(configPath)) { }

        private static string[] ConfigurationArguments(string configPath)
        {
            return string.Equals(System.IO.Path.GetFileName(configPath), NodeConfiguration.FileName, StringComparison.OrdinalIgnoreCase)
                ? ["--config-dir", System.IO.Path.GetDirectoryName(configPath) ?? ".", "--control-stdin"]
                : ["--config", configPath, "--control-stdin"];
        }

        private Peer(int id, string path, string kind, Action<TrafficEvent> emit, string[] arguments)
        {
            scripted = Format.Scripted(kind);
            Id = id; Path = path; Filename = System.IO.Path.GetFileName(path); this.emit = emit;
            Process = new Process { StartInfo = new ProcessStartInfo(path) {
                WorkingDirectory = System.IO.Path.GetDirectoryName(path), UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = Format.Utf8,
                StandardOutputEncoding = Format.Utf8, StandardErrorEncoding = Format.Utf8
            }, EnableRaisingEvents = true };
            foreach (var argument in arguments) Process.StartInfo.ArgumentList.Add(argument);
            Process.OutputDataReceived += (s, e) => {
                if (e.Data != null) Read(e.Data);
                else
                {
                    var error = new IOException(Filename + " が終了し、制御パイプが閉じました。");
                    Ready.TrySetException(error);
                    foreach (var request in controlRequests.Values) request.TrySetException(error);
                }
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
            WriteRequest(new NodeControlRequest { Id = id, Operation = "apply", Paused = paused,
                IntervalMs = node.Kind == "Traffic" ? node.Interval : null, Data = node.Kind is "Traffic" or "SNMP" ? node.Data : null });
            return id;
        }

        private void WriteRequest(NodeControlRequest request) =>
            Command(JsonSerializer.Serialize(request, NodeControlJson.Default.NodeControlRequest));

        internal async Task<NodeControlResponse> ControlAsync(NodeControlRequest request)
        {
            request.Id = Interlocked.Increment(ref sequence);
            var completion = new TaskCompletionSource<NodeControlResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            controlRequests[request.Id] = completion;
            try
            {
                WriteRequest(request);
                var response = await completion.Task.WaitAsync(TimeSpan.FromSeconds(6)).ConfigureAwait(false);
                if (!response.Success) throw new InvalidOperationException(response.Error);
                return response;
            }
            finally { controlRequests.TryRemove(request.Id, out _); }
        }

        private void Log(string kind, string protocol, int port, string detail)
        {
            emit(new TrafficEvent { Id = Id, Time = DateTime.Now, Kind = kind, Port = port, Protocol = protocol, Detail = detail });
        }

        private void Read(string line)
        {
            if (line.StartsWith('{'))
            {
                try
                {
                    var response = JsonSerializer.Deserialize(line, NodeControlJson.Default.NodeControlResponse);
                    if (response == null || response.Version != 1) return;
                    if (response.Operation == "apply")
                    {
                        if (response.Success)
                        {
                            Paused = response.Paused;
                            Applied = response.Id;
                            Log(Paused ? "PAUSE" : "ACTIVE", "", 0, Paused ? "自動動作を停止" : "設定を適用");
                        }
                        else Log("ERROR", "", 0, response.Error);
                    }
                    if (controlRequests.TryGetValue(response.Id, out var pending)) pending.TrySetResult(response);
                }
                catch (JsonException) { Log("ERROR", "", 0, "制御応答の形式を読み取れません。"); }
                return;
            }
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
        private readonly string workerPath;
        private readonly NodeSessionProfiles _profiles;
        private bool disposed;
        private int queued;
        public int Dropped;

        public Session(string templatePath)
        {
            workerPath = Path.GetFullPath(templatePath);
            _profiles = new NodeSessionProfiles(AppContext.BaseDirectory);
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
            if (!File.Exists(workerPath))
            {
                throw new FileNotFoundException("登録済みの TrafficNode.exe が見つかりません。", workerPath);
            }
            var folders = new Dictionary<int, string>();
            foreach (var node in managed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var draft = NodeConfiguration.FromNode(node, NodeConfiguration.UsesRawTcp(topology, node));
                string folder = _profiles.Create(node.Id, draft);
                folders.Add(node.Id, folder);
                var peer = new Peer(node.Id, workerPath, folder, node.Kind, Emit);
                Peers.Add(node.Id, peer);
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
            // 全ソケットのポートが決まってから、書き出しと同じ形式で接続先を確定する。
            foreach (var node in managed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resolved = NodeConfiguration.Export(topology, node, ResolvePort);
                resolved.Save(NodeConfiguration.InDirectory(folders[node.Id]));
            }
            foreach (var peer in Peers.Values)
            {
                peer.Command("LOAD_PROFILE");
            }

            // 設定読込と送信開始を分け、相手の設定が未読込のまま通信を始めない。
            await WaitForAppliedAsync(resumed: false, cancellationToken).ConfigureAwait(false);
            foreach (var node in managed)
            {
                Peers[node.Id].Set(node, false);
            }
            await WaitForAppliedAsync(resumed: true, cancellationToken).ConfigureAwait(false);
        }

        private async Task WaitForAppliedAsync(bool resumed, CancellationToken cancellationToken)
        {
            var startup = Stopwatch.StartNew();
            while (Peers.Values.Any(p => !p.Alive || (resumed ? p.Applied <= 0 : p.Applied != -1)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var failed = Peers.Values.FirstOrDefault(p => !p.Alive);
                if (failed != null) throw new IOException(failed.Filename + " が初期設定を適用できませんでした。");
                if (startup.ElapsedMilliseconds > 5000) throw new TimeoutException("ノードの設定反映がタイムアウトしました。");
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }
        }

        internal int ResolvePort(Node node, string protocol) => Peers.TryGetValue(node.Id, out var peer)
            ? (protocol == "TCP" ? peer.TcpPort : peer.UdpPort) : node.Port;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var p in Peers.Values) p.RequestStop();
            foreach (var p in Peers.Values) p.Dispose();
            _profiles.Dispose();
        }
    }
}
