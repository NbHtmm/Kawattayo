namespace ShareFileWatch;

/// @brief よく使うシステムポートの表示名。本文の解析結果ではなく、運用時の目安として使う。
internal static class MapPortNames
{
    internal static string? Resolve(string transport, int port) => (transport, port) switch
    {
        ("TCP", 20) => "FTP データ",
        ("TCP", 21) => "FTP",
        ("TCP", 22) => "SSH",
        ("TCP", 23) => "Telnet",
        ("TCP", 25) => "SMTP",
        ("TCP" or "UDP", 53) => "DNS",
        ("UDP", 67 or 68) => "DHCP",
        ("UDP", 69) => "TFTP",
        ("TCP", 80) => "HTTP",
        ("TCP" or "UDP", 88) => "Kerberos",
        ("TCP", 110) => "POP3",
        ("UDP", 123) => "NTP",
        ("TCP", 135) => "MS RPC",
        ("UDP", 137 or 138) => "NetBIOS",
        ("TCP", 139) => "NetBIOS",
        ("TCP", 143) => "IMAP",
        ("UDP", 161) => "SNMP",
        ("UDP", 162) => "SNMP Trap",
        ("TCP", 179) => "BGP",
        ("TCP" or "UDP", 389) => "LDAP",
        ("TCP" or "UDP", 443) => "HTTPS",
        ("TCP", 445) => "SMB",
        ("UDP", 500) => "IKE",
        ("UDP", 514) => "Syslog",
        ("UDP", 546 or 547) => "DHCPv6",
        ("TCP", 587) => "SMTP Submission",
        ("TCP", 636) => "LDAPS",
        ("TCP", 853) => "DNS over TLS",
        ("UDP", 853) => "DNS over QUIC",
        ("TCP", 993) => "IMAPS",
        ("TCP", 995) => "POP3S",
        _ => null
    };

    /// @brief アドレスの表記を保ち、既知ポートだけに候補名を連結する。
    internal static string Describe(MapPin pin) => Resolve(pin.Protocol, pin.Endpoint.Port) is { } name
        ? pin.Key + " · " + name + "（候補）" : pin.Key;
}
