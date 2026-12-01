# 依頼された実行ファイルに、使い捨てのデータパスと証跡パスだけを渡す。
param([Parameter(Mandatory)][string]$Executable)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $Executable).ProviderPath
$repo = Split-Path -Parent $PSScriptRoot
$fixture = Join-Path $repo ('build/smoke-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixture)
$report = Join-Path $fixture 'result.txt'
$arguments = @('--smoke', ('"' + $fixture + '"'), ('"' + $report + '"'))
$process = Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru
try {
    if (!$process.WaitForExit(90000)) {
        # このスクリプトが起動した試験プロセスだけを終了する。
        if (!$process.HasExited) { $process.Kill() }
        throw 'GUI smoke test timed out.'
    }
    $result = [IO.File]::ReadAllText($report)
    Write-Output $result
    if ($process.ExitCode -ne 0 -or !$result.StartsWith('PASS:')) { exit 1 }
} finally {
    $process.Dispose()
}
