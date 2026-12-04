using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Linq;
using System.Text;
using System.Threading;

namespace TrafficLab
{
    internal static partial class Worker
    {
        private sealed record Transmission(int Interval, byte[] Data, bool Paused)
        {
            internal string Community { get; init; } = "public";
            internal int Offset { get; init; }
            internal SnmpAgent.OidView SnmpOids { get; init; }
            internal bool ReplyOnReceive { get; init; }
            internal ScenarioEndpoint Scenario { get; init; }
        }

        private sealed class Runtime
        {
            internal volatile Transmission Settings = new Transmission(1000, new byte[0], true);
            internal readonly System.Diagnostics.Stopwatch Uptime = System.Diagnostics.Stopwatch.StartNew();
            internal readonly Semaphore Connections = new Semaphore(48, 48);
        }

        private static void Start(ThreadStart body)
        {
            new Thread(body) { IsBackground = true }.Start();
        }

        private static void Emit(string kind, string protocol, int port, byte[] data)
        {
            Console.WriteLine(kind + " " + protocol + " " + Format.Num(port) + " " + Convert.ToBase64String(data));
        }

        public static int Run(int port, string kind, bool rawTcp, NodeConfiguration config = null, bool controlled = false, string configPath = null, bool preparing = false)
        {
            Console.InputEncoding = Format.Utf8;
            Console.OutputEncoding = Format.Utf8;
            var rt = new Runtime();
            TcpListener tcp = null;
            bool scripted = Format.Scripted(kind);
            IPEndPoint tcpTarget = null, udpTarget = null;
            var bindAddress = config == null ? IPAddress.Loopback : NodeConfiguration.Address(config.ListenAddress);
            try
            {
                if (port < 0 || port > 65535) throw new ArgumentException("Invalid port");
                if (kind == "Traffic" || scripted)
                {
                    tcp = new TcpListener(bindAddress, config?.PortFor("TCP") ?? port);
                    tcp.ExclusiveAddressUse = true;
                    tcp.Start(48);
                }
                using (var udp = new UdpClient(AddressFamily.InterNetwork))
                {
                    udp.ExclusiveAddressUse = true;
                    udp.Client.Bind(new IPEndPoint(bindAddress, config?.PortFor("UDP") ?? port));
                    Console.WriteLine("READY " + (tcp == null ? 0 : ((IPEndPoint)tcp.LocalEndpoint).Port) + " " + ((IPEndPoint)udp.Client.LocalEndPoint).Port);
                    // 自動割当の番号はソケットを保持したまま通知し、確定した設定をその場で再読込する。
                    if (preparing)
                    {
                        string command = Console.ReadLine();
                        if (command == null)
                        {
                            return 0;
                        }
                        if (command != "LOAD_PROFILE")
                        {
                            throw new InvalidDataException("実行用の設定が確定していません。");
                        }
                        var resolved = NodeConfiguration.Load(configPath);
                        if (resolved.Kind != kind || resolved.RawTcp != rawTcp || resolved.ListenAddress != config.ListenAddress ||
                            resolved.PortFor("TCP") != config.PortFor("TCP") || resolved.PortFor("UDP") != config.PortFor("UDP"))
                        {
                            throw new InvalidDataException("待ち受け設定が準備中に変更されました。");
                        }
                        config = resolved;
                    }
                    if (tcp != null) Start(() => ReceiveTcp(tcp, rt, rawTcp, scripted));
                    Start(() => ReceiveUdp(udp, rt, kind));
                    var destinations = new List<NodeDestination>();
                    var control = new NodeRuntimeControl(rt, kind, bindAddress, tcp == null ? 0 : ((IPEndPoint)tcp.LocalEndpoint).Port,
                        ((IPEndPoint)udp.Client.LocalEndPoint).Port, config, configPath, destinations);
                    var routes = new HashSet<string>();
                    // 設定で初期状態を作り、GUI管理時だけ同じ操作を標準入力で受け付ける。
                    var commands = config?.SetupCommands().Append(
                        NodeConfiguration.SetCommand(kind, config.IntervalMs, config.Data, preparing, -1));
                    using var initial = commands?.GetEnumerator();
                    bool apiActive = false;
                    string ReadCommand()
                    {
                        if (initial != null && initial.MoveNext()) return initial.Current;
                        if (controlled) apiActive = true;
                        if (config == null || controlled) return Console.ReadLine();
                        // ファイルから起動したノードは親プロセスや標準入力がなくても動作する。
                        Thread.Sleep(Timeout.Infinite);
                        return null;
                    }
                    string line;
                    while ((line = ReadCommand()) != null)
                    {
                        if (apiActive || line.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal))
                        {
                            apiActive = true;
                            bool shutdown = NodeControlProtocol.Handle(line, control, out var reply);
                            Console.WriteLine(reply);
                            if (shutdown) return 0;
                            continue;
                        }
                        var fields = line.Split(' ');
                        if (fields.Length == 1 && fields[0] == "STOP") return 0;
                        if (fields.Length == 5 && fields[0] == "SET" && (fields[2] == "0" || fields[2] == "1"))
                        {
                            int interval = Format.Int(fields[1]);
                            string data = Format.Decode(fields[3]);
                            control.Apply(fields[2] == "1", interval, data);
                            Console.WriteLine("STATE " + fields[2] + " " + Format.Num(Format.Int(fields[4])));
                        }
                        else if ((fields.Length == 3 || fields.Length == 4) && fields[0] == "ROUTE" && kind == "Relay" && rt.Settings.Scenario == null)
                        {
                            int target = Format.Int(fields[2]);
                            var address = fields.Length == 4 ? NodeConfiguration.Address(fields[3]) : IPAddress.Loopback;
                            if (target < 1 || target > 65535) throw new InvalidDataException("中継先のポートが範囲外です。");
                            var endpoint = new IPEndPoint(address, target);
                            if (fields[1] == "TCP" && !endpoint.Equals(tcp.LocalEndpoint)) tcpTarget = endpoint;
                            else if (fields[1] == "UDP" && !endpoint.Equals(udp.Client.LocalEndPoint)) udpTarget = endpoint;
                            else throw new InvalidDataException("中継先には、このノードとは別の宛先を指定してください。");
                        }
                        else if (fields.Length == 2 && fields[0] == "SCENARIO" && scripted && rt.Settings.Scenario == null)
                        {
                            var plan = ProtocolScenario.FromJson(Format.Decode(fields[1])).Compile(kind == "Relay");
                            rt.Settings = rt.Settings with { Scenario = new ScenarioEndpoint(plan, kind == "Relay",
                                tcpTarget, udpTarget, bindAddress, () => rt.Settings.Paused, Emit) };
                        }
                        else if (fields.Length == 3 && fields[0] == "SERVICE" && Format.Service(kind) && rt.Settings.Paused)
                        {
                            rt.Settings = rt.Settings with { Community = Format.Decode(fields[1]), Offset = Format.Int(fields[2]) };
                        }
                        else if (fields.Length == 2 && fields[0] == "OIDS" && kind == "SNMP" && rt.Settings.Paused)
                        {
                            rt.Settings = rt.Settings with { SnmpOids = SnmpAgent.Compile(SnmpOidTable.Decode(fields[1])) };
                        }
                        else if (fields.Length == 2 && fields[0] == "REPLY" && kind == "Traffic" && rt.Settings.Paused)
                        {
                            rt.Settings = rt.Settings with { ReplyOnReceive = fields[1] == "1" };
                        }
                        else if ((fields.Length == 5 || fields.Length == 6) && fields[0] == "LINK" && Format.Protocol(fields[1]) && kind == "Traffic")
                        {
                            int target = Format.Int(fields[2]);
                            var address = fields.Length == 6 ? NodeConfiguration.Address(fields[5]) : IPAddress.Loopback;
                            if (target < 1 || target > 65535 || routes.Count >= Format.MaxLinks ||
                                !routes.Add(fields[1] + " " + address + " " + target))
                                throw new InvalidDataException("Invalid route");
                            string protocol = fields[1];
                            bool raw = fields[3] == "raw";
                            string community = fields[4] == "-" ? "" : Format.Decode(fields[4]);
                            destinations.Add(new NodeDestination { Protocol = protocol, Address = address.ToString(), Port = target, Raw = raw });
                            Start(() => SendLoop(rt, protocol, new IPEndPoint(address, target), bindAddress, raw, community));
                        }
                        else throw new InvalidDataException("Invalid control message");
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(config != null && !controlled ? ex.Message : Format.Encode(ex.Message));
                return 1;
            }
            finally { if (tcp != null) tcp.Stop(); }
        }

        private static void ReceiveTcp(TcpListener listener, Runtime rt, bool rawTcp, bool scripted)
        {
            while (true)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (SocketException) { return; }
                catch (ObjectDisposedException) { return; }
                if (!rt.Connections.WaitOne(0)) { client.Close(); continue; }
                Start(() => {
                    try {
                        using (client)
                        using (var stream = client.GetStream())
                        {
                            int remotePort = ((IPEndPoint)client.Client.RemoteEndPoint).Port;
                            if (scripted)
                            {
                                rt.Settings.Scenario?.ServeTcp(stream, remotePort);
                                return;
                            }
                            if (rawTcp)
                            {
                                var buffer = new byte[Format.MaxData];
                                int read;
                                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    var chunk = new byte[read]; Buffer.BlockCopy(buffer, 0, chunk, 0, read);
                                    Emit("RX", "TCP", remotePort, chunk);
                                    var settings = rt.Settings;
                                    if (settings.ReplyOnReceive && !settings.Paused)
                                    {
                                        stream.Write(settings.Data, 0, settings.Data.Length);
                                        Emit("TX", "TCP", remotePort, settings.Data);
                                    }
                                }
                                return;
                            }
                            var header = new byte[4];
                            while (ReadAll(stream, header))
                            {
                                int length = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(header, 0));
                                if (length < 1 || length > Format.MaxData) break;
                                var data = new byte[length];
                                if (!ReadAll(stream, data)) break;
                                Emit("RX", "TCP", remotePort, data);
                            }
                        }
                    } catch (IOException) { } catch (SocketException) { } catch (ObjectDisposedException) { }
                    finally { rt.Connections.Release(); }
                });
            }
        }

        private static void WritePayload(Stream stream, byte[] bytes, bool raw)
        {
            if (raw) { stream.Write(bytes, 0, bytes.Length); return; }
            var frame = new byte[4 + bytes.Length];
            Buffer.BlockCopy(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(bytes.Length)), 0, frame, 0, 4);
            Buffer.BlockCopy(bytes, 0, frame, 4, bytes.Length);
            stream.Write(frame, 0, frame.Length);
        }

        private static bool ReadAll(Stream stream, byte[] data)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                int read = stream.Read(data, offset, data.Length - offset);
                if (read == 0) return false;
                offset += read;
            }
            return true;
        }

        private static void ReceiveUdp(UdpClient client, Runtime rt, string kind)
        {
            while (true)
            {
                IPEndPoint remote = null;
                try
                {
                    var bytes = client.Receive(ref remote);
                    if (Format.Scripted(kind))
                    {
                        rt.Settings.Scenario?.ServeUdp(client, remote, bytes);
                        continue;
                    }
                    if (kind == "Traffic")
                    {
                        if (bytes.Length > 0 && bytes.Length <= Format.MaxData)
                        {
                            Emit("RX", "UDP", remote.Port, bytes);
                            var settings = rt.Settings;
                            if (settings.ReplyOnReceive && !settings.Paused)
                            {
                                client.Send(settings.Data, settings.Data.Length, remote);
                                Emit("TX", "UDP", remote.Port, settings.Data);
                            }
                        }
                        continue;
                    }

                    var current = rt.Settings;
                    if (current.Paused) continue;
                    var received = DateTime.UtcNow;
                    byte[] reply = kind == "SNMP"
                        ? SnmpAgent.Respond(bytes, current.Community, Encoding.ASCII.GetString(current.Data), (uint)(rt.Uptime.ElapsedMilliseconds / 10), current.SnmpOids)
                        : TimeServer.Respond(bytes, received, current.Offset);
                    if (reply == null) continue;
                    Emit("RX", kind, remote.Port, Format.Utf8.GetBytes("要求 " + bytes.Length + " B"));
                    client.Send(reply, reply.Length, remote);
                    Emit("TX", kind, remote.Port, Format.Utf8.GetBytes("応答 " + reply.Length + " B"));
                }
                catch (SocketException ex) {
                    if (ex.SocketErrorCode != SocketError.ConnectionReset) return;
                }
                catch (ObjectDisposedException) { return; }
            }
        }

        private static void ReadTcpReplies(TcpClient client, int port)
        {
            try
            {
                var stream = client.GetStream();
                var buffer = new byte[Format.MaxData];
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    var data = new byte[count];
                    Buffer.BlockCopy(buffer, 0, data, 0, count);
                    Emit("RX", "TCP", port, data);
                }
            }
            catch (IOException) { } catch (SocketException) { } catch (InvalidOperationException) { }
        }

        private static void ReadUdpReplies(UdpClient client, int port)
        {
            IPEndPoint source = null;
            while (true)
            {
                try
                {
                    byte[] data = client.Receive(ref source);
                    if (data.Length > 0 && data.Length <= Format.MaxData) Emit("RX", "UDP", port, data);
                }
                catch (SocketException ex) { if (ex.SocketErrorCode != SocketError.ConnectionReset) return; }
                catch (ObjectDisposedException) { return; }
            }
        }

        private static void SendLoop(Runtime rt, string protocol, IPEndPoint destination, IPAddress bindAddress, bool rawTcp, string community)
        {
            TcpClient tcp = null;
            UdpClient udp = null;
            // Each link has independent timing; sleep in short slices so live edits take effect promptly.
            var timer = System.Diagnostics.Stopwatch.StartNew();
            long due = 0;
            Transmission last = null;
            bool errorReported = false;
            int requestId = 0;
            var port = destination.Port;
            while (true)
            {
                var current = rt.Settings;
                if (current != last) { last = current; due = timer.ElapsedMilliseconds; }
                if (current.Paused || timer.ElapsedMilliseconds < due) { Thread.Sleep(25); continue; }
                due = timer.ElapsedMilliseconds + current.Interval;
                try
                {
                    if (protocol == "TCP")
                    {
                        if (tcp == null)
                        {
                            tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true, SendTimeout = 500 };
                            tcp.Client.Bind(new IPEndPoint(bindAddress, 0));
                            tcp.Connect(destination);
                            if (rawTcp)
                            {
                                var connection = tcp;
                                Start(() => ReadTcpReplies(connection, port));
                            }
                        }
                        WritePayload(tcp.GetStream(), current.Data, rawTcp);
                    }
                    else if (protocol == "UDP")
                    {
                        if (udp == null)
                        {
                            udp = new UdpClient(new IPEndPoint(bindAddress, 0));
                            if (rawTcp)
                            {
                                udp.Connect(destination);
                                var connection = udp;
                                Start(() => ReadUdpReplies(connection, port));
                            }
                        }
                        if (rawTcp) udp.Send(current.Data, current.Data.Length);
                        else udp.Send(current.Data, current.Data.Length, destination);
                    }
                    else
                    {
                        // A single outstanding probe per line; connected UDP rejects another source.
                        using (var probe = new UdpClient(new IPEndPoint(bindAddress, 0)))
                        {
                            probe.Client.ReceiveTimeout = 600;
                            probe.Connect(destination);
                            int id = ++requestId & int.MaxValue;
                            byte[] packet = protocol == "SNMP" ? SnmpAgent.Request(community, id) : TimeServer.Request();
                            probe.Send(packet, packet.Length);
                            Emit("TX", protocol, port, Format.Utf8.GetBytes(protocol == "SNMP" ? "GET sysName.0" : "時刻問い合わせ"));
                            IPEndPoint endpoint = null;
                            var response = probe.Receive(ref endpoint);
                            var detail = protocol == "SNMP" ? SnmpAgent.DescribeResponse(response, community, id) : "応答 " + response.Length + " B";
                            Emit("RX", protocol, port, Format.Utf8.GetBytes(detail));
                        }
                    }
                    if (!Format.Service(protocol)) Emit("TX", protocol, port, current.Data);
                    errorReported = false;
                }
                catch (Exception ex)
                {
                    if (tcp != null) { tcp.Close(); tcp = null; }
                    if (udp != null) { udp.Close(); udp = null; }
                    if (!errorReported) Console.WriteLine("WARN " + protocol + " " + port + " " + Format.Encode(ex.Message));
                    errorReported = true;
                    due = timer.ElapsedMilliseconds + Math.Max(current.Interval, 1000);
                }
            }
        }
    }
}
