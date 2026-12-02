using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace ShareFileWatch;

/// @brief 双方向の通信をIP・ポートの対応込みで表す。未特定の通信を広いフィルターへ置き換えない。
internal sealed class PacketCaptureFlow
{
    private PacketCaptureFlow(IPEndPoint left, IPEndPoint? right, string protocol)
    {
        LeftAddress = left.Address.ToString();
        RightAddress = right?.Address.ToString() ?? "";
        LeftPort = left.Port.ToString(CultureInfo.InvariantCulture);
        RightPort = right?.Port.ToString(CultureInfo.InvariantCulture) ?? "";
        Protocol = protocol;
        IpField = left.AddressFamily == AddressFamily.InterNetwork ? "ip" : "ipv6";
    }

    internal string LeftAddress { get; }
    internal string RightAddress { get; }
    internal string LeftPort { get; }
    internal string RightPort { get; }
    internal string Protocol { get; }
    internal bool IsEndpointOnly => RightAddress.Length == 0;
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

    internal static PacketCaptureFlow? CreateEndpoint(IPEndPoint endpoint, string protocol)
    {
        endpoint = Normalize(endpoint);
        return (protocol is "TCP" or "UDP") && endpoint.Port > 0 && !IsAny(endpoint.Address)
            ? new(endpoint, null, protocol)
            : null;
    }

    /// @brief EXEパスが一致する全プロセスについて、取得時点に識別できるソケットを抽出する。
    internal static PacketCaptureFlow[] ProcessEndpoints(MapSnapshot snapshot, string executable)
    {
        if (snapshot.Incomplete || string.IsNullOrWhiteSpace(executable)) return [];
        var pids = snapshot.Processes.Values.Where(process => process.Started > 0 &&
            string.Equals(process.Path, executable, StringComparison.OrdinalIgnoreCase)).Select(process => process.Pid).ToHashSet();
        var sockets = snapshot.Sockets.Select(socket => socket with { Local = Normalize(socket.Local) })
            .Where(socket => socket.Local.Port > 0 && (socket.Protocol is "TCP" or "UDP")).ToArray();
        var other = sockets.Where(socket => !pids.Contains(socket.Pid))
            .ToLookup(socket => (socket.Protocol, socket.Local.Port));
        var addresses = snapshot.LocalAddresses.Select(ip => Normalize(new(ip, 0)).Address)
            .Where(ip => !IsAny(ip)).Distinct().ToLookup(ip => ip.AddressFamily);
        return sockets.Where(socket => pids.Contains(socket.Pid))
            .SelectMany(socket => IsAny(socket.Local.Address) ? addresses[socket.Local.AddressFamily]
                .Select(ip => new IPEndPoint(ip, socket.Local.Port)) : [socket.Local],
                (socket, endpoint) => (socket.Protocol, Endpoint: endpoint))
            .Where(target => !other[(target.Protocol, target.Endpoint.Port)]
                .Any(socket => CouldOwnAddress(socket.Local.Address, target.Endpoint.Address)))
            .Select(target => CreateEndpoint(target.Endpoint, target.Protocol))
            .OfType<PacketCaptureFlow>().DistinctBy(flow => flow.Key)
            .OrderBy(flow => flow.LeftAddress, StringComparer.Ordinal)
            .ThenBy(flow => flow.Protocol, StringComparer.Ordinal)
            .ThenBy(flow => int.Parse(flow.LeftPort, CultureInfo.InvariantCulture)).ToArray();
    }

    // IPv6の全アドレス待受けはデュアルスタックの場合がある。OS一覧から区別できないためIPv4候補も共有扱いにする。
    private static bool CouldOwnAddress(IPAddress bound, IPAddress target) =>
        bound.Equals(target) || bound.Equals(IPAddress.IPv6Any) ||
        (bound.Equals(IPAddress.Any) && target.AddressFamily == AddressFamily.InterNetwork);

    private static bool IsAny(IPAddress ip) => ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any);
    private static IPEndPoint Normalize(IPEndPoint endpoint)
    {
        var ip = endpoint.Address;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        // スコープIDはPC内のインターフェース識別子であり、パケットのIPアドレスには含まれない。
        else if (ip.AddressFamily == AddressFamily.InterNetworkV6) ip = new IPAddress(ip.GetAddressBytes());
        return new(ip, endpoint.Port);
    }

    public override string ToString() => IsEndpointOnly
        ? $"{Protocol}  {Format(LeftAddress, LeftPort)}（相手を限定しない）"
        : $"{Protocol}  {Format(LeftAddress, LeftPort)} ↔ {Format(RightAddress, RightPort)}";

    internal string DisplayFilter()
    {
        string p = Protocol.ToLowerInvariant();
        if (IsEndpointOnly)
            return $"({IpField}.src == {LeftAddress} && {p}.srcport == {LeftPort}) || " +
                $"({IpField}.dst == {LeftAddress} && {p}.dstport == {LeftPort})";
        return $"({IpField}.src == {LeftAddress} && {IpField}.dst == {RightAddress} && {p}.srcport == {LeftPort} && {p}.dstport == {RightPort}) || " +
            $"({IpField}.src == {RightAddress} && {IpField}.dst == {LeftAddress} && {p}.srcport == {RightPort} && {p}.dstport == {LeftPort})";
    }

    internal string CaptureFilter()
    {
        string prefix = $"{(IpField == "ip" ? "ip" : "ip6")} and {Protocol.ToLowerInvariant()} and ";
        if (IsEndpointOnly)
            return prefix + $"((src host {LeftAddress} and src port {LeftPort}) or (dst host {LeftAddress} and dst port {LeftPort}))";
        return prefix + $"((src host {LeftAddress} and src port {LeftPort} and dst host {RightAddress} and dst port {RightPort}) or " +
            $"(src host {RightAddress} and src port {RightPort} and dst host {LeftAddress} and dst port {LeftPort}))";
    }

    // 両方向を同じ接続とみなし、線や集約が異なっても同じ条件を重複登録しない。
    internal string Key
    {
        get
        {
            string left = Format(LeftAddress, LeftPort);
            if (IsEndpointOnly) return $"{Protocol}|{left}";
            string right = Format(RightAddress, RightPort);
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
