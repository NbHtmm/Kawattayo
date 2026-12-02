using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TrafficLab
{
    internal static class MixedTests
    {
        private static void Assert(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException("Mixed topology: " + what);
        }
        private static byte[] Hex(string s)
        {
            return Enumerable.Range(0, s.Length / 2).Select(i => Convert.ToByte(s.Substring(i * 2, 2), 16)).ToArray();
        }
        private static byte[] Get(int selector = 5, bool next = false)
        {
            // A wire fixture independent of the responder's BER encoder.
            var p = Hex("302602010104067075626c6963a01902012a020100020100300e300c06082b060102010105000500");
            if (next) p[13] = 0xa1;
            p[36] = (byte)selector;
            return p;
        }
        private static byte[] Query(int port, byte[] request, int timeout = 1400)
        {
            using (var c = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                c.Client.ReceiveTimeout = timeout;
                c.Connect(IPAddress.Loopback, port);
                c.Send(request, request.Length);
                IPEndPoint endpoint = null;
                return c.Receive(ref endpoint);
            }
        }
        private static void Drops(int port, byte[] p)
        {
            try { Query(port, p, 220); }
            catch (SocketException ex)
            {
                if (ex.SocketErrorCode == SocketError.TimedOut) return;
                throw;
            }
            throw new InvalidOperationException("Packet should have been ignored.");
        }
        private static bool Contains(byte[] p, byte[] pattern)
        {
            for (int i = 0; i <= p.Length - pattern.Length; i++)
                if (pattern.SequenceEqual(p.Skip(i).Take(pattern.Length))) return true;
            return false;
        }
        private static string ReadBytes(Stream stream, int count)
        {
            var result = new byte[count];
            for (int pos = 0; pos < count;)
            {
                int read = stream.Read(result, pos, count - pos);
                if (read == 0) throw new EndOfStreamException();
                pos += read;
            }
            return Encoding.ASCII.GetString(result);
        }

        private static void TestConfiguredOidView(string worker)
        {
            var topology = new Topology();
            var node = topology.NewNode("SNMP");
            node.Port = 0;
            node.SnmpOids = new System.Collections.Generic.List<SnmpOidEntry>
            {
                new SnmpOidEntry { Oid = ".1.3.6.1.2.1.1.10.0", Type = "OctetString", Value = "only-configured" },
                new SnmpOidEntry { Oid = "1.3.6.1.2.1.1.2.0", Type = "Integer32", Value = "-2" }
            };
            var second = topology.NewNode("SNMP");
            second.Port = 0;
            using var session = new Session(worker);
            session.Start(topology).GetAwaiter().GetResult();
            int port = session.Peers[node.Id].UdpPort;
            Assert(Contains(Query(port, Get(2)), Hex("06082b060102010102000201fe")), "configured negative Integer32");
            Assert(Contains(Query(port, Get(1, true)), Hex("06082b060102010102000201fe")), "numeric order starts at 2");
            Assert(Contains(Query(port, Get(2, true)), Encoding.ASCII.GetBytes("only-configured")), "numeric order proceeds to 10");
            Assert(Contains(Query(port, Get(10, true)), Hex("06082b06010201010a008200")), "walk terminates");
            Assert(Contains(Query(port, Get(5)), Hex("06082b060102010105008000")), "unconfigured system node not added");
            var unknownInstance = Get(2); unknownInstance[37] = 1;
            Assert(Contains(Query(port, unknownInstance), Hex("06082b060102010102018100")), "unconfigured instance");
            Assert(Contains(Query(session.Peers[second.Id].UdpPort, Get()), Encoding.ASCII.GetBytes(second.Data)),
                "other node retains own default view");
            var unsupported = Get(); unsupported[13] = 0xa3;
            Drops(port, unsupported);
            Assert(Contains(Query(port, Get(2)), Hex("0201fe")), "service remains ready after unsupported requests");
        }

        public static void Run(string worker)
        {
            TestConfiguredOidView(worker);
            var t = Topology.MixedSample();
            var app = t.Nodes[0]; var echo = t.Nodes[1]; var snmp = t.Nodes[2]; var ntp = t.Nodes[3];
            echo.Data = "mock-reply"; echo.Interval = 1300;
            snmp.Port = ntp.Port = 0; // Avoid dependence on the test host's existing services.
            ntp.TimeOffset = 120;
            t.AddLink(echo.Id, snmp.Id, "UDP"); t.AddLink(echo.Id, ntp.Id, "UDP");
            using (var externalUdp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                externalUdp.Client.ReceiveTimeout = 1600;
                app.Port = ((IPEndPoint)externalUdp.Client.LocalEndPoint).Port;
                var externalTcp = new TcpListener(IPAddress.Loopback, app.Port);
                externalTcp.ExclusiveAddressUse = true; externalTcp.Start();
                try {
                    t.AddLink(echo.Id, app.Id, "TCP"); t.AddLink(echo.Id, app.Id, "UDP");
                    using (var s = new Session(worker))
                    {
                        s.Start(t).GetAwaiter().GetResult();
                        Assert(s.Peers.Count == 3 && !s.Peers.ContainsKey(app.Id), "real EXE node must not spawn a copy");
                        var e = s.Peers[echo.Id]; var agent = s.Peers[snmp.Id]; var clock = s.Peers[ntp.Id];
                        IPEndPoint endpoint = null;
                        var receive = externalUdp.Receive(ref endpoint);
                        Assert(Encoding.ASCII.GetString(receive) == echo.Data, "mock->actual UDP");
                        externalUdp.Send(Encoding.ASCII.GetBytes("app-ack"), 7, endpoint);
                        var waiting = Stopwatch.StartNew();
                        while (!externalTcp.Pending() && waiting.ElapsedMilliseconds < 1600) Thread.Sleep(15);
                        Assert(externalTcp.Pending(), "mock->actual TCP connected");
                        using (var incoming = externalTcp.AcceptTcpClient())
                        {
                            var stream = incoming.GetStream(); stream.ReadTimeout = 1500;
                            Assert(ReadBytes(stream, echo.Data.Length) == echo.Data, "mock->actual TCP raw, no framing");
                            stream.Write(Encoding.ASCII.GetBytes("app-ack"), 0, 7);
                        }
                        using (var actual = new TcpClient())
                        {
                            actual.Connect(IPAddress.Loopback, e.TcpPort);
                            var stream = actual.GetStream(); stream.ReadTimeout = 1500;
                            stream.Write(new byte[] { 65 }, 0, 1);
                            Assert(ReadBytes(stream, echo.Data.Length) == echo.Data, "actual->mock TCP same-connection reply");
                        }
                        Assert(Query(e.UdpPort, new byte[] { 65 }).SequenceEqual(Encoding.ASCII.GetBytes(echo.Data)), "actual->mock UDP reply");

                        var get = Get();
                        var answer = Query(agent.UdpPort, get);
                        Assert(answer[13] == 0xa2 && answer[17] == 0x2a &&
                            Contains(answer, Encoding.ASCII.GetBytes(snmp.Data)), "SNMP GET and request-id");
                        answer = Query(agent.UdpPort, Get(3, true));
                        Assert(Contains(answer, Encoding.ASCII.GetBytes(snmp.Data)), "SNMP GETNEXT advances from sysUpTime to sysName");
                        answer = Query(agent.UdpPort, Get(3));
                        Assert(Contains(answer, Hex("06082b0601020101030043")), "sysUpTime TimeTicks type");
                        var bad = (byte[])get.Clone(); bad[7] = (byte)'X'; Drops(agent.UdpPort, bad);
                        Drops(agent.UdpPort, get.Take(get.Length - 1).ToArray());
                        snmp.Data = "updated-device";
                        int revision = agent.Set(snmp, false);
                        var wait = Stopwatch.StartNew();
                        while (agent.Applied < revision && wait.ElapsedMilliseconds < 1500) Thread.Sleep(15);
                        Assert(agent.Applied == revision &&
                            Contains(Query(agent.UdpPort, get), Encoding.ASCII.GetBytes(snmp.Data)), "SNMP live change");

                        var ntpRequest = new byte[48]; ntpRequest[0] = 0x23;
                        byte[] marker = Hex("d123456701234567");
                        Buffer.BlockCopy(marker, 0, ntpRequest, 40, 8);
                        byte[] ntpReply = Query(clock.UdpPort, ntpRequest);
                        Assert(ntpReply.Length == 48 && ntpReply[0] == 0x24 && ntpReply[1] == 1 &&
                            marker.SequenceEqual(ntpReply.Skip(24).Take(8)), "NTPv4 reply and origin");
                        uint actualSeconds = (uint)IPAddress.NetworkToHostOrder(BitConverter.ToInt32(ntpReply, 40));
                        uint expected = unchecked((uint)(long)((DateTime.UtcNow - new DateTime(1900,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds + 120));
                        Assert(Math.Abs(unchecked((int)(actualSeconds - expected))) <= 2, "NTP simulated offset");
                        ntpRequest[0] = 0x1b;
                        Assert(Query(clock.UdpPort, ntpRequest)[0] == 0x1c, "NTPv3 response");
                        Drops(clock.UdpPort, new byte[40]);

                        bool fromExternal = false, snmpProbe = false, ntpProbe = false;
                        wait.Restart();
                        do {
                            TrafficEvent eventItem;
                            while (s.Read(out eventItem))
                            {
                                if (eventItem.Id != echo.Id || eventItem.Kind != "RX") continue;
                                if (eventItem.Detail == "app-ack") fromExternal = true;
                                if (eventItem.Protocol == "SNMP") snmpProbe = true;
                                if (eventItem.Protocol == "NTP") ntpProbe = true;
                            }
                            if (!(fromExternal && snmpProbe && ntpProbe)) Thread.Sleep(20);
                        } while (!(fromExternal && snmpProbe && ntpProbe) && wait.ElapsedMilliseconds < 2500);
                        Assert(fromExternal && snmpProbe && ntpProbe, "live route logs confirm raw response and both probes");
                    }
                } finally { externalTcp.Stop(); }
            }
        }
    }
}
