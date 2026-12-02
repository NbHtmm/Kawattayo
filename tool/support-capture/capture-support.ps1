# Windows PowerShell 5.1 対応。承認後にローカルへ記録し、外部送信はしない。
param(
    [Parameter(Mandatory)][ValidateSet('Pktmon','Netsh','Logman','Auto')][string]$Mode,
    [ValidateRange(10,600)][int]$Seconds = 300,
    [switch]$Plan
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-Native([string]$Tool, [string[]]$Arguments) {
    $exe = Join-Path ([Environment]::SystemDirectory) ($Tool + '.exe')
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw "見つからないコマンド: $Tool" }
    $ErrorActionPreference = 'Continue'
    $lines = & $exe @Arguments 2>&1
    $code = $LASTEXITCODE
    $message = ($lines | Out-String).Trim()
    if ($code -ne 0) { throw "${Tool} が終了コード $code を返しました。 $message" }
    return $message
}

function Test-Idle([string]$Kind, [string]$Status) {
    $value = $Status.Trim().TrimEnd('.', '。')
    if ($Kind -eq 'Pktmon') {
        return $value -in @('Packet Monitor is not running','パケット モニターが実行されていません')
    }
    return $value -in @('There is no trace session currently in progress','現在進行中のトレース セッションはありません','現在実行中のトレース セッションはありません')
}

function Test-TracePath([string]$Status, [string]$Expected) {
    # ステータスに固有の出力先が明記されていないセッションは、停止しない。
    $fields = @('Log file','Log file name','ログ ファイル','ログ ファイル名',
        'Trace file','Trace file name','トレース ファイル','トレース ファイル名')
    foreach ($line in ($Status -split '\r?\n')) {
        $parts = $line -split '[:：]', 2
        if ($parts.Count -eq 2 -and $parts[0].Trim() -in $fields -and $parts[1].Trim().Trim('"') -ieq $Expected) {
            return $true
        }
    }
    return $false
}

function New-CapturePlan([string]$Kind, [string]$File, [string]$Name, [int]$Duration) {
    switch ($Kind) {
        'Pktmon' {
            return @{ Tool='pktmon'; Status=@('status'); Stop=@('stop')
                Start=@('start','--capture','--comp','all','--pkt-size','0',
                    '--file-name',$File,'--file-size','128','--log-mode','circular') }
        }
        'Netsh' {
            # PacketTruncateBytes を指定せず、パケットの長さ制限を追加しない。
            return @{ Tool='netsh'; Status=@('trace','show','status'); Stop=@('trace','stop')
                Start=@('trace','start','capture=yes','report=disabled','persistent=no',
                    "traceFile=$File",'maxSize=128','fileMode=circular','overwrite=no') }
        }
        'Logman' {
            # この実行専用のセッション名を使用。通信とプロセスのイベントだけを有効にする。
            $limit = ([TimeSpan]::FromSeconds($Duration + 60)).ToString('hh\:mm\:ss')
            return @{ Tool='logman'; Status=@(); Stop=@('stop',$Name,'-ets')
                Start=@('create','trace',$Name,'-ets','-o',$File,'-f','bincirc','-max','128','-rf',$limit,
                    '-pf',(Join-Path $PSScriptRoot 'process-providers.txt')) }
        }
    }
}

function Wait-Capture([int]$Duration) {
    $time = [Diagnostics.Stopwatch]::StartNew()
    while ($time.Elapsed.TotalSeconds -lt $Duration) {
        if ([Console]::KeyAvailable -and [Console]::ReadKey($true).Key -eq [ConsoleKey]::Enter) { return }
        Start-Sleep -Milliseconds 150
    }
}

function Stop-Capture($Commands, [string]$Expected, [string]$Kind) {
    if ($Commands.Status.Count -gt 0) {
        $status = Invoke-Native $Commands.Tool $Commands.Status
        if (Test-Idle $Kind $status) { return }
        if (!(Test-TracePath $status $Expected)) {
            throw '出力先を照合できないため自動停止しません。手順書の「途中で閉じてしまったら」を確認してください。'
        }
    }
    [void](Invoke-Native $Commands.Tool $Commands.Stop)
}

function Assert-CaptureReady($Commands, [string]$Kind) {
    if ($Commands.Status.Count -gt 0 -and !(Test-Idle $Kind (Invoke-Native $Commands.Tool $Commands.Status))) {
        throw '他のセッションが動作中、または状態が不明です。変更せず終了します。'
    }
    if ($Kind -ne 'Pktmon') { return }
    $filters = Invoke-Native 'pktmon' @('filter','list')
    if ($filters -notmatch '^(?i)(No packet filters(?: are)?(?: specified| configured| have been specified)?|パケット フィルターが指定されていません)[.。]?$' -and
        $filters -notmatch '^(?i)(Packet Filters|パケット フィルター)[:：]\s*<?(?:None|なし)>?[.。]?$') {
        throw '既存フィルターがあるか状態が不明なため、Pktmonを開始しません。フィルターは変更されません。'
    }
}

