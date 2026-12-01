# The fixture samples rendered pixels from its own windows, not the desktop.
function Invoke-SctCommonAppearance([string]$Package,[string]$Work) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
    [void][IO.Directory]::CreateDirectory($Work)
    $app = Join-Path $Work 'app'
    [IO.Compression.ZipFile]::ExtractToDirectory($Package,$app)
    $exe = Join-Path $app 'かわったよ.exe'
    $config = Join-Path $app 'settings.json'
    [IO.File]::WriteAllText($config,'{"Version":1,"KeepInTray":false,"Items":[],"DarkMode":false,"CollectorDarkMode":true}')
    Add-SctAppearanceCaptureType
    $p = Start-SctUnreadApp $exe
    try {
        $main = Wait-SctUi 'monitor window' { Get-SctMonitorWindow $p }
        $settings = Open-SctPreferenceWindow $main $p
        $targets = Open-SctTargetsWindow $main $p
        Invoke-SctUiButton $main '履歴'
        $history = Wait-SctUi 'history window' { Get-SctOwnedWindow $p.Id 'かわったよ | 変更履歴' }
        Invoke-SctUiButton $main 'ヘルプ…'
        $helpWindow = Wait-SctUi 'help window' { Get-SctOwnedWindow $p.Id 'かわったよ | ヘルプ' }
        Invoke-SctUiButton $main 'ツール ▾'
        Invoke-TrialMenuItem $p.Id '差分収集…'
        $collector = Wait-SctCollector $p 0
        Invoke-SctUiButton $collector 'チェックポイント管理…'
        $restore = Wait-SctUi 'restore window' { Get-SctOwnedWindow $p.Id 'かわったよ | チェックポイント管理' }
        Invoke-SctUiButton $main 'ツール ▾'
        Invoke-TrialMenuItem $p.Id '試験ワークスペース'
        $trial = Wait-SctUi 'trial window' { Get-SctOwnedWindow $p.Id 'かわったよ | 試験ワークスペース' }

        $common = Open-SctCommonSettings $collector $p
        Invoke-SctUiButton $trial '共通設定…'
        $same = Wait-SctUi 'the shared dialog' { Get-SctOwnedWindow $p.Id 'かわったよ | 共通設定' }
        if ($common.Current.NativeWindowHandle -ne $same.Current.NativeWindowHandle) { throw 'Shared settings opened a duplicate dialog.' }
        $windows = @($main,$settings,$targets,$history,$helpWindow,$collector,$restore,$trial,$common)
        Assert-SctAppearance $p.Id $windows '#F5F6F8'
        $toggle = (Get-SctUiLabel $common 'ダークモード').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        $toggle.Toggle()
        Assert-SctAppearance $p.Id $windows '#20242B'

        Invoke-SctUiButton $collector '設定…'
        $local = Wait-SctUi 'collector settings in dark mode' { Get-SctOwnedWindow $p.Id '差分収集 | 設定' }
        Assert-SctAppearance $p.Id @($local) '#20242B'
        $toggle.Toggle()
        Assert-SctAppearance $p.Id ($windows + @($local)) '#F5F6F8'
        $toggle.Toggle()
        [void](Wait-SctUi 'dark mode preference saved' {
            try { ([IO.File]::ReadAllText($config) | ConvertFrom-Json).DarkMode }
            catch { $false } # An atomic settings update can temporarily hold the file.
        })
        $local.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        $common.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        $restore.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        $trial.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        $collector.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        [void](Wait-SctUi 'tool windows closed before restart' {
            !(Get-SctOwnedWindow $p.Id 'かわったよ · 差分収集') -and !(Get-SctOwnedWindow $p.Id 'かわったよ | 試験ワークスペース')
        })
        foreach ($child in @($settings,$targets,$history,$helpWindow)) {
            $child.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        }
        Invoke-SctUiButton $main '閉じる'
        if (!$p.WaitForExit(7000) -or $p.ExitCode -ne 0) { throw 'Cannot restart the fixture safely.' }
    } finally { Stop-SctPreferenceFixture $p }

    $p = Start-SctUnreadApp $exe
    try {
        $main = Wait-SctUi 'monitor after restart' { Get-SctMonitorWindow $p }
        Assert-SctAppearance $p.Id @($main) '#20242B'
    } finally { Stop-SctPreferenceFixture $p }
    # Copy only after the process has exited. Use the same packaged executable from the relocated path.
    $mapConfig = Join-Path $app 'communication-map.json'
    [IO.File]::WriteAllText($mapConfig,'{"Aliases":{},"Groups":{},"Display":{"ShowUdp":false,"TraceVisibleHosts":false}}')
    $relocated = Join-Path $Work 'relocated-app'
    Copy-Item -LiteralPath ([IO.Path]::GetDirectoryName($exe)) -Destination $relocated -Recurse
    $relocatedExe = Join-Path $relocated ([IO.Path]::GetFileName($exe))
    $p = Start-SctUnreadApp $relocatedExe
    try {
        $main = Wait-SctUi 'monitor in relocated folder' { Get-SctMonitorWindow $p }
        Assert-SctAppearance $p.Id @($main) '#20242B'
        Invoke-SctUiButton $main 'ツール ▾'
        Invoke-TrialMenuItem $p.Id '通信マップ'
        $map = Wait-SctUi 'communication map in relocated folder' { Get-SctOwnedWindow $p.Id 'かわったよ | 通信マップ' }
        $udp = (Get-SctUiLabel $map 'UDP').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        if ($udp.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off) { throw 'Relocated map did not read its portable settings.' }
        $map.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        $relocatedLog = Join-Path $relocated 'logs/app.log'
        $expected = ' pid=' + $p.Id + ' desktop.start'
        [void](Wait-SctUi 'relocated app log' {
            try { [IO.File]::ReadAllText($relocatedLog).Contains($expected) }
            catch { $false }
        })
        Invoke-SctUiButton $main '閉じる'
        if (!$p.WaitForExit(7000) -or $p.ExitCode -ne 0) { throw 'Cannot close relocated fixture.' }
    } finally { Stop-SctPreferenceFixture $p }
    [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'),'PASS common appearance in nine open windows, after restart, and after relocation; new logs also stay in the relocated folder.')
}

