. (Join-Path $PSScriptRoot 'NodeControlScenario.ps1')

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

# モーダル子画面を開く WinForms ボタンは、UI Automation の同期 Invoker を待たない。
function Invoke-SctTrafficLabDialogButton($window,[string]$Name,[int]$ProcessId) {
    if (!('SctTrafficLabButtonNative' -as [type])) {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class SctTrafficLabButtonNative
{
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder text, int capacity);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public static bool Click(IntPtr button, int expected)
    {
        GetWindowThreadProcessId(button, out int owner);
        var name = new StringBuilder(256);
        GetClassName(button, name, name.Capacity);
        var cls = name.ToString();
        return owner == expected && (cls == "Button" || cls.StartsWith("WindowsForms10.BUTTON.", StringComparison.OrdinalIgnoreCase))
            && PostMessage(button, 0x00F5, IntPtr.Zero, IntPtr.Zero);
    }
}
"@
    }
    [void](Wait-SctUi "invoke $Name" {
        $element = Get-SctUiLabel $window $Name
        if ($element -and $element.Current.IsEnabled) {
            [SctTrafficLabButtonNative]::Click([IntPtr]$element.Current.NativeWindowHandle, $ProcessId)
        }
    })
}

# 本体と配布用ノードを別フォルダーに置き、公開のツールメニューから通しで操作する。
function Invoke-SctEmbeddedTrafficLab([string]$Executable, [string]$Work, [string]$NodePackage) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    [void][IO.Directory]::CreateDirectory($Work)
    $fixture = Join-Path $Work 'かわったよ.exe'
    Copy-Item -LiteralPath $Executable -Destination $fixture
    if (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $Executable) 'TrafficNode.exe')) {
        throw 'TrafficNode must not ship inside the Kawattayo package.'
    }
    $installation = Join-Path $Work '別インストール'
    [IO.Compression.ZipFile]::ExtractToDirectory($NodePackage, $installation)
    $workerPath = Join-Path $installation 'TrafficNode.exe'
    [IO.File]::WriteAllText((Join-Path $Work 'settings.json'),
        '{"Version":1,"KeepInTray":false,"Items":[],"DarkMode":true}')
    $process = Start-SctUnreadApp $fixture
    $title = 'かわったよ | 通信模擬'
    $nodeHostPid = $null
    try {
        $monitor = Wait-SctUi 'standalone integrated monitor' { Get-SctMonitorWindow $process }
        $open = {
            Invoke-SctUiButton $monitor 'ツール ▾'
            Invoke-TrialMenuItem $process.Id '通信模擬'
        }
        & $open
        $missing = Wait-SctUi 'unregistered node is not launched' { Get-SctOwnedWindow $process.Id '通信模擬' }
        if (!(Get-SctUiLabel $missing '先に「共通設定 → 外部プログラム連携 → TrafficNode」で実行ファイルを登録してください。')) {
            throw 'The application did not explain how to link the separately installed node.'
        }
        Invoke-SctUiButton $missing '閉じる'
        $common = Open-SctCommonSettings $monitor $process
        $integration = Get-SctUiLabel $common '外部プログラム連携'
        $integration.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        [void](Wait-SctUi 'external node integration options' { Get-SctUiLabel $common 'GitHubからダウンロード' })
        if (!(Get-SctUiLabel $common 'GitHub Releases')) { throw 'The release page link is missing.' }
        Set-SctCollectorText $common 'TrafficNode実行ファイルのパス' $workerPath
        Invoke-SctUiButton $common 'TrafficNode設定を保存'
        [void](Wait-SctUi 'node integration saved' {
            try {
                $saved = [IO.File]::ReadAllText((Join-Path $Work 'settings.json')) | ConvertFrom-Json
                if ($saved.TrafficNodeExecutable -eq $workerPath) { $saved }
            } catch { }
        })
        $common.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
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
        $nodes = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($process.Id) AND Name='TrafficNode.exe'")
        if ($nodes.Count -ne 3 -or @($nodes | Where-Object { $_.ExecutablePath -ne $workerPath }).Count) {
            throw 'The sample should start all three nodes from the registered EXE.'
        }
        $profileRoot = Join-Path $Work 'traffic-node-sessions'
        $profiles = @(Get-ChildItem -LiteralPath $profileRoot -Recurse -File)
        if ($profiles.Count -ne 3 -or @($profiles | Where-Object Name -ne 'node.json').Count) {
            throw 'Each running node must have its own settings folder and no copied EXE.'
        }
        foreach ($profileFile in $profiles) {
            if (@($nodes | Where-Object { $_.CommandLine.Contains('--config-dir') -and $_.CommandLine.Contains($profileFile.DirectoryName) }).Count -ne 1) {
                throw 'The shared executable did not receive exactly one distinct folder per running node.'
            }
        }
        $nodeProfiles = @($profiles | ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName | ConvertFrom-Json })
        $senderProfile = $nodeProfiles | Where-Object Name -eq '送信側 A'
        if ($senderProfile.Destinations.Count -ne 2 -or @($senderProfile.Destinations | Where-Object Port -le 0).Count) {
            throw 'Live node.json did not contain resolved destinations.'
        }
        Save-SctMapWindow $simulator $process.Id (Join-Path $Work 'embedded-trafficlab.png')
        $portableZip = Join-Path $Work 'portable-node.zip'
        Invoke-SctTrafficLabDialogButton $simulator 'ノードを書き出す…' $process.Id
        $export = Wait-SctUi 'portable node export picker' { Get-SctOwnedWindow $process.Id '模擬ノードを保存' }
        Submit-SctNativePicker $export $process.Id $portableZip -SavePicker
        [void](Wait-SctUi 'portable node ZIP written' { Test-Path -LiteralPath $portableZip })
        $standalone = Join-Path $Work 'separate-machine-fixture'
        [IO.Compression.ZipFile]::ExtractToDirectory($portableZip, $standalone)
        $nodeConfig = Join-Path $standalone 'node.json'
        $exported = Get-Content -Raw -LiteralPath $nodeConfig | ConvertFrom-Json
        if ($exported.Name -ne '送信側 A' -or $exported.Destinations.Count -ne 2 -or
            (Get-FileHash (Join-Path $standalone 'TrafficNode.exe')).Hash -ne (Get-FileHash $workerPath).Hash) {
            throw 'The exported bundle lost endpoints or changed the worker bytes.'
        }
        $simulator.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        [void](Wait-SctUi 'simulator window closed' { !(Get-SctOwnedWindow $process.Id $title) })
        foreach ($worker in $nodes) {
            if (Get-Process -Id $worker.ProcessId -ErrorAction SilentlyContinue) {
                throw "The isolated test node did not exit: $($worker.ProcessId)."
            }
        }
        if (@(Get-ChildItem -LiteralPath $profileRoot).Count -ne 0) { throw 'Stopping the session left its generated settings behind.' }
        & $open
        $reopened = Wait-SctUi 'same-process simulator reopens' { Get-SctOwnedWindow $process.Id $title }
        Invoke-SctTrafficLabDialogButton $reopened '開く…' $process.Id
        $import = Wait-SctUi 'portable configuration picker' { Get-SctOwnedWindow $process.Id '通信構成・単体ノード設定を開く' }
        Submit-SctNativePicker $import $process.Id $nodeConfig -FilePicker
        $profile = Wait-SctUi 'portable profile named pipe' { Invoke-SctNodeGuiPipe $nodeConfig 'status' }
        $nodeHostPid = $profile.hostProcessId
        if ($nodeHostPid -eq $process.Id) { throw 'The node GUI still belongs to Kawattayo.' }
        $runner = Wait-SctUi 'external portable node controls' { Get-SctOwnedWindow $nodeHostPid '単体ノード操作' }
        Invoke-SctUiButton $runner '設定で起動'
        [void](Wait-SctUi 'standalone profile ready' { (Get-SctUiLabel $runner '一時停止').Current.IsEnabled })
        Invoke-SctUiButton $runner '一時停止'
        [void](Wait-SctUi 'standalone profile paused' { Get-SctUiLabel $runner '再開' })
        Invoke-SctUiButton $runner '設定を再読込'
        [void](Wait-SctUi 'portable runner reloaded via pipe' { Get-SctUiLabel $runner '設定を再読込しました。' })
        Invoke-SctUiButton $runner '再開'
        [void](Wait-SctUi 'standalone profile resumed' { Get-SctUiLabel $runner '一時停止' })
        # かわったよを閉じても、外部ノードは同じプロセスとポートで動作し続ける。
        $before = Invoke-SctNodeGuiPipe $nodeConfig 'status'
        Stop-SctPreferenceFixture $process
        $process = $null
        $after = Invoke-SctNodeGuiPipe $nodeConfig 'status'
        if (!$after.running -or $before.processId -ne $after.processId -or $before.udpPort -ne $after.udpPort) {
            throw 'Closing Kawattayo changed the external running node.'
        }
        Invoke-SctUiButton $runner '停止して閉じる'
        [void](Wait-SctUi 'portable controller closed' { !(Get-Process -Id $nodeHostPid -ErrorAction SilentlyContinue) })
        $process = Start-SctUnreadApp $fixture
        $monitor = Wait-SctUi 'new integrated monitor' { Get-SctMonitorWindow $process }
        & $open
        $reopened = Wait-SctUi 'simulator reopens in new application instance' { Get-SctOwnedWindow $process.Id $title }
        $scripted = Join-Path $Work 'scripted'
        [void][IO.Directory]::CreateDirectory($scripted)
        Copy-Item -LiteralPath $workerPath -Destination $scripted
        New-SctStandaloneScenario (Join-Path $scripted 'node.json')
        Invoke-SctTrafficLabDialogButton $reopened '開く…' $process.Id
        $import = Wait-SctUi 'scripted configuration picker' { Get-SctOwnedWindow $process.Id '通信構成・単体ノード設定を開く' }
        Submit-SctNativePicker $import $process.Id (Join-Path $scripted 'node.json') -FilePicker
        $profile = Wait-SctUi 'scripted profile named pipe' { Invoke-SctNodeGuiPipe (Join-Path $scripted 'node.json') 'status' }
        $nodeHostPid = $profile.hostProcessId
        $runner = Wait-SctUi 'external scripted node controls' { Get-SctOwnedWindow $nodeHostPid '単体ノード操作' }
        Invoke-SctTrafficLabDialogButton $runner 'メッセージ・シーケンスを編集…' $nodeHostPid
        try {
            $editor = Wait-SctUi 'scenario editor from portable profile' { Get-SctOwnedWindow $nodeHostPid '対向模擬ノード' -Prefix }
        } catch {
            $labels = @($runner.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) |
                ForEach-Object { $_.Current.Name }) -join ', '
            throw "Scenario editor did not open: $labels"
        }
        if (!(Get-SctUiLabel $editor 'メッセージ形式') -or !(Get-SctUiLabel $editor '応答シーケンス')) {
            throw 'The portable node editor did not expose both authoring tabs.'
        }
        Invoke-SctTrafficLabDialogButton $editor '登録' $nodeHostPid
        [void](Wait-SctUi 'registered scripted profile' { !(Get-SctOwnedWindow $nodeHostPid '対向模擬ノード' -Prefix) })
        Invoke-SctTrafficLabDialogButton $runner 'ノード設定を保存…' $nodeHostPid
        $save = Wait-SctUi 'scripted configuration save picker' { Get-SctOwnedWindow $nodeHostPid '単体ノード設定を保存' }
        $saved = Join-Path $scripted 'edited-node.json'
        Submit-SctNativePicker $save $nodeHostPid $saved -SavePicker
        [void](Wait-SctUi 'scripted configuration saved' { Test-Path -LiteralPath $saved })
        Invoke-SctTrafficLabDialogButton $runner '停止して閉じる' $nodeHostPid
        $confirm = Wait-SctUi 'close without applying a saved copy' { Get-SctOwnedWindow $nodeHostPid '未保存の設定' }
        Invoke-SctTrafficLabDialogButton $confirm 'OK' $nodeHostPid
        [void](Wait-SctUi 'scripted runner closed' { !(Get-Process -Id $nodeHostPid -ErrorAction SilentlyContinue) })
        $reopened.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        Move-Item -LiteralPath $saved -Destination (Join-Path $scripted 'node.json') -Force
        Assert-SctStandaloneScenario (Join-Path $scripted 'TrafficNode.exe') $scripted
        Assert-SctStandaloneNodeGui (Join-Path $scripted 'TrafficNode.exe') $scripted
        Assert-SctNodeControl (Join-Path $standalone 'TrafficNode.exe') (Join-Path $Work 'pipe-test')
        Assert-SctNodeControlScenario (Join-Path $standalone 'TrafficNode.exe') (Join-Path $Work 'pipe-scenario')
        [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'),
            'PASS: independently installed EXE; distinct runtime JSON folders; ZIP export, reload, pause/resume and TCP/UDP sequence continuity.')
    } finally {
        if ($nodeHostPid) {
            $lastHost = Get-Process -Id $nodeHostPid -ErrorAction SilentlyContinue | Where-Object ProcessName -eq 'TrafficNode'
            if ($lastHost) { Stop-SctPreferenceFixture $lastHost }
        }
        if ($process) { Stop-SctPreferenceFixture $process }
    }
}

