using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace ShareFileWatch;

/// @brief 取得を続ける上限と、Pktmonへ渡せる一組のフィルター条件。
internal sealed record PacketCaptureOptions(int? Minutes = 15, int? SizeMiB = 512, string Address = "", int? Port = null, string Protocol = "")
{
    internal const long MiB = 1024L * 1024;
    internal const long FreeSpaceReserve = 512 * MiB;
    internal static readonly string[] Protocols = ["", "TCP", "UDP", "ICMP", "ICMPv6"];
    internal bool HasFilters => Address.Length != 0 || Port is not null || Protocol.Length != 0;
    internal long? SizeBytes => SizeMiB * MiB;
    internal long RequiredFreeSpace => FreeSpaceReserve + (SizeBytes ?? 0);

    internal static PacketCaptureOptions Parse(string minutes, string size, string address, string port, string protocol)
    {
        int? min = ParseLimit(minutes, 1, 240, "取得時間は1～240分、上限なしの場合は空欄にしてください。");
        int? mib = ParseLimit(size, 64, 8192, "保存容量は64～8192 MiB、上限なしの場合は空欄にしてください。");
        int? portNumber = null;
        if (!string.IsNullOrWhiteSpace(port))
        {
            if (!int.TryParse(port.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number is < 1 or > 65535)
            {
                throw new ArgumentException("ポートは1～65535で指定してください。");
            }
            portNumber = number;
        }
        if (!Protocols.Contains(protocol) || (portNumber is not null && protocol is "ICMP" or "ICMPv6"))
        {
            throw new ArgumentException("ポートを指定できるのはTCP・UDP、またはプロトコル指定なしの場合です。");
        }
        return new(min, mib, NormalizeAddress(address), portNumber, protocol);
    }

    private static int? ParseLimit(string input, int minimum, int maximum, string message)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        if (!int.TryParse(input.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) ||
            value < minimum || value > maximum)
        {
            throw new ArgumentException(message);
        }
        return value;
    }

    private static string NormalizeAddress(string input)
    {
        var value = input.Trim();
        if (value.Length == 0)
        {
            return "";
        }
        var parts = value.Split('/');
        if (parts.Length > 2 || parts[0].Contains('%') || !IPAddress.TryParse(parts[0], out var ip) ||
            (ip.AddressFamily == AddressFamily.InterNetwork && parts[0] != ip.ToString()))
        {
            throw new ArgumentException("IP欄にはIPv4、IPv6、またはCIDRを指定してください。");
        }
        if (parts.Length == 1)
        {
            return ip.ToString();
        }
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int prefix) ||
            prefix < 0 || prefix > (ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128))
        {
            throw new ArgumentException("CIDRのプレフィックス長が無効です。");
        }
        return ip + "/" + prefix.ToString(CultureInfo.InvariantCulture);
    }

    internal PacketCaptureOptions Validate() => Parse(Minutes?.ToString(CultureInfo.InvariantCulture) ?? "",
        SizeMiB?.ToString(CultureInfo.InvariantCulture) ?? "", Address ?? "", Port?.ToString(CultureInfo.InvariantCulture) ?? "", Protocol ?? "");

    internal string? StopReason(TimeSpan elapsed, long used, long free) =>
        Minutes is { } minutes && elapsed >= TimeSpan.FromMinutes(minutes) ? $"取得時間の上限（{Minutes}分）で停止しました。停止以降は未取得です。" :
        SizeBytes is { } limit && used >= limit ? $"保存容量の上限（{SizeMiB} MiB目安）で停止しました。停止以降は未取得です。" :
        free < FreeSpaceReserve ? "ディスクの空き容量不足で停止しました。停止以降は未取得です。" : null;
}
