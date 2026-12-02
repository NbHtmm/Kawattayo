# 配布版の子プロセスを実ネットワークで検証する。GUI の通し試験とは別のケース。
function Invoke-SctMapMockWorker([string]$Package, [string]$Root) {
    [void][IO.Directory]::CreateDirectory($Root)
    $install = Join-Path $Root 'app'
    [IO.Compression.ZipFile]::ExtractToDirectory($Package, $install)
    $socketA = [Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback, 0))
    $socketB = [Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback, 0))
    $portA = $socketA.Client.LocalEndPoint.Port
    $portB = $socketB.Client.LocalEndPoint.Port
    $socketA.Dispose()
    $socketB.Dispose()
    $plan = @{
        Name = 'SCT mock'
        Ports = @(@{ Protocol = 'UDP'; Address = '127.0.0.1'; Port = $portA; FrameSize = 0 },
                  @{ Protocol = 'UDP'; Address = '127.0.0.1'; Port = $portB; FrameSize = 0 })
        Rules = @(@{ State = '初期'; Pattern = 'A1 ??'; Reply = '01'; Next = 'second' },
                  @{ State = 'second'; Pattern = 'A1 ??'; Reply = '02'; Next = '初期' })
    }
    $json = $plan | ConvertTo-Json -Compress -Depth 5
    $json = [regex]::Replace($json, '[^\u0000-\u007F]', { param($m) '\u{0:X4}' -f [int][char]$m.Value })
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $install 'かわったよ.exe'), '--map-mock-worker')
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $worker = [Diagnostics.Process]::Start($start)
    $a = [Net.Sockets.UdpClient]::new()
    $b = [Net.Sockets.UdpClient]::new()
    try {
        $worker.StandardInput.WriteLine($json)
        $worker.StandardInput.Flush()
        $ready = $worker.StandardOutput.ReadLineAsync()
        if (!$ready.Wait(5000) -or $ready.Result -cne 'READY') { throw '配布EXEで模擬を開始できません。' }
        $first = [Net.IPEndPoint]::new([Net.IPAddress]::Loopback, $portA)
        $second = [Net.IPEndPoint]::new([Net.IPAddress]::Loopback, $portB)
        Assert-SctMockReply $a $first 1
        Assert-SctMockReply $a $first 2
        Assert-SctMockReply $b $first 1
        Assert-SctMockReply $a $second 1
        $worker.StandardInput.Close()
        if (!$worker.WaitForExit(5000) -or $worker.ExitCode -ne 0) { throw '親のパイプが閉じても終了しません。' }
        $probe = [Net.Sockets.UdpClient]::new($first)
        $probe.Dispose()
        'PASS: portable worker, two ports, isolated peer state, same-socket replies, EOF shutdown, port released' |
            Set-Content -LiteralPath (Join-Path $Root 'observations.txt') -Encoding UTF8
    } finally {
        $a.Dispose()
        $b.Dispose()
        if (!$worker.HasExited) { $worker.Kill() }
        $worker.Dispose()
    }
}

function Assert-SctMockReply($Client, [Net.IPEndPoint]$Target, [byte]$Expected) {
    $Client.Client.ReceiveTimeout = 2500
    [byte[]]$request = @(0xA1, 0x42)
    [void]$Client.Send($request, $request.Length, $Target)
    $peer = [Net.IPEndPoint]::new([Net.IPAddress]::Any, 0)
    [byte[]]$response = $Client.Receive([ref]$peer)
    if (!$peer.Equals($Target) -or $response.Length -ne 1 -or $response[0] -ne $Expected) {
        throw '返信元・応答・相手の状態のいずれかが一致しません。'
    }
}