function Save-ProcessSnapshot([string]$Directory) {
    # 既存プロセスの特定に必要な名前・PID・起動時刻のみ。パスや起動引数を出力しない。
    $processes = Get-CimInstance -ClassName Win32_Process -Property Name,ProcessId,CreationDate -OperationTimeoutSec 5
    $rows = @($processes | Where-Object { $_.CreationDate -is [DateTime] } |
        Select-Object @{Name='pid';Expression={$_.ProcessId}}, @{Name='exe';Expression={$_.Name}},
            @{Name='startedUtc';Expression={$_.CreationDate.ToUniversalTime().ToString('o')}})
    if ($rows.Count -eq 0) { throw '起動時刻付きプロセスが見つかりません。' }
    ConvertTo-Json -InputObject $rows | Set-Content -LiteralPath (Join-Path $Directory 'processes-at-start.json') -Encoding UTF8
}

function Start-AutoPacketCapture([string]$Directory, [string]$Name, [int]$Duration) {
    $file = Join-Path $Directory 'packets-netsh.etl'
    $commands = New-CapturePlan Netsh $file $Name $Duration
    $status = $null
    try { $status = Invoke-Native $commands.Tool $commands.Status }
    catch { Write-Warning ("netsh の状態を取得できないため、netsh は開始しません: " + $_.Exception.Message) }
    if ($null -ne $status) {
        # 稼働中・判別不能なら別の採取にも手を出さない。
        if (!(Test-Idle Netsh $status)) { throw 'netsh が使用中、または状態が不明です。既存の記録は停止しません。' }
        try {
            [void](Invoke-Native $commands.Tool $commands.Start)
            return @{ Mode='Netsh'; File=$file; Commands=$commands }
        } catch {
            # 部分的に起動した場合は、自分の出力先だけ停止する。照合不能なら切り替えない。
            Write-Warning ("netsh を開始できませんでした: " + $_.Exception.Message)
            Stop-Capture $commands $file Netsh
        }
    }
    $file = Join-Path $Directory 'packets-pktmon.etl'
    $commands = New-CapturePlan Pktmon $file $Name $Duration
    Assert-CaptureReady $commands Pktmon
    [void](Invoke-Native $commands.Tool $commands.Start)
    return @{ Mode='Pktmon'; File=$file; Commands=$commands }
}

function Start-ProcessTrace([string]$Directory, [string]$Name, [int]$Duration) {
    $file = Join-Path $Directory 'process-trace.etl'
    $plan = New-CapturePlan Logman $file $Name $Duration
    [void](Invoke-Native $plan.Tool $plan.Start)
    return @{ File=$file; Commands=$plan }
}

function Test-SavedCapture([string]$Path) {
    return (Test-Path -LiteralPath $Path -PathType Leaf) -and (Get-Item -LiteralPath $Path).Length -gt 0
}

