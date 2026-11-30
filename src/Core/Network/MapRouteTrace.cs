using System.Globalization;
using System.Net;

namespace ShareFileWatch;

/// @brief tracertが返した調査結果。既存のTCP/UDP接続や通過の事実とは別の情報。
internal sealed record MapTraceResult(DateTimeOffset At, MapTraceHop[] Hops, bool Reached, bool Failed = false);
internal sealed record MapTraceHop(int Number, IPAddress? Address);

internal static class MapRouteTrace
{
    internal const int MaxHops = 16;
    internal const int MaxTargets = 16;

    /// @brief 明示登録した単独IPのみを許可する。CIDR・ホスト名・ブロードキャストは対象外。
    internal static bool TryParseTargets(string? value, out HashSet<IPAddress> targets)
    {
        var entries = (value ?? "").Split([' ', '\r', '\n', '\t', ',', ';'], StringSplitOptions.RemoveEmptyEntries);
        targets = [];
        foreach (string token in entries)
        {
            if (!TryLiteral(token, out var ip) || !CanProbe(ip))
            {
                return false;
            }
            targets.Add(ip);
            if (targets.Count > MaxTargets)
            {
                return false;
            }
        }
        return true;
    }

    private static bool TryLiteral(string token, out IPAddress ip)
    {
        if ((token.Contains('.') || token.Contains(':')) && IPAddress.TryParse(token, out var parsed))
        {
            ip = parsed.IsIPv4MappedToIPv6 ? parsed.MapToIPv4() : parsed;
            return true;
        }
        ip = IPAddress.None;
        return false;
    }

    private static bool CanProbe(IPAddress address)
    {
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            address.Equals(IPAddress.Broadcast) || address.IsIPv6Multicast || address.IsIPv6LinkLocal)
        {
            return false;
        }
        return address.GetAddressBytes().Length != 4 || address.GetAddressBytes()[0] < 224;
    }

    /// @brief 数字・IP・アスタリスクだけを解釈し、Windowsの表示言語には依存しない。
    internal static MapTraceResult Parse(string output, IPAddress target, DateTimeOffset at, int exitCode)
    {
        var hops = new List<MapTraceHop>();
        foreach (string line in output.Split('\n'))
        {
            var parts = line.Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int hop) ||
                hop != hops.Count + 1 || hop > MaxHops)
            {
                continue;
            }
            IPAddress? address = null;
            foreach (string item in parts.Skip(1))
            {
                if (TryLiteral(item.Trim('[', ']'), out var candidate))
                {
                    address = candidate;
                }
            }
            // 応答IPもタイムアウト印もない説明行を経路として取り込まない。
            if (address is not null || parts.Skip(1).Any(p => p == "*"))
            {
                hops.Add(new(hop, address));
            }
        }
        bool reached = hops.LastOrDefault()?.Address?.Equals(target) == true;
        return new(at, hops.ToArray(), reached, hops.Count == 0 || exitCode != 0 && !reached);
    }
}
