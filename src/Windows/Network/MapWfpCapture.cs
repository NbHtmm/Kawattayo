using System.ComponentModel;
using System.Text;
using Microsoft.Win32;

namespace ShareFileWatch;

/// @brief Windows 標準の WFP プロバイダーでループバックの ETL 原本を記録する。
internal static class MapWfpCapture
{
    internal const string FileName = "packets-wfp.etl";
    private const string Setup = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; " +
        "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); ";

    /// @brief WFP 採取の部品がこの Windows にないとき、画面に出す文言を返す。使えるときは null。
    internal static string? UnavailableReason() => UnavailableReason(
        File.Exists(Path.Combine(Environment.SystemDirectory, "drivers", "wfpcapture.sys")), ProviderRegistered());

    internal static string? UnavailableReason(bool driver, bool provider) =>
        // どちらか一方でも見つかれば開始を試せる。両方ない Windows では採取を開始できない。
        driver || provider ? null :
            "この Windows には Windows WFP の採取機能（ドライバーとイベントプロバイダー）が入っていないため使えません。別の取得方法を選んでください。";

    private static bool ProviderRegistered()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\WINEVT\Publishers\{c22d1b14-c242-49de-9f17-1d76b8b9c458}");
            return key is not null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // 登録を調べられないだけでは、使えないと断定しない。
            return true;
        }
    }

    internal static async Task<MapCommandCapture> Start(ICommandRunner runner, string directory,
        PacketCaptureOptions options, bool owners)
    {
        Directory.CreateDirectory(directory);
        string name = "Kawattayo-WFP-" + Guid.NewGuid().ToString("N");
        string file = Path.GetFullPath(Path.Combine(directory, FileName));
        if (owners)
        {
            MapReplayProcessSnapshot.TrySave(directory);
        }
        try
        {
            await Run(runner, "開始", BuildStart(name, file, owners)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or Win32Exception or TimeoutException or UnauthorizedAccessException)
        {
            // タイムアウト後も、この実行で発行した一意のセッション名以外は触らない。
            try
            {
                await Run(runner, "後片付け", BuildStop(name)).ConfigureAwait(false);
            }
            catch (Exception cleanup) when (cleanup is IOException or Win32Exception or TimeoutException or UnauthorizedAccessException)
            {
                AppLog.Failure("map.capture.wfp.cleanup_failed", cleanup);
                throw new IOException(error.Message + Environment.NewLine + "WFP セッションの後片付けにも失敗しました。", error);
            }
            throw;
        }
        return new(MapCaptureSelection.Label(MapCaptureMethod.Wfp), true, file, options,
            () => Run(runner, "停止", BuildStop(name)), canReplay: false);
    }

    internal static string BuildStart(string name, string file, bool owners)
    {
        string session = Quote(name);
        string providers = owners
            ? $"Add-NetEventProvider -Name Microsoft-Windows-Kernel-Network -SessionName {session} -MatchAnyKeyword 0x30 -Level 4 | Out-Null; " +
              $"Add-NetEventProvider -Name Microsoft-Windows-Kernel-Process -SessionName {session} -MatchAnyKeyword 0x10 -Level 4 | Out-Null; "
            : "";
        // 受信側だけを記録し、同一ループバックパケットの送信側との重複を避ける。
        return $"New-NetEventSession -Name {session} -CaptureMode SaveToFile -LocalFilePath {Quote(file)} -MaxFileSize 0 | Out-Null; " +
            $"Add-NetEventWFPCaptureProvider -SessionName {session} -Level 5 -CaptureLayerSet IPv4Inbound,IPv6Inbound -IPAddresses '127.0.0.1','::1' | Out-Null; " +
            providers + $"Start-NetEventSession -Name {session} | Out-Null";
    }

    internal static string BuildStop(string name)
    {
        string session = Quote(name);
        return $"$session = Get-NetEventSession | Where-Object {{ $_.Name -ceq {session} }}; " +
            $"if ($session) {{ try {{ if ([string]$session.SessionStatus -in @('Running','0')) {{ Stop-NetEventSession -Name {session} | Out-Null }} }} " +
            $"finally {{ Remove-NetEventSession -Name {session} -Confirm:$false | Out-Null }} }}";
    }

    private static string Quote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// @brief Windows PowerShell の進捗と構造化出力を出さず、原因のコマンド・例外・エラーIDを平文で返す。
    internal static string DiagnosticScript(string script) => Setup + "try { " + script +
        " } catch { $command = $_.InvocationInfo.MyCommand.Name; " +
        "[Console]::Error.WriteLine(('{0}: {1} [{2}]' -f $command, $_.Exception.Message, $_.FullyQualifiedErrorId)); exit 1 }";

    private static async Task Run(ICommandRunner runner, string phase, string script)
    {
        // UTF-16LE の EncodedCommand を使い、パス内の日本語や空白を別引数として解釈させない。
        string command = Convert.ToBase64String(Encoding.Unicode.GetBytes(DiagnosticScript(script)));
        string exe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var result = await runner.RunAsync(new(exe, ["-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-EncodedCommand", command],
            Environment.SystemDirectory, OutputEncoding: Encoding.UTF8, ErrorEncoding: Encoding.UTF8),
            TimeSpan.FromSeconds(45), CancellationToken.None, maxOutputCharacters: 8192).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            string message = (result.StandardError + Environment.NewLine + result.StandardOutput).Trim();
            throw new IOException($"Windows WFP の{phase}に失敗しました。管理者権限・Windows の対応状況・既存の記録を確認してください。{Environment.NewLine}{message}");
        }
    }
}