$id = 'Kawattayo-' + [Guid]::NewGuid().ToString('N').Substring(0,12)
if ($Plan) {
    if ($Mode -eq 'Auto') {
        $sample = 'C:\Example with spaces'
        @{
            Packet = @(New-CapturePlan Netsh (Join-Path $sample 'packets-netsh.etl') $id $Seconds
                New-CapturePlan Pktmon (Join-Path $sample 'packets-pktmon.etl') $id $Seconds)
            Process = New-CapturePlan Logman (Join-Path $sample 'process-trace.etl') $id $Seconds
        } | ConvertTo-Json -Depth 6
    } else {
        New-CapturePlan $Mode 'C:\Example with spaces\capture.etl' $id $Seconds | ConvertTo-Json -Depth 3
    }
    exit 0
}
$directory = ''
$started = $false
$completed = $false
$startTime = $null
$endTime = $null
$result = 1
$actualMode = $Mode
$commands = $null
$processTrace = $null
$processStatus = 'not-requested'
$snapshotStatus = 'not-requested'
$processStart = $null
$processEnd = $null
try {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw '採取には管理者権限が必要です。バッチを右クリックして「管理者として実行」を選んでください。'
    }
    if ([Console]::IsInputRedirected) { throw 'バッチを対話型のコマンド画面で実行してください。' }
    $root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Kawattayo\SupportCapture'
    if ((New-Object IO.DriveInfo([IO.Path]::GetPathRoot($root))).AvailableFreeSpace -lt 512MB) {
        throw '記録用にローカルディスクの空き容量が512 MB以上必要です。'
    }
    $directory = Join-Path $root ("{0:yyyyMMdd-HHmmss}-{1}-{2}" -f (Get-Date), $Mode, $id)
    $file = Join-Path $directory 'capture.etl'
    Write-Host "$Mode で通信診断ログを採取します。上限は $Seconds 秒、ログ1本につき128 MB（循環）です。"
    Write-Host '通信先・通信本文全体・プロセス名などが含まれる場合があります。自動送信はしません。'
    if ($Mode -eq 'Auto') { Write-Host 'パケットと、EXE照合用の通信・プロセス記録を同時に保存します。' }
    Write-Host "保存先: $directory"
    $answer = Read-Host '許可された環境でのみ実行してください。開始する場合は Y'
    if ($answer.Trim() -ine 'Y') { Write-Host 'キャンセルしました。'; exit 2 }

    [void](New-Item -ItemType Directory -Path $directory)
    if ($Mode -eq 'Auto') {
        # 初期スナップショットを取る前から起動・終了のイベントを拾う。
        Write-Host "EXE照合用セッション名: $id"
        try {
            $processTrace = Start-ProcessTrace $directory $id $Seconds
            $processStart = [DateTimeOffset]::UtcNow
            $processStatus = 'running'
        } catch {
            $processStatus = 'start-failed'
            Write-Warning ("EXE照合用の記録を開始できないため、パケットのみ採取します: " + $_.Exception.Message)
        }
        if ($null -ne $processTrace) {
            try {
                Save-ProcessSnapshot $directory
                $snapshotStatus = 'saved'
            } catch {
                $snapshotStatus = 'failed'
                Write-Warning ("起動済みプロセスの一覧を保存できませんでした: " + $_.Exception.Message)
            }
        }
        $packet = Start-AutoPacketCapture $directory $id $Seconds
        $actualMode = $packet.Mode
        $file = $packet.File
        $commands = $packet.Commands
    } else {
        $commands = New-CapturePlan $Mode $file $id $Seconds
        Assert-CaptureReady $commands $Mode
        if ($Mode -eq 'Logman') { Write-Host "セッション名: $id" }
        [void](Invoke-Native $commands.Tool $commands.Start)
    }
    $started = $true
    $startTime = [DateTimeOffset]::UtcNow
    Write-Host "記録方式: $actualMode / 記録ファイル: $file"
    Write-Host '記録中。問題を再現したら Enter を押してください。ウィンドウは閉じないでください。'
    Wait-Capture $Seconds
} catch {
    Write-Host ("エラー: " + $_.Exception.Message) -ForegroundColor Red
} finally {
    if ($started) {
        try {
            Stop-Capture $commands $file $actualMode
            $endTime = [DateTimeOffset]::UtcNow
            $completed = $true
        } catch {
            Write-Host ("停止を確認できません: " + $_.Exception.Message) -ForegroundColor Red
        }
    }
    # パケットの停止に失敗しても、自分の名前付きETWは独立して停止する。
    if ($null -ne $processTrace) {
        try {
            Stop-Capture $processTrace.Commands $processTrace.File Logman
            $processEnd = [DateTimeOffset]::UtcNow
            if (Test-SavedCapture $processTrace.File) { $processStatus = 'saved' }
            else { $processStatus = 'missing'; Write-Warning 'EXE照合用のETLが見つかりません。' }
        } catch {
            $processStatus = 'stop-failed'
            Write-Warning ("EXE照合用記録の停止を確認できません: " + $_.Exception.Message)
        }
    }
}
if ($completed) {
    try {
        if (!(Test-Path -LiteralPath $file -PathType Leaf) -or (Get-Item -LiteralPath $file).Length -eq 0) {
            throw '採取ファイルが見つからないか、空です。'
        }
        $details = @("tool=$actualMode","session=$id","startUtc=$($startTime.ToString('o'))","endUtc=$($endTime.ToString('o'))")
        if ($Mode -eq 'Auto') {
            $details += @("processTrace=$processStatus","processSnapshot=$snapshotStatus")
            if ($null -ne $processStart) { $details += "processTraceStartUtc=$($processStart.ToString('o'))" }
            if ($null -ne $processEnd) { $details += "processTraceEndUtc=$($processEnd.ToString('o'))" }
        }
        $details | Set-Content -LiteralPath (Join-Path $directory 'capture-info.txt') -Encoding UTF8
        if ($Mode -eq 'Pktmon') {
            try {
                $pcap = Join-Path $directory 'capture.pcapng'
                [void](Invoke-Native 'pktmon' @('etl2pcap',$file,'--out',$pcap))
                if (!(Test-Path -LiteralPath $pcap -PathType Leaf) -or (Get-Item -LiteralPath $pcap).Length -eq 0) {
                    throw '変換結果が見つからないか、空です。'
                }
            } catch {
                Write-Host ("PCAPNG変換に失敗しました。原本のETLは残しました: " + $_.Exception.Message)
            }
        }
        Write-Host "採取完了: $directory"
        Write-Host '担当者の案内に従い、必要なログだけを承認された方法で共有してください。'
        $result = 0
        if ($Mode -eq 'Auto' -and ($processStatus -ne 'saved' -or $snapshotStatus -ne 'saved')) { $result = 3 }
    } catch {
        Write-Host ("エラー: " + $_.Exception.Message) -ForegroundColor Red
    }
}
if ($result -ne 0 -and $directory -and (Test-Path -LiteralPath $directory -PathType Container)) {
    Write-Host "途中結果の保存先: $directory"
}
exit $result
