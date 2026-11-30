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
        using var process = Process.Start(StartInfo(ResolveExecutable(executable), left, right)) ??
            throw new IOException("WinMergeを起動できません。");
    }

    internal static ProcessStartInfo StartInfo(string executable, string left, string right)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable)! };
        // 個別の引数で渡し、両側を書き込み禁止にする。比較先をWinMergeの履歴にも追加しない。
        foreach (var arg in new[] { "/wl", "/wr", "/u", left, right })
        {
            info.ArgumentList.Add(arg);
        }
        return info;
    }
}
