using System.Net;

namespace ShareFileWatch;

/// @brief メニューで指定された IP リテラル1件への手動診断を実行する。
internal static class WindowsMapManualProbe
{
    internal static bool CanProbe(IPAddress address) =>
        IPAddress.IsLoopback(address) || MapRouteTrace.CanProbe(address);

    internal static ProcessCommand Command(IPAddress address, bool trace)
    {
        if (!CanProbe(address))
        {
            throw new ArgumentException("このIPアドレスは手動診断の宛先にできません。", nameof(address));
        }
        string family = address.GetAddressBytes().Length == 4 ? "-4" : "-6";
        return trace
            ? new(Path.Combine(Environment.SystemDirectory, "tracert.exe"),
                ["-d", "-h", "16", "-w", "350", family, address.ToString()])
            : new(Path.Combine(Environment.SystemDirectory, "ping.exe"),
                [family, "-n", "3", "-w", "1000", address.ToString()]);
    }

    internal static Task<CommandResult> Run(IPAddress address, bool trace, CancellationToken token) =>
        WindowsCommandRunner.Shared.RunAsync(Command(address, trace),
            TimeSpan.FromSeconds(trace ? 24 : 8), token, maxOutputCharacters: 16 * 1024);
}
