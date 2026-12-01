using System.Net;

namespace ShareFileWatch;

/// @brief Windows標準の経路調査を1宛先だけ実行する。DNS解決やシェル経由の起動はしない。
internal static class WindowsMapTrace
{
    internal static async Task<MapTraceResult> Probe(IPAddress target, CancellationToken stop)
    {
        if (!MapRouteTrace.CanProbe(target))
        {
            throw new InvalidOperationException("このアドレスは経路調査の宛先にできません。");
        }
        var exe = Path.Combine(Environment.SystemDirectory, "tracert.exe");
        var family = target.GetAddressBytes().Length == 4 ? "-4" : "-6";
        var command = new ProcessCommand(exe, ["-d", "-h", MapRouteTrace.MaxHops.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-w", "350", family, target.ToString()]);
        var result = await WindowsCommandRunner.Shared.RunAsync(command, TimeSpan.FromSeconds(22), stop, maxOutputCharacters: 32 * 1024)
            .ConfigureAwait(false);
        return MapRouteTrace.Parse(result.StandardOutput, target, DateTimeOffset.Now, result.ExitCode);
    }
}
