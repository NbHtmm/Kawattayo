# 実行ファイルの GUI を使い、隔離したファイルに対する復元結果を確認する。
function Invoke-SctTrialRestore([string]$Package,[string]$Work,[switch]$Stale) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $install = Join-Path $Work 'app'
    $source = Join-Path $Work 'fixture'
    [void][IO.Directory]::CreateDirectory($source)
    [IO.Compression.ZipFile]::ExtractToDirectory($Package,$install)
    $edited = Join-Path $source 'settings.ini'
    $missing = Join-Path $source 'a.log'
    $added = Join-Path $source 'new.log'
    $untouched = Join-Path $source 'untouched.db'
    [IO.File]::WriteAllText($edited,'saved')
    [IO.File]::WriteAllText($missing,'old log')
    [IO.File]::WriteAllText($untouched,'untouched')
    $exe = Join-Path $install 'かわったよ.exe'
    $p = Start-Process -FilePath $exe -ArgumentList '--show-collector' -WindowStyle Hidden -WorkingDirectory $install -PassThru
    try {
        $collector = Wait-SctCollector $p 0
        Invoke-SctUiButton $collector 'チェックポイント管理…'
        $ui = Wait-SctUi 'checkpoint management' { Get-SctOwnedWindow $p.Id 'かわったよ | チェックポイント管理' }
        Set-SctCollectorText $ui '復元用チェックポイント名' 'SCT start'
        Set-SctCollectorText $ui '専用試験フォルダ' $source
        Set-SctTrialCheck $ui '専用のローカル試験フォルダであることを確認しました（共有・本番用を除く）'
        Invoke-SctUiButton $ui '対象を確認'
        [void](Wait-SctUi 'creation preview with exactly two matching paths' { Get-SctUiLabel $ui '対象：2 件' })
        Invoke-SctUiButton $ui 'この内容で作成'
        [void](Wait-SctUi 'restore point saved' { Get-SctUiLabel $ui '作成しました：SCT start' })
        [IO.File]::WriteAllText($edited,'later')
        [IO.File]::Delete($missing)
        [IO.File]::WriteAllText($added,'new log')
        Invoke-SctUiButton $ui '復元内容を確認'
        [void](Wait-SctUi 'three planned operations' { Get-SctUiLabel $ui '対象 3 件' -Prefix })
        if ([IO.File]::ReadAllText($edited) -ne 'later') { throw 'Preview modified a file.' }
        if ($Stale) { [IO.File]::WriteAllText($edited,'newer') }
        Set-SctTrialCheck $ui '試験対象アプリを停止しました'
        Invoke-SctUiButton $ui '確認した内容で復元'
        if ($Stale) {
            [void](Wait-SctUi 'stale restore rejected' { Get-SctUiLabel $ui '対象が変更されました。復元内容を再確認してください。' })
            if ([IO.File]::ReadAllText($edited) -ne 'newer' -or [IO.File]::Exists($missing) -or ![IO.File]::Exists($added)) {
                throw 'Stale restore mutated a fixture.'
            }
        } else {
            [void](Wait-SctUi 'restore completed' { Get-SctUiLabel $ui '完了　退避先：' -Prefix })
            if ([IO.File]::ReadAllText($edited) -ne 'saved' -or [IO.File]::ReadAllText($missing) -ne 'old log' -or
                [IO.File]::Exists($added) -or [IO.File]::ReadAllText($untouched) -ne 'untouched') { throw 'Unexpected restore result.' }
            $job = @(Get-ChildItem -LiteralPath (Join-Path $install 'trial-restore/jobs') -Directory)
            if ($job.Count -ne 1 -or [IO.File]::ReadAllText((Join-Path $job[0].FullName 'backup/settings.ini')) -ne 'later' -or
                [IO.File]::ReadAllText((Join-Path $job[0].FullName 'backup/new.log')) -ne 'new log') { throw 'Working-version backup is missing.' }
        }
        [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'), $(if ($Stale) {'PASS stale plan rejected with no writes.'} else {'PASS original bytes recovered, working versions retained, and excluded DB preserved.'}))
    } finally { Stop-SctPreferenceFixture $p }
}

function Set-SctTrialCheck($ui,[string]$label) {
    $check = Wait-SctUi "checkbox $label" { Get-SctUiLabel $ui $label }
    $pattern = $check.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if ($pattern.Current.ToggleState -ne [Windows.Automation.ToggleState]::On) { $pattern.Toggle() }
}