# かわったよを使わず、ノードEXEと設定ファイルだけで連続する応答を再現する。
function New-SctStandaloneScenario([string]$Path) {
    $format = { param($name) @{ Name=$name; Fields=@(
        @{Name='type'; Bits=3}, @{Name='flags'; Bits=5}, @{Name='size'; Bits=8},
        @{Name='body'; Kind='Text'; LengthFrom='size'})
    } }
    $settings = @{
        Version=1; Name='単体試験'; Kind='Scenario'; RawTcp=$true
        ListenAddress='127.0.0.2'; ListenPort=0
        Scenario=@{ Formats=@((& $format 'request'), (& $format 'response')); States=@(
            @{Name='first'; RequestFormat='request'; Rules=@(
                @{Name='first'; Match=@{type='1'}; ReplyFormat='response';
                    Reply=@{type='2'; flags='0'; body='READY'}; Next='second'})},
            @{Name='second'; RequestFormat='request'; Rules=@(
                @{Name='second'; Match=@{type='3'}; ReplyFormat='response';
                    Reply=@{type='4'; flags='0'; body='OK'}; Next='first'})}
        ) }
    }
    $settings | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $Path -Encoding utf8NoBOM
}

function Assert-SctStandaloneScenario([string]$Worker, [string]$Work) {
    if (!(Test-Path -LiteralPath (Join-Path $Work 'node.json'))) { throw 'The standalone fixture has no node.json.' }
    $launch = [Diagnostics.ProcessStartInfo]::new($Worker)
    $launch.WorkingDirectory = [IO.Path]::GetTempPath()
    $launch.UseShellExecute = $false
    $launch.CreateNoWindow = $true
    $launch.RedirectStandardInput = $true
    $launch.RedirectStandardOutput = $true
    $launch.RedirectStandardError = $true
    # ヘッドレス起動で EXE の隣を読む。標準入力を閉じても単体動作を続ける。
    $launch.ArgumentList.Add('--nogui')
    $p = [Diagnostics.Process]::Start($launch)
    $udp = $tcp = $null
    try {
        $p.StandardInput.Close()
        $profile = Join-Path $Work 'node.json'
        $ready = Wait-SctUi 'headless node ready' {
            $state = Invoke-SctNodeGuiPipe $profile 'status'
            if ($state.ready) { $state }
        }
        if ($ready.guiVisible -or (Get-SctOwnedWindow $p.Id '単体ノード操作')) { throw 'Headless startup opened a GUI.' }
        $tcpPort = $ready.tcpPort; $udpPort = $ready.udpPort
        Assert-SctParallelNodeProfiles $Worker $profile $ready

        $udp = [Net.Sockets.UdpClient]::new()
        $udp.Connect('127.0.0.2', $udpPort)
        $udp.Client.ReceiveTimeout = 3000
        $tcp = [Net.Sockets.TcpClient]::new('127.0.0.2', $tcpPort)
        $stream = $tcp.GetStream()
        $stream.ReadTimeout = 3000
        $remote = [Net.IPEndPoint]::new([Net.IPAddress]::Any, 0)
        $step = 0
        foreach ($case in @(
            @{ Input=[byte[]]@(32,1,65); Expect=[byte[]]@(64,5,82,69,65,68,89) },
            @{ Input=[byte[]]@(96,1,90); Expect=[byte[]]@(128,2,79,75) })) {
            [void]$udp.Send($case.Input, $case.Input.Length)
            $message = $udp.Receive([ref]$remote)
            if ([Convert]::ToHexString($message) -ne [Convert]::ToHexString($case.Expect)) { throw 'Standalone UDP sequence mismatch.' }
            $stream.Write($case.Input, 0, $case.Input.Length)
            $bytes = [byte[]]::new($case.Expect.Length)
            $stream.ReadExactly($bytes, 0, $bytes.Length)
            if ([Convert]::ToHexString($bytes) -ne [Convert]::ToHexString($case.Expect)) { throw 'Standalone TCP sequence mismatch.' }
            if ($step++ -eq 0) {
                # 1 手目と 2 手目の間に GUI を開閉し、同じ TCP 接続と UDP の会話状態で試験を続ける。
                $null = Invoke-SctNodeGuiPipe $profile 'showGui'
                $window = Wait-SctUi 'GUI shown by named pipe' { Get-SctOwnedWindow $p.Id '単体ノード操作' }
                $second = [Diagnostics.Process]::Start([Diagnostics.ProcessStartInfo]::new($Worker))
                try {
                    if (!$second.WaitForExit(8000) -or $second.ExitCode -ne 0) { throw 'Opening the running node did not reuse its GUI.' }
                } finally {
                    if (!$second.HasExited) { $second.Kill(); [void]$second.WaitForExit(3000) }
                    $second.Dispose()
                }
                $window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
                $hidden = Wait-SctUi 'window closed but still recording' {
                    $current = Invoke-SctNodeGuiPipe $profile 'status'
                    if (!$current.guiVisible) { $current }
                }
                if ($hidden.processId -ne $ready.processId -or $hidden.udpPort -ne $udpPort -or $hidden.tcpPort -ne $tcpPort) {
                    throw 'Opening or closing the GUI changed the running node.'
                }
            }
        }
        $null = Invoke-SctNodeGuiPipe $profile 'showGui'
        $reopened = Wait-SctUi 'GUI reopens after hiding' { Get-SctOwnedWindow $p.Id '単体ノード操作' }
        Invoke-SctTrafficLabDialogButton $reopened '停止して閉じる' $p.Id
        if (!$p.WaitForExit(5000) -or $p.ExitCode -ne 0) { throw 'Explicit stop and close did not exit cleanly.' }
    } finally {
        if ($tcp) { $tcp.Dispose() }
        if ($udp) { $udp.Dispose() }
        if (!$p.HasExited) { $p.Kill(); [void]$p.WaitForExit(3000) }
        $p.Dispose()
    }
}

