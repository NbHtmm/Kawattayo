# 公開の標準入出力APIを使って、実ノードのパケットと制御応答を外部から観測する。
function Read-SctNodeControlLine($Process) {
    $line = $Process.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(7)).GetAwaiter().GetResult()
    if ($null -eq $line) { throw ('The node control pipe closed unexpectedly: ' + $Process.StandardError.ReadToEnd()) }
    return $line
}

function Send-SctNodeControl($Process, [hashtable]$Command) {
    $Command.version = 1
    $Process.StandardInput.WriteLine(($Command | ConvertTo-Json -Depth 12 -Compress))
    $Process.StandardInput.Flush()
    do {
        $line = Read-SctNodeControlLine $Process
    } until ($line.StartsWith('{'))
    $response = $line | ConvertFrom-Json
    if ($response.id -ne $Command.id) { throw "Control response id mismatch: $line" }
    return $response
}

function Assert-SctNodeControl([string]$Worker, [string]$Work) {
    [void][IO.Directory]::CreateDirectory($Work)
    $listener = [Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback, 0))
    $listener.Client.ReceiveTimeout = 3000
    $target = $listener.Client.LocalEndPoint.Port
    $configPath = Join-Path $Work 'node.json'
    $config = @{
        Version=1; Name='Pipe fixture'; Kind='Traffic'; ListenAddress='127.0.0.1'; ListenPort=0
        IntervalMs=150; Data='before'; Destinations=@(@{ Protocol='UDP'; Address='127.0.0.1'; Port=$target })
    }
    $writeProfile = { $config | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $configPath -Encoding utf8NoBOM }
    & $writeProfile
    $launch = [Diagnostics.ProcessStartInfo]::new($Worker)
    $launch.UseShellExecute = $false
    $launch.CreateNoWindow = $true
    $launch.RedirectStandardInput = $true
    $launch.RedirectStandardOutput = $true
    $launch.RedirectStandardError = $true
    foreach ($arg in '--config', $configPath, '--control-stdin') { $launch.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($launch)
    try {
        if ((Read-SctNodeControlLine $process) -notlike 'READY *') { throw 'The test node did not bind.' }
        $endpoint = [Net.IPEndPoint]::new([Net.IPAddress]::Any, 0)
        if ([Text.Encoding]::UTF8.GetString($listener.Receive([ref]$endpoint)) -ne 'before') { throw 'No configured auto traffic.' }
        $process.StandardInput.WriteLine('[]')
        $process.StandardInput.Flush()
        do { $invalid = Read-SctNodeControlLine $process } until ($invalid.StartsWith('{'))
        if (($invalid | ConvertFrom-Json).success) { throw 'An invalid API line was incorrectly accepted.' }
        $state = Send-SctNodeControl $process @{id=1;operation='status'}
        if (!$state.success -or $state.destinations[0].port -ne $target -or $state.paused) { throw 'Incorrect status.' }
        $pause = Send-SctNodeControl $process @{id=2;operation='pause'}
        if (!$pause.success -or !$pause.paused) { throw 'Pause not confirmed.' }
        Start-Sleep -Milliseconds 210
        while ($listener.Available -gt 0) { [void]$listener.Receive([ref]$endpoint) }
        Start-Sleep -Milliseconds 290
        if ($listener.Available -gt 0) { throw 'Automatic traffic was not paused.' }

        $bad = Send-SctNodeControl $process @{id=3;operation='sendOnce';destination=9;hex='AA'}
        if ($bad.success -or !$bad.paused) { throw 'Invalid destination changed the paused node.' }
        $once = Send-SctNodeControl $process @{id=4;operation='sendOnce';destination=0;hex='001BFF'}
        if (!$once.success -or $once.bytesSent -ne 3 -or !$once.paused -or
            [Convert]::ToHexString($listener.Receive([ref]$endpoint)) -ne '001BFF') { throw 'Manual datagram did not match.' }

        $config.Data = 'after'
        $config.ListenPort = 34500
        & $writeProfile
        $badReload = Send-SctNodeControl $process @{id=5;operation='reload'}
        if ($badReload.success -or $badReload.udpPort -ne $state.udpPort) { throw 'Rebind incorrectly accepted.' }
        $config.ListenPort = 0
        & $writeProfile
        $reloaded = Send-SctNodeControl $process @{id=6;operation='reload'}
        if (!$reloaded.success -or !$reloaded.paused -or $reloaded.udpPort -ne $state.udpPort) { throw 'Reload changed the paused state or binding.' }
        if (!(Send-SctNodeControl $process @{id=7;operation='resume'}).success -or
            [Text.Encoding]::UTF8.GetString($listener.Receive([ref]$endpoint)) -ne 'after') { throw 'Reloaded data was not used.' }
        if (!(Send-SctNodeControl $process @{id=8;operation='shutdown'}).success -or !$process.WaitForExit(4000)) { throw 'Node did not stop.' }
    } finally {
        if (!$process.HasExited) { $process.Kill(); [void]$process.WaitForExit(3000) }
        $process.Dispose()
        $listener.Dispose()
    }
}

