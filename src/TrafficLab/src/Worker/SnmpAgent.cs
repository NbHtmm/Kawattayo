using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Lextm.SharpSnmpLib.Security;

namespace TrafficLab;

internal static class SnmpAgent
{
    private const int MaxMessageBytes = 1400;
    private const int MaxBindings = 24;
    private const string SystemPrefix = "1.3.6.1.2.1.1.";
    private static readonly ObjectIdentifier SysName = new(SystemPrefix + "5.0");

    internal sealed class OidView
    {
        private readonly Variable[] entries;
        private readonly HashSet<ObjectIdentifier> objectNames;

        internal OidView(IEnumerable<Variable> variables)
        {
            // Sort OBJECT IDENTIFIER values, not their decimal strings (2 before 10).
            entries = variables.OrderBy(item => item.Id).ToArray();
            objectNames = entries.Select(item => Parent(item.Id))
                .Where(oid => oid != null).ToHashSet();
        }

        internal Variable Get(ObjectIdentifier oid, bool next)
        {
            foreach (var entry in entries)
            {
                int compare = entry.Id.CompareTo(oid);
                if (next ? compare > 0 : compare == 0) return entry;
                if (!next && compare > 0) break;
            }
            if (next) return new Variable(oid, new EndOfMibView());
            for (var prefix = oid; prefix != null; prefix = Parent(prefix))
                if (objectNames.Contains(prefix)) return new Variable(oid, new NoSuchInstance());
            return new Variable(oid, new NoSuchObject());
        }

        private static ObjectIdentifier Parent(ObjectIdentifier oid)
        {
            uint[] arcs = oid.ToNumerical();
            return arcs.Length > 2 ? new ObjectIdentifier(arcs[..^1]) : null;
        }
    }

    internal static OidView Compile(List<SnmpOidEntry> rows)
    {
        if (rows == null) return null;
        return new OidView(rows.Select(entry =>
        {
            SnmpOidTable.TryOid(entry.Oid, out var oid);
            return new Variable(new ObjectIdentifier(oid), Value(entry));
        }));
    }

    private static ISnmpData Value(SnmpOidEntry entry)
    {
        uint Unsigned() => uint.Parse(entry.Value, CultureInfo.InvariantCulture);
        return entry.Type switch
        {
            "OctetString" => new OctetString(Format.Utf8.GetBytes(entry.Value)),
            "Integer32" => new Integer32(int.Parse(entry.Value, CultureInfo.InvariantCulture)),
            "Gauge32" => new Gauge32(Unsigned()),
            "Counter32" => new Counter32(Unsigned()),
            "TimeTicks" => new TimeTicks(Unsigned()),
            "ObjectIdentifier" when SnmpOidTable.TryOid(entry.Value, out var oid) => new ObjectIdentifier(oid),
            _ => throw new InvalidDataException("OIDの型を確認してください。")
        };
    }

    private static OidView DefaultView(string name, uint uptime) => new(
    [
        new Variable(new ObjectIdentifier(SystemPrefix + "1.0"), new OctetString("Traffic Lab test agent")),
        new Variable(new ObjectIdentifier(SystemPrefix + "2.0"), new ObjectIdentifier("1.3.6.1.4.1.0")),
        new Variable(new ObjectIdentifier(SystemPrefix + "3.0"), new TimeTicks(uptime)),
        new Variable(SysName, new OctetString(name))
    ]);

    public static byte[] Request(string community, int id) =>
        new GetRequestMessage(id, VersionCode.V2, new OctetString(community), [new Variable(SysName, new Null())]).ToBytes();

    public static byte[] Respond(byte[] data, string community, string name, uint uptime, OidView configured)
    {
        if (!TryParse(data, out var request) || request.Version != VersionCode.V2 ||
            !request.Parameters.UserName.Equals(new OctetString(community))) return null;
        var pdu = request.Pdu();
        if (pdu.TypeCode is not (SnmpType.GetRequestPdu or SnmpType.GetNextRequestPdu) ||
            pdu.ErrorStatus.ToInt32() != 0 || pdu.ErrorIndex.ToInt32() != 0 ||
            pdu.Variables.Any(item => item.Data.TypeCode != SnmpType.Null)) return null;
        int id = pdu.RequestId.ToInt32();
        byte[] Reply(ErrorCode error, IList<Variable> values) =>
            new ResponseMessage(id, VersionCode.V2, request.Parameters.UserName, error, 0, values).ToBytes();

        if (pdu.Variables.Count > MaxBindings) return Reply(ErrorCode.TooBig, Array.Empty<Variable>());
        var view = configured ?? DefaultView(name, uptime);
        bool next = pdu.TypeCode == SnmpType.GetNextRequestPdu;
        var response = Reply(ErrorCode.NoError, pdu.Variables.Select(item => view.Get(item.Id, next)).ToArray());
        return response.Length <= MaxMessageBytes ? response : Reply(ErrorCode.TooBig, Array.Empty<Variable>());
    }

    public static string DescribeResponse(byte[] data, string community, int requestId)
    {
        if (!TryParse(data, out var message) || message is not ResponseMessage response ||
            response.Version != VersionCode.V2 || !response.Parameters.UserName.Equals(new OctetString(community)))
            throw new InvalidDataException("SNMPの応答形式が一致しません。");
        var pdu = response.Pdu();
        if (pdu.RequestId.ToInt32() != requestId) throw new InvalidDataException("SNMPの応答IDが一致しません。");
        if (pdu.ErrorStatus.ToInt32() != 0) return $"SNMPエラー: {pdu.ErrorStatus.ToInt32()}";
        var item = pdu.Variables.FirstOrDefault();
        return item == null ? "SNMP応答（値なし）" : $"{item.Id} = {item.Data}";
    }

    private static bool TryParse(byte[] data, out ISnmpMessage message)
    {
        message = null;
        // This is a localhost fixture, not a general SNMP service. Limit each datagram and accept one message only.
        if (data.Length is < 2 or > MaxMessageBytes) return false;
        try
        {
            var parsed = MessageFactory.ParseMessages(data, new UserRegistry());
            if (parsed.Count != 1) return false;
            message = parsed[0];
            return true;
        }
        catch (Exception ex) when (ex is SnmpException or IOException or ArgumentException or
            InvalidOperationException or InvalidCastException or IndexOutOfRangeException or OverflowException or NotSupportedException)
        {
            return false; // Unrecognized/truncated frames are not allowed to terminate this worker.
        }
    }
}