# 同じ EXE でも別の設定は独立したノードとして同時に試験できる。
function Assert-SctParallelNodeProfiles([string]$Exe, [string]$Original, $Baseline) {
    $other = Join-Path (Split-Path -Parent $Original) '別の 設定.json'
    Copy-Item -LiteralPath $Original -Destination $other
    $launch = [Diagnostics.ProcessStartInfo]::new($Exe)
    foreach ($argument in '--nogui', '--config', $other) { $launch.ArgumentList.Add($argument) }
    $app = [Diagnostics.Process]::Start($launch)
    try {
        $state = Wait-SctUi 'second configuration ready' {
            $nodeState = Invoke-SctNodeGuiPipe $other 'status'
            if ($nodeState.ready) { $nodeState }
        }
        if ($state.guiVisible -or $state.hostProcessId -ne $app.Id -or $state.processId -eq $Baseline.processId -or
            $state.udpPort -eq $Baseline.udpPort) {
            throw 'Different profile paths failed to isolate the nodes.'
        }
        $null = Invoke-SctNodeGuiPipe $other 'showGui'
        $view = Wait-SctUi 'second configuration shown' { Get-SctOwnedWindow $app.Id '単体ノード操作' }
        Invoke-SctUiButton $view '停止して閉じる'
        if (!$app.WaitForExit(5000) -or $app.ExitCode -ne 0) { throw 'Second node did not finish.' }
        $current = Invoke-SctNodeGuiPipe $Original 'status'
        if (!$current.ready -or $current.processId -ne $Baseline.processId) { throw 'Closing the second node changed the first.' }
    } finally {
        if (!$app.HasExited) { $app.Kill(); [void]$app.WaitForExit(3000) }
        $app.Dispose()
    }
}

