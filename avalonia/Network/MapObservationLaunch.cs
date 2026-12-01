using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;

namespace ShareFileWatch;

/// @brief 昇格するのは通信マップだけ。監視・フック・共有ファイル操作は既存プロセスに残す。
internal sealed record MapObservationLaunch(bool Automatic, int Pid, long Started, bool Dark, string Group = "")
{
    internal const string Switch = "--map-observation-window";
    internal const int Cancelled = 1223;

    internal static bool TryParse(string[] args, out MapObservationLaunch? request)
    {
        request = null;
        if (args is not [Switch, var mode, var rawPid, var rawStart, var theme, var group] ||
            mode is not ("auto" or "manual") || theme is not ("dark" or "light") ||
            (group.Length > 41 || !group.StartsWith('=')) ||
            !int.TryParse(rawPid, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) ||
            !long.TryParse(rawStart, NumberStyles.None, CultureInfo.InvariantCulture, out long started) ||
            (pid == 0) != (started == 0) || mode == "manual" && pid == 0)
        {
            return false;
        }
        request = new(mode == "auto", pid, started, theme == "dark", group[1..]);
        return true;
    }

    internal string[] Arguments() => [Switch, Automatic ? "auto" : "manual",
        Pid.ToString(CultureInfo.InvariantCulture), Started.ToString(CultureInfo.InvariantCulture), Dark ? "dark" : "light", "=" + Group];

    internal static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal void RequestElevation()
    {
        string? exe = Environment.ProcessPath;
        if (exe is null || string.Equals(Path.GetFileName(exe), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("管理者権限で開くには、配布されたEXEから起動してください。");
        }
        // 実行中のアプリ自身と固定形式の引数だけを Windows の UAC に渡す。
        var start = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory };
        foreach (string argument in Arguments())
        {
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start) ?? throw new IOException("通信マップを起動できませんでした。");
    }
}
