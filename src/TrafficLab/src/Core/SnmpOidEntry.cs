using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficLab;

/// <summary>One configured, read-only variable in an SNMP agent.</summary>
public sealed class SnmpOidEntry
{
    public string Oid { get; set; }
    public string Type { get; set; }
    public string Value { get; set; }
}

[JsonSerializable(typeof(List<SnmpOidEntry>))]
internal sealed partial class SnmpOidJson : JsonSerializerContext { }

internal static class SnmpOidTable
{
    internal const int MaxRows = 32;

    internal static string Encode(List<SnmpOidEntry> rows)
    {
        Validate(rows);
        return Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(rows, SnmpOidJson.Default.ListSnmpOidEntry));
    }

    internal static List<SnmpOidEntry> Decode(string encoded)
    {
        if (encoded.Length > 64000) throw new InvalidDataException("OID設定が大きすぎます。");
        var rows = JsonSerializer.Deserialize(Convert.FromBase64String(encoded), SnmpOidJson.Default.ListSnmpOidEntry);
        Validate(rows);
        return rows;
    }

    internal static void Validate(List<SnmpOidEntry> rows)
    {
        if (rows == null) return; // The old profile uses the built-in system fields.
        if (rows.Count > MaxRows) throw new ArgumentException("SNMPの登録OIDは最大32件です。");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row == null || !TryOid(row.Oid, out var oid) || !seen.Add(oid))
                throw new ArgumentException("OIDが不正、または重複しています。");
            if (row.Value == null || Format.Utf8.GetByteCount(row.Value) > 256)
                throw new ArgumentException("SNMP値はUTF-8で256バイトまでです。");
            bool ok = row.Type switch
            {
                "OctetString" => true,
                "Integer32" => int.TryParse(row.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
                "Gauge32" or "Counter32" or "TimeTicks" => uint.TryParse(row.Value, NumberStyles.None, CultureInfo.InvariantCulture, out _),
                "ObjectIdentifier" => TryOid(row.Value, out _),
                _ => false
            };
            if (!ok) throw new ArgumentException($"型または値が不正です: {oid}");
        }
    }

    internal static bool TryOid(string value, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrEmpty(value) || value.Length > 220) return false;
        var fields = (value[0] == '.' ? value[1..] : value).Split('.');
        if (fields.Length is < 2 or > 64) return false;
        var arcs = new uint[fields.Length];
        for (int i = 0; i < fields.Length; i++)
            if (!uint.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out arcs[i])) return false;
        if (arcs[0] > 2 || (arcs[0] < 2 && arcs[1] > 39) || (arcs[0] == 2 && arcs[1] > uint.MaxValue - 80))
            return false;
        canonical = string.Join(".", arcs.Select(x => x.ToString(CultureInfo.InvariantCulture)));
        return true;
    }
}
