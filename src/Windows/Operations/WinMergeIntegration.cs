using System.Diagnostics;

namespace ShareFileWatch;

/// @brief ファイル比較を登録済みのWinMergeに読み取り専用で渡す。
internal static class WinMergeIntegration
{
    internal static string ResolveExecutable(string raw)
    {
        var path = Checkpoints.NormalizeTarget(raw);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !new[] { "WinMergeU.exe", "WinMerge.exe" }.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase) ||
            !File.Exists(path))
        {
            throw new ArgumentException("このPCにある WinMergeU.exe または WinMerge.exe を選んでください。");
        }
        return path;
    }

    internal static void Open(string executable, string left, string right)
    {
        WindowsCommandRunner.Shared.Launch(Command(ResolveExecutable(executable), left, right));
    }

    internal static ProcessStartInfo StartInfo(string executable, string left, string right) =>
        WindowsCommandRunner.StartInfo(Command(executable, left, right), capture: false, hideWindow: false);

    // 両側を書き込み禁止にし、比較先をWinMergeの履歴にも追加しない。
    private static ProcessCommand Command(string exe, string left, string right) =>
        new(exe, ["/wl", "/wr", "/u", left, right], Path.GetDirectoryName(exe));
}