# 同じパイプから登録済み形式を送信し、再読込後のシーケンスをTCPで実行する。
function Assert-SctNodeControlScenario([string]$Worker, [string]$Work) {
    [void][IO.Directory]::CreateDirectory($Work)
    $configPath = Join-Path $Work 'node.json'
    New-SctStandaloneScenario $configPath
    $sink = [Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback, 0))
    $sink.Client.ReceiveTimeout = 3500
    $config = Get-Content -Raw -LiteralPath $configPath | ConvertFrom-Json -AsHashtable
    $manualServer = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $manualServer.Start()
    $config.Destinations = @(@{ Protocol='UDP'; Address='127.0.0.1'; Port=$sink.Client.LocalEndPoint.Port; ManualOnly=$true },
        @{ Protocol='TCP'; Address='127.0.0.1'; Port=$manualServer.LocalEndpoint.Port; ManualOnly=$true; Raw=$true })
    $writeProfile = { $config | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $configPath -Encoding utf8NoBOM }
    & $writeProfile
    $launch = [Diagnostics.ProcessStartInfo]::new($Worker)
    $launch.UseShellExecute = $false
    $launch.CreateNoWindow = $true
    $launch.RedirectStandardInput = $true
    $launch.RedirectStandardOutput = $true
    $launch.RedirectStandardError = $true
    foreach ($arg in '--config', $configPath, '--control-stdin') { $launch.ArgumentList.Add($arg) }
    $p = [Diagnostics.Process]::Start($launch)
    $old = $new = $manualPeer = $null
    try {
        if ((Read-SctNodeControlLine $p) -notlike 'READY *') { throw 'The scenario node did not start.' }
        $status = Send-SctNodeControl $p @{id=11;operation='status'}
        if (!$status.success -or $status.destinations.Count -ne 2 -or $sink.Available -ne 0) {
            throw 'Manual-only destination started automatic traffic.'
        }
        $sent = Send-SctNodeControl $p @{id=12;operation='sendOnce';destination=0;formatName='request';
            fields=@{type='1';flags='3';body='A'}}
        $remote = [Net.IPEndPoint]::new([Net.IPAddress]::Any, 0)
        if (!$sent.success -or [Convert]::ToHexString($sink.Receive([ref]$remote)) -ne '230141') {
            throw 'Registered format manual send produced incorrect bytes.'
        }
        $accepted = $manualServer.AcceptTcpClientAsync()
        if (!(Send-SctNodeControl $p @{id=22;operation='sendStep';destination=1;hex='33'}).success) { throw 'First manual step failed.' }
        $manualPeer = $accepted.WaitAsync([TimeSpan]::FromSeconds(5)).GetAwaiter().GetResult()
        $manualStream = $manualPeer.GetStream()
        $manualStream.ReadTimeout = 3500
        if ($manualStream.ReadByte() -ne 51) { throw 'Manual first step did not send.' }
        $manualStream.WriteByte(77)
        do { $rx = Read-SctNodeControlLine $p } until ($rx -like 'RX TCP *')
        if ($rx.Split(' ')[3] -ne 'TQ==') { throw 'Reply was not observed over the same connection.' }
        if (!(Send-SctNodeControl $p @{id=23;operation='sendStep';destination=1;hex='34'}).success -or $manualStream.ReadByte() -ne 52) {
            throw 'The second send did not reuse the existing manual session.'
        }
        if (!(Send-SctNodeControl $p @{id=24;operation='resetManual'}).success -or $manualStream.ReadByte() -ne -1) {
            throw 'Reset did not close the manual stream.'
        }
        $check = {
            param($Client,[string]$Expected)
            $stream = $Client.GetStream()
            $stream.ReadTimeout = 3000
            $stream.Write([byte[]]@(32,1,65), 0, 3)
            $bytes = [byte[]]::new($Expected.Length + 2)
            $stream.ReadExactly($bytes, 0, $bytes.Length)
            if ([Text.Encoding]::ASCII.GetString($bytes, 2, $Expected.Length) -ne $Expected) { throw 'Unexpected scenario reply.' }
        }
        $old = [Net.Sockets.TcpClient]::new('127.0.0.2', [int]$status.tcpPort)
        & $check $old 'READY'
        $config.Scenario.States[0].Rules[0].Reply.body = 'EDIT'
        & $writeProfile
        $changed = Send-SctNodeControl $p @{id=13;operation='reload'}
        if (!$changed.success -or $changed.tcpPort -ne $status.tcpPort) { throw 'Scenario reload failed.' }
        $before = $old.GetStream()
        if ($before.ReadByte() -ne -1) { throw 'The pre-reload TCP conversation was not retired.' }
        $new = [Net.Sockets.TcpClient]::new('127.0.0.2', [int]$status.tcpPort)
        & $check $new 'EDIT'
        [void](Send-SctNodeControl $p @{id=14;operation='shutdown'})
    } finally {
        if ($manualPeer) { $manualPeer.Dispose() }
        $manualServer.Stop()
        if ($old) { $old.Dispose() }
        if ($new) { $new.Dispose() }
        $sink.Dispose()
        if (!$p.WaitForExit(1000)) { $p.Kill(); [void]$p.WaitForExit(3000) }
        $p.Dispose()
    }
}