# Explorerと同様に引数なしで、かわったよのないフォルダーのEXEを開く。
function Assert-SctStandaloneNodeGui([string]$Exe,[string]$Work) {
    $launch = [Diagnostics.ProcessStartInfo]::new($Exe)
    $launch.UseShellExecute = $false
    $launch.WorkingDirectory = [IO.Path]::GetTempPath()
    $app = [Diagnostics.Process]::Start($launch)
    try {
        $view = Wait-SctUi 'standalone node GUI from TrafficNode.exe' { Get-SctOwnedWindow $app.Id '単体ノード操作' }
        if (!(Get-SctUiLabel $view 'メッセージ・シーケンスを編集…') -or
            !(Get-SctUiLabel $view 'メッセージ送信…') -or !(Get-SctUiLabel $view '通信ログ')) {
            throw 'The standalone GUI is missing shared node controls.'
        }
        Invoke-SctUiButton $view '設定で起動'
        $label = Wait-SctUi 'standalone GUI exposes live ports' { Get-SctUiLabel $view 'TCP ' -Prefix }
        if ($label.Current.Name -notmatch 'UDP (\d+)') { throw 'No UDP port was displayed.' }
        $udp = [Net.Sockets.UdpClient]::new()
        try {
            $udp.Connect('127.0.0.2', [int]$Matches[1])
            $udp.Client.ReceiveTimeout = 3500
            $remote = [Net.IPEndPoint]::new([Net.IPAddress]::Any, 0)
            [void]$udp.Send([byte[]]@(32,1,65), 3)
            if ([Convert]::ToHexString($udp.Receive([ref]$remote)) -ne '40055245414459') { throw 'GUI first reply did not match.' }
            [void]$udp.Send([byte[]]@(96,1,90), 3)
            if ([Convert]::ToHexString($udp.Receive([ref]$remote)) -ne '80024F4B') { throw 'GUI second reply did not match.' }
            [void](Wait-SctUi 'live log shows executed sequence rule' {
                Get-SctUiLabel $view 'second / second → first'
            })
            Save-SctMapWindow $view $app.Id (Join-Path $Work 'standalone-node.png')
        } finally { $udp.Dispose() }
        Invoke-SctUiButton $view '停止して閉じる'
        if (!$app.WaitForExit(5000) -or $app.ExitCode -ne 0) { throw 'The standalone GUI did not exit cleanly.' }
    } finally {
        if (!$app.HasExited) { $app.Kill(); [void]$app.WaitForExit(3000) }
        $app.Dispose()
    }
}

