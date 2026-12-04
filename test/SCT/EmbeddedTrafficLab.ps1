# 軽量版には、開けない専用画面への入口を出さない。
function Assert-SctLightweightSimulatorMenu([string]$Package, [string]$Work) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    [IO.Compression.ZipFile]::ExtractToDirectory($Package, $Work)
    [IO.File]::WriteAllText((Join-Path $Work 'settings.json'), '{"Version":1,"KeepInTray":false,"Items":[]}')
    $process = Start-SctUnreadApp (Join-Path $Work 'かわったよ.exe')
    try {
        $monitor = Wait-SctUi 'lightweight monitor' { Get-SctMonitorWindow $process }
        Invoke-SctUiButton $monitor 'ツール ▾'
        $root = [Windows.Automation.AutomationElement]::RootElement
        [void](Get-SctMapControl $root '' '通信マップ' $process.Id)
        if (Find-SctMapControl $root '' '通信模擬' $process.Id) {
            throw 'The lightweight build shows an unavailable simulator.'
        }
    } finally {
        Stop-SctPreferenceFixture $process
    }
}

# 統合版の単体EXEだけを別フォルダーに置き、公開のツールメニューから通しで操作する。
function Invoke-SctEmbeddedTrafficLab([string]$Executable, [string]$Work) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    [void][IO.Directory]::CreateDirectory($Work)
    $fixture = Join-Path $Work 'かわったよ.exe'
    Copy-Item -LiteralPath $Executable -Destination $fixture
    [IO.File]::WriteAllText((Join-Path $Work 'settings.json'),
        '{"Version":1,"KeepInTray":false,"Items":[],"DarkMode":true}')
    $process = Start-SctUnreadApp $fixture
    $title = 'かわったよ | 通信模擬'
    try {
        $monitor = Wait-SctUi 'standalone integrated monitor' { Get-SctMonitorWindow $process }
        $open = {
            Invoke-SctUiButton $monitor 'ツール ▾'
            Invoke-TrialMenuItem $process.Id '通信模擬'
        }
        & $open
        $simulator = Wait-SctUi 'same-process simulator' { Get-SctOwnedWindow $process.Id $title }
        if ($simulator.Current.ProcessId -ne $process.Id) {
            throw 'The simulator editor is outside the main app process.'
        }
        $handle = $simulator.Current.NativeWindowHandle
        & $open
        $same = Get-SctOwnedWindow $process.Id $title
        if (!$same -or $same.Current.NativeWindowHandle -ne $handle -or !(Get-SctUiLabel $simulator 'サンプル ▾')) {
            throw 'Reopening the menu created a second editor or lost the existing controls.'
        }
        Invoke-SctUiButton $simulator '全ノード起動'
        [void](Wait-SctUi 'internal node workers running' { Get-SctUiLabel $simulator '●  セッション稼働中' })
        $nodes = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($process.Id) AND Name LIKE 'TrafficNode-%'")
        if ($nodes.Count -ne 3) { throw 'The sample should start exactly three communication nodes.' }
        Save-SctMapWindow $simulator $process.Id (Join-Path $Work 'embedded-trafficlab.png')
        $simulator.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        [void](Wait-SctUi 'simulator window closed' { !(Get-SctOwnedWindow $process.Id $title) })
        foreach ($worker in $nodes) {
            if (Get-Process -Id $worker.ProcessId -ErrorAction SilentlyContinue) {
                throw "The isolated test node did not exit: $($worker.ProcessId)."
            }
        }
        & $open
        $reopened = Wait-SctUi 'same-process simulator reopens' { Get-SctOwnedWindow $process.Id $title }
        $reopened.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'),
            'PASS: embedded simulator editor in the main process, three node workers, shutdown and reopen from a single EXE.')
    } finally {
        Stop-SctPreferenceFixture $process
    }
}
