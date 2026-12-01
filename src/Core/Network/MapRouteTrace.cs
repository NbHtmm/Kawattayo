using System.Globalization;
using System.Net;

namespace ShareFileWatch;

/// @brief tracertが返した調査結果。既存のTCP/UDP接続や通過の事実とは別の情報。
internal sealed record MapTraceResult(DateTimeOffset At, MapTraceHop[] Hops, bool Reached, bool Failed = false);
internal sealed record MapTraceHop(int Number, IPAddress? Address);

internal static class MapRouteTrace
{
    internal const int MaxHops = 16;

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


    /// @brief 宛先にならない特殊アドレスだけ除外する。LANや公開IPを個別に登録する必要はない。
    internal static bool CanProbe(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            address.Equals(IPAddress.Broadcast) || address.IsIPv6Multicast || address.IsIPv6LinkLocal && address.ScopeId == 0)
        {
            return false;
        }
        return address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
            address.GetAddressBytes()[0] < 224;
    }

    /// @brief 未調査を優先し、次に最も古い結果から更新する。時刻はシステム時計の変更に左右されない。
    internal static IPAddress? NextTarget(IEnumerable<IPAddress> visible, Func<IPAddress, long?> lastCompleted,
        long now, int refreshSeconds)
    {
        IPAddress? candidate = null;
        long oldest = long.MaxValue;
        foreach (var ip in visible.Where(CanProbe).Distinct())
        {
            if (lastCompleted(ip) is not { } completed) return ip;
            if (completed < oldest && now - completed >= refreshSeconds * 1000L)
            {
                candidate = ip;
                oldest = completed;
            }
        }
        return candidate;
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
