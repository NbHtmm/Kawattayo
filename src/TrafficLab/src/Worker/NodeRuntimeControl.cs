using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace TrafficLab;

internal static partial class Worker
{
    /// @brief 通信本体への制御窓口。パイプの読み書きやJSONには依存しない。
    private sealed class NodeRuntimeControl(Runtime runtime, string kind, IPAddress bindAddress,
        int tcpPort, int udpPort, NodeConfiguration configuration, string path,
        List<NodeDestination> liveDestinations) : INodeControl
    {
        private NodeConfiguration profile = configuration;
        private readonly Dictionary<int, ManualConversation> manualConnections = new();

        private IEnumerable<NodeDestination> Destinations =>
            (profile?.Destinations ?? liveDestinations).Where(d => d.Protocol is "TCP" or "UDP");

        public void ReadStatus(NodeControlResponse result, bool includeDestinations)
        {
            result.Paused = runtime.Settings.Paused;
            result.TcpPort = tcpPort;
            result.UdpPort = udpPort;
            if (includeDestinations)
                result.Destinations = Destinations.Select(d => new NodeControlDestination
                {
                    Protocol = d.Protocol, Address = d.Address, Port = d.Port
                }).ToList();
        }

        public void Apply(bool? paused, int? intervalMs, string data) =>
            runtime.Settings = Prepare(runtime.Settings, kind, paused, intervalMs, data);

        private static Transmission Prepare(Transmission current, string kind, bool? paused, int? interval, string data)
        {
            var text = data ?? Format.Utf8.GetString(current.Data);
            int ms = interval ?? current.Interval;
            if (kind == "Traffic") Format.CheckTransmission(ms, text);
            else if (kind == "SNMP") Format.CheckNode(new Node { Kind = kind, Community = current.Community,
                Data = text, TimeOffset = current.Offset });
            return current with { Paused = paused ?? current.Paused, Interval = ms, Data = Format.Utf8.GetBytes(text) };
        }

        public void Reload()
        {
            if (path == null || profile == null)
                throw new InvalidOperationException("ファイルで起動したノードだけが設定を再読込できます。");
            var candidate = NodeConfiguration.Load(path);
            if (candidate.Kind != profile.Kind || candidate.ListenAddress != profile.ListenAddress ||
                candidate.PortFor("TCP") != profile.PortFor("TCP") || candidate.PortFor("UDP") != profile.PortFor("UDP") ||
                candidate.RawTcp != profile.RawTcp || !AutoRoutes(candidate).SequenceEqual(AutoRoutes(profile)))
                throw new InvalidOperationException("種類・待受・自動接続先を変えた場合はノードを再起動してください。");

            // すべての定義を検証してから、一つのスナップショットとして差し替える。
            var previous = runtime.Settings;
            var next = previous with
            {
                ReplyOnReceive = candidate.ReplyOnReceive, Community = candidate.Community ?? "public",
                Offset = candidate.TimeOffsetSeconds,
                SnmpOids = kind == "SNMP" && candidate.SnmpOids != null ? SnmpAgent.Compile(candidate.SnmpOids) : null
            };
            if (Format.Scripted(kind))
            {
                IPEndPoint Endpoint(string protocol) => candidate.Destinations
                    .Where(d => !d.ManualOnly && d.Protocol == protocol)
                    .Select(d => new IPEndPoint(NodeConfiguration.Address(d.Address), d.Port)).FirstOrDefault();
                next = next with { Scenario = new ScenarioEndpoint(candidate.Scenario.Compile(kind == "Relay"),
                    kind == "Relay", Endpoint("TCP"), Endpoint("UDP"), bindAddress, () => runtime.Settings.Paused, Emit) };
            }
            next = Prepare(next, kind, null, candidate.IntervalMs, candidate.Data);
            runtime.Settings = next;
            profile = candidate;
            ResetManualConnections();
            previous.Scenario?.Retire(); // 旧ルールの会話状態を残さない。
        }

        private static IEnumerable<(string, string, int, bool, string)> AutoRoutes(NodeConfiguration c) =>
            c.Destinations.Where(d => !d.ManualOnly).Select(d => (d.Protocol, d.Address, d.Port, d.Raw, d.Community));

        public int SendOnce(NodeControlRequest request)
        {
            if (request.Destination is not int index || index < 0)
                throw new InvalidDataException("status で取得した接続先番号を指定してください。");
            var route = Destinations.ElementAtOrDefault(index) ??
                throw new InvalidDataException("その接続先番号は設定されていません。");
            byte[] bytes = PrepareMessage(request, profile?.Scenario);
            if (bytes.Length is < 1 or > Format.MaxData)
                throw new InvalidDataException($"手動送信データは 1～{Format.MaxData} バイトです。");
            var target = new IPEndPoint(NodeConfiguration.Address(route.Address), route.Port);
            if (request.Operation == "sendStep")
            {
                SendStep(index, route, target, bytes);
                Emit("TX", route.Protocol, route.Port, bytes);
                return bytes.Length;
            }
            using var timeout = new CancellationTokenSource(1500);
            if (route.Protocol == "TCP")
            {
                // 手動送信は1回の接続。周期送信用の接続や会話状態には触れない。
                using var client = new TcpClient(new IPEndPoint(bindAddress, 0)) { NoDelay = true, SendTimeout = 1500 };
                client.ConnectAsync(target, timeout.Token).AsTask().GetAwaiter().GetResult();
                WritePayload(client.GetStream(), bytes, route.Raw);
            }
            else
            {
                using var client = new UdpClient(new IPEndPoint(bindAddress, 0));
                client.Send(bytes, bytes.Length, target);
            }
            Emit("TX", route.Protocol, route.Port, bytes);
            return bytes.Length;
        }

        public void ResetManualConnections()
        {
            foreach (var connection in manualConnections.Values) connection.Dispose();
            manualConnections.Clear();
        }

        private void SendStep(int index, NodeDestination route, IPEndPoint target, byte[] bytes)
        {
            if (!manualConnections.TryGetValue(index, out var connection) || connection.Closed)
            {
                connection?.Dispose();
                connection = new ManualConversation(route, target, bindAddress);
                manualConnections[index] = connection;
            }
            try { connection.Send(bytes); }
            catch
            {
                manualConnections.Remove(index);
                connection.Dispose();
                throw;
            }
        }

        private static byte[] PrepareMessage(NodeControlRequest request, ProtocolScenario scenario)
        {
            int supplied = (request.Text != null ? 1 : 0) + (request.Hex != null ? 1 : 0) + (request.FormatName != null ? 1 : 0);
            if (supplied != 1 || (request.Fields != null && request.FormatName == null))
                throw new InvalidDataException("text、hex、または formatName と fields のうち一つを指定してください。");
            if (request.Text != null) return Format.Utf8.GetBytes(request.Text);
            if (request.Hex != null) return Convert.FromHexString(request.Hex);
            var definition = scenario?.Formats.SingleOrDefault(f => !f.IsStructure && f.Name == request.FormatName);
            if (definition == null || request.Fields == null)
                throw new InvalidDataException("設定にあるメッセージ名とフィールド値を指定してください。");
            var expanded = new FormatSchema(scenario.Formats).Expand(definition);
            return new MessageCodec(expanded.Format).Encode(request.Fields);
        }
    }
}