function Assert-SctAppearance([int]$ProcessId,$Windows,[string]$Color) {
    foreach ($window in $Windows) {
        [void](Wait-SctUi "$Color on $($window.Current.Name)" {
            $handle = [IntPtr]$window.Current.NativeWindowHandle
            $owner = 0
            $box = [SctAppearanceNative+Rect]::new()
            if (![SctAppearanceNative]::GetWindowThreadProcessId($handle,[ref]$owner) -or $owner -ne $ProcessId -or
                ![SctAppearanceNative]::GetWindowRect($handle,[ref]$box)) { return }
            $bitmap = [Drawing.Bitmap]::new(($box.Right - $box.Left),($box.Bottom - $box.Top))
            $graphics = [Drawing.Graphics]::FromImage($bitmap)
            try {
                $dc = $graphics.GetHdc()
                try { if (![SctAppearanceNative]::PrintWindow($handle,$dc,2)) { return } }
                finally { $graphics.ReleaseHdc($dc) }
                $wanted = [Drawing.ColorTranslator]::FromHtml($Color).ToArgb()
                $matches = 0
                for ($x=20; $x -lt [Math]::Min(390,$bitmap.Width-10); $x+=4) {
                    for ($y=12; $y -lt 29; $y+=3) {
                        if ($bitmap.GetPixel($x,$y).ToArgb() -eq $wanted -and ++$matches -ge 30) { return $true }
                    }
                }
            } finally { $graphics.Dispose(); $bitmap.Dispose() }
        })
    }
}

function Add-SctAppearanceCaptureType {
    if ('SctAppearanceNative' -as [type]) { return }
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class SctAppearanceNative
{
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr w, out Rect box);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr w, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr w, out int pid);
}
"@
}