# 仕様どおりの名前と UTF-8 JSON で、配布 EXE の実パイプを使う。
function Invoke-SctNodeGuiPipe([string]$Profile, [string]$Operation) {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $session = [Diagnostics.Process]::GetCurrentProcess().SessionId
    $canonical = [IO.Path]::GetFullPath($Profile).ToUpperInvariant()
    $identity = [string]::Join([string][char]10, @($sid, $session, $canonical))
    $name = 'TrafficNode-' + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($identity)))
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $name, [IO.Pipes.PipeDirection]::InOut,
        [IO.Pipes.PipeOptions]::Asynchronous -bor [IO.Pipes.PipeOptions]::CurrentUserOnly)
    $reader = $writer = $null
    try {
        $pipe.Connect(400)
        $utf8 = [Text.UTF8Encoding]::new($false)
        $reader = [IO.StreamReader]::new($pipe, $utf8, $false, 1024, $true)
        $writer = [IO.StreamWriter]::new($pipe, $utf8, 1024, $true)
        $writer.WriteLine((@{ version=1; id=1; operation=$Operation } | ConvertTo-Json -Compress))
        $writer.Flush()
        $reply = $reader.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(4)).GetAwaiter().GetResult() | ConvertFrom-Json
        if (!$reply.success -or $reply.operation -ne $Operation) { throw "Named pipe failed: $($reply.error)" }
        return $reply
    } catch [TimeoutException] {
        return $null
    } finally {
        if ($writer) { $writer.Dispose() }
        if ($reader) { $reader.Dispose() }
        $pipe.Dispose()
    }
}
