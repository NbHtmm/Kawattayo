using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace ShareFileWatch;

/// @brief 双方向の通信をIP・ポートの対応込みで表す。未特定の通信を広いフィルターへ置き換えない。
internal sealed class PacketCaptureFlow
{
    private PacketCaptureFlow(IPEndPoint left, IPEndPoint right, string protocol)
    {
        LeftAddress = left.Address.ToString();
        RightAddress = right.Address.ToString();
        LeftPort = left.Port.ToString(CultureInfo.InvariantCulture);
        RightPort = right.Port.ToString(CultureInfo.InvariantCulture);
        Protocol = protocol;
        IpField = left.AddressFamily == AddressFamily.InterNetwork ? "ip" : "ipv6";
    }

    internal string LeftAddress { get; }
    internal string RightAddress { get; }
    internal string LeftPort { get; }
    internal string RightPort { get; }
    internal string Protocol { get; }
    private string IpField { get; }

    internal static PacketCaptureFlow? Create(IPEndPoint left, IPEndPoint right, string protocol)
    {
        left = Normalize(left);
        right = Normalize(right);
        if (protocol is not ("TCP" or "UDP") || left.AddressFamily != right.AddressFamily ||
            left.Port == 0 || right.Port == 0 || IsAny(left.Address) || IsAny(right.Address))
            return null;
        return new(left, right, protocol);
    }

    private static bool IsAny(IPAddress ip) => ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any);
    private static IPEndPoint Normalize(IPEndPoint endpoint)
    {
        var ip = endpoint.Address;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        // スコープIDはPC内のインターフェース識別子であり、パケットのIPアドレスには含まれない。
        else if (ip.AddressFamily == AddressFamily.InterNetworkV6) ip = new IPAddress(ip.GetAddressBytes());
        return new(ip, endpoint.Port);
    }

    public override string ToString() => $"{Protocol}  {Format(LeftAddress, LeftPort)} ↔ {Format(RightAddress, RightPort)}";

    internal string DisplayFilter()
    {
        string p = Protocol.ToLowerInvariant();
        return $"({IpField}.src == {LeftAddress} && {IpField}.dst == {RightAddress} && {p}.srcport == {LeftPort} && {p}.dstport == {RightPort}) || " +
            $"({IpField}.src == {RightAddress} && {IpField}.dst == {LeftAddress} && {p}.srcport == {RightPort} && {p}.dstport == {LeftPort})";
    }

    internal string CaptureFilter() =>
        $"{(IpField == "ip" ? "ip" : "ip6")} and {Protocol.ToLowerInvariant()} and " +
        $"((src host {LeftAddress} and src port {LeftPort} and dst host {RightAddress} and dst port {RightPort}) or " +
        $"(src host {RightAddress} and src port {RightPort} and dst host {LeftAddress} and dst port {LeftPort}))";

    // 両方向を同じ接続とみなし、線や集約が異なっても同じ条件を重複登録しない。
    internal string Key
    {
        get
        {
            string left = Format(LeftAddress, LeftPort), right = Format(RightAddress, RightPort);
            return string.CompareOrdinal(left, right) <= 0 ? $"{Protocol}|{left}|{right}" : $"{Protocol}|{right}|{left}";
        }
    }

    internal static string Combine(IReadOnlyList<PacketCaptureFlow> flows, bool live)
    {
        if (flows.Count == 0) throw new ArgumentException("取得する通信が選択されていません。", nameof(flows));
        return string.Join(live ? " or " : " || ", flows.DistinctBy(f => f.Key)
            .Select(f => $"({(live ? f.CaptureFilter() : f.DisplayFilter())})"));
    }

    private string Format(string ip, string port) => IpField == "ip" ? $"{ip}:{port}" : $"[{ip}]:{port}";
}
