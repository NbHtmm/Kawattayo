# Windows PowerShell 5.1 対応。承認後にローカルへ記録し、外部送信はしない。
param(
    [Parameter(Mandatory)][ValidateSet('Pktmon','Netsh','Logman')][string]$Mode,
    [ValidateRange(10,600)][int]$Seconds = 300,
    [switch]$Plan
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-Native([string]$Tool, [string[]]$Arguments) {
    $exe = Join-Path ([Environment]::SystemDirectory) ($Tool + '.exe')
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
                    '-p','Microsoft-Windows-Kernel-Network','0x30','4',
                    '-p','Microsoft-Windows-Kernel-Process','0x10','4') }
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

$id = 'Kawattayo-' + [Guid]::NewGuid().ToString('N').Substring(0,12)
if ($Plan) {
    New-CapturePlan $Mode 'C:\Example with spaces\capture.etl' $id $Seconds | ConvertTo-Json -Depth 3
    exit 0
}
$directory = ''
$started = $false
$completed = $false
$startTime = $null
$endTime = $null
$result = 1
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
    $commands = New-CapturePlan $Mode $file $id $Seconds
    Write-Host "$Mode で通信診断ログを採取します。上限は $Seconds 秒、128 MB（循環）です。"
    Write-Host '通信先・通信本文全体・プロセス名などが含まれる場合があります。自動送信はしません。'
    Write-Host "保存先: $directory"
    $answer = Read-Host '許可された環境でのみ実行してください。開始する場合は Y'
    if ($answer.Trim() -ine 'Y') { Write-Host 'キャンセルしました。'; exit 2 }

    if ($commands.Status.Count -gt 0 -and !(Test-Idle $Mode (Invoke-Native $commands.Tool $commands.Status))) {
        throw '他のセッションが動作中、または状態が不明です。変更せず終了します。'
    }
    if ($Mode -eq 'Pktmon') {
        $filters = Invoke-Native 'pktmon' @('filter','list')
        if ($filters -notmatch '^(?i)(No packet filters(?: are)?(?: specified| configured| have been specified)?|パケット フィルターが指定されていません)[.。]?$' -and
            $filters -notmatch '^(?i)(Packet Filters|パケット フィルター)[:：]\s*<?(?:None|なし)>?[.。]?$') {
            throw '既存フィルターがあるか状態が不明なため、Pktmonを開始しません。フィルターは変更されません。'
        }
    }
    [void](New-Item -ItemType Directory -Path $directory)
    # 強制終了時も、担当者がどのセッションか照合できるよう出力先を先に表示する。
    Write-Host "記録ファイル: $file"
    if ($Mode -eq 'Logman') { Write-Host "セッション名: $id" }
    $startTime = [DateTimeOffset]::UtcNow
    [void](Invoke-Native $commands.Tool $commands.Start)
    $started = $true
    Write-Host '記録中。問題を再現したら Enter を押してください。ウィンドウは閉じないでください。'
    Wait-Capture $Seconds
} catch {
    Write-Host ("エラー: " + $_.Exception.Message) -ForegroundColor Red
} finally {
    if ($started) {
        try {
            Stop-Capture $commands $file $Mode
            $endTime = [DateTimeOffset]::UtcNow
            $completed = $true
        } catch {
            Write-Host ("停止を確認できません: " + $_.Exception.Message) -ForegroundColor Red
        }
    }
}
if ($completed) {
    try {
        if (!(Test-Path -LiteralPath $file -PathType Leaf) -or (Get-Item -LiteralPath $file).Length -eq 0) {
            throw '採取ファイルが見つからないか、空です。'
        }
        @("tool=$Mode","session=$id","startUtc=$($startTime.ToString('o'))","endUtc=$($endTime.ToString('o'))") |
            Set-Content -LiteralPath (Join-Path $directory 'capture-info.txt') -Encoding UTF8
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
    } catch {
        Write-Host ("エラー: " + $_.Exception.Message) -ForegroundColor Red
    }
}
if ($result -ne 0 -and $directory -and (Test-Path -LiteralPath $directory -PathType Container)) {
    Write-Host "途中結果の保存先: $directory"
}
exit $result
