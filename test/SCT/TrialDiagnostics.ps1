# 記録対象は試験で起動したGUIそのもの。実ユーザーのプロセスやネットワークを使わない。
function Invoke-SctTrialDiagnostics([string]$Package, [string]$Work) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $app = Join-Path $Work 'app'
    $source = Join-Path $Work 'log folder'
    [void][IO.Directory]::CreateDirectory($source)
    [IO.Compression.ZipFile]::ExtractToDirectory($Package,$app)
    [IO.File]::WriteAllText((Join-Path $app 'settings.json'),'{"Version":1,"KeepInTray":false,"Items":[]}')
    $log = Join-Path $source 'fixture.log'
    [IO.File]::WriteAllText($log,'initial')
    $spec = Join-Path $Work 'diagnostics.csv'
    [IO.File]::WriteAllLines($spec,@(
        '試験計画書',
        '試験大,事例番号,試験中,試験小,詳細項目,試験規格,検証操作',
        'ここは説明行なので読み飛ばす',
        '起動,01-01-01-01,観測,診断,動作記録,記録が保存される,アプリの稼働中に収集する'
    ),[Text.UTF8Encoding]::new($true))
    $exe = Join-Path $app 'かわったよ.exe'
    $stderr = Join-Path $Work 'gui-stderr.txt'
    $p = Start-Process -FilePath $exe -ArgumentList '--show-monitor' -WorkingDirectory $app -WindowStyle Hidden -PassThru -RedirectStandardError $stderr
    $helper = $null
    try {
        $main = Wait-SctUi 'monitor' { Get-SctMonitorWindow $p }
        Invoke-SctUiButton $main 'ツール ▾'
        Invoke-TrialMenuItem $p.Id '試験ワークスペース'
        $trial = Wait-SctUi 'trial workspace' { Get-SctOwnedWindow $p.Id 'かわったよ | 試験ワークスペース' }
        Invoke-SctUiButton $trial '設定…'
        Invoke-TrialMenuItem $p.Id 'CSV取り込み設定…'
        $mapping = Wait-SctUi 'CSV import mapping' { Get-SctOwnedWindow $p.Id 'CSV取り込み設定' }
        Set-TrialValue $mapping 'CsvHeaderRecord' '2'
        Set-TrialValue $mapping 'CsvFirstDataRecord' '4'
        Set-TrialValue $mapping 'CsvColumn1' '2'
        Set-TrialValue $mapping 'CsvColumn6' '7'
        Invoke-SctUiButton $mapping '保存'
        [void](Wait-SctUi 'CSV import mapping saved' { Get-SctUiLabel $trial 'CSV取り込み設定を保存しました。次の取り込みから適用します。' })
        Open-TrialCsvDialog $p.Id $trial 'CSVを選択…' '試験項目または結果CSVを選択' $spec
        Select-TrialCase $trial '01-01-01-01  動作記録'

        Invoke-SctUiButton $trial '設定…'
        Invoke-TrialMenuItem $p.Id '試験の実行支援…'
        $options = Wait-SctUi 'diagnostics settings' { Get-SctOwnedWindow $p.Id '試験の実行支援' }
        $packets = Get-SctUiLabel $options '試験中はこのPC全体のパケットを全長で保存（管理者権限が必要）'
        if (!$packets -or $packets.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne [Windows.Automation.ToggleState]::Off) {
            throw 'Whole-device packet capture must be offered as an unchecked option.'
        }
        # 別の実行中EXEも登録し、同名だが動いていない別パスを誤認しないことを確認する。
        $helperExe = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell/v1.0/powershell.exe'
        $inactive = Join-Path $Work '別ビルド/かわったよ.exe'
        Set-TrialValue $options 'PacketMinutes' '27'
        Set-TrialValue $options 'PacketSizeMiB' '768'
        Set-TrialValue $options 'PacketAddress' '192.0.2.0/24'
        Set-TrialValue $options 'PacketPort' '443'
        Set-TrialValue $options 'TrialDiagnosticsExecutables' ($exe + "`r`n" + $helperExe + "`r`n" + $inactive)
        $automatic = Get-SctUiLabel $options '合格・不合格を確定する前に差分を収集する'
        $automatic.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
        Invoke-SctUiButton $options '保存'
        [void](Wait-SctUi 'settings saved' { Get-SctUiLabel $trial '実行支援の設定を保存しました。次の試験から適用します。' })

        Invoke-SctUiButton $trial '設定…'
        Invoke-TrialMenuItem $p.Id '試験の実行支援…'
        $reopened = Wait-SctUi 'saved packet settings' { Get-SctOwnedWindow $p.Id '試験の実行支援' }
        foreach ($pair in @(@('PacketMinutes','27'),@('PacketSizeMiB','768'),@('PacketAddress','192.0.2.0/24'),@('PacketPort','443'))) {
            $field = Get-TrialControl $reopened $pair[0]
            if ($field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne $pair[1]) {
                throw ('Packet setting was not saved: ' + $pair[0])
            }
        }
        Set-TrialValue $reopened 'PacketMinutes' ''
        Set-TrialValue $reopened 'PacketSizeMiB' ''
        Invoke-SctUiButton $reopened '保存'
        [void](Wait-SctUi 'settings dialog closed' { !(Get-SctOwnedWindow $p.Id '試験の実行支援') })
        Invoke-SctUiButton $trial '設定…'
        Invoke-TrialMenuItem $p.Id '試験の実行支援…'
        $unlimited = Wait-SctUi 'unlimited packet settings' { Get-SctOwnedWindow $p.Id '試験の実行支援' }
        foreach ($fieldId in 'PacketMinutes','PacketSizeMiB') {
            $value = (Get-TrialControl $unlimited $fieldId).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            if (-not [string]::IsNullOrEmpty($value)) { throw ('Blank/unlimited packet limit did not persist: ' + $fieldId) }
        }
        Invoke-SctUiButton $unlimited '保存'
        [void](Wait-SctUi 'unlimited dialog closed' { !(Get-SctOwnedWindow $p.Id '試験の実行支援') })

        $editor = Open-SctCheckpointCreator $p $trial
        Set-SctCollectorText $editor 'チェックポイント名' 'before run'
        Add-SctCheckpointPickerTarget $p $editor $source
        Invoke-SctUiButton $editor '作成'
        [void](Wait-SctUi 'baseline used' { Get-SctUiLabel $trial '比較基準を選んだら「試験開始」を押してください。' })
        $helper = Start-Process -FilePath $helperExe -ArgumentList '-NoProfile -NonInteractive -Command "Start-Sleep -Seconds 120"' -WindowStyle Hidden -PassThru
        Invoke-SctUiButton $trial '試験開始'
        [void](Wait-SctUi 'process observation was started' {
            if ($p.HasExited) { throw ('GUI exited with code ' + $p.ExitCode + ': ' + [IO.File]::ReadAllText($stderr)) }
            try { Get-SctUiLabel $trial '観測中：登録EXE 3 件（第1回）' }
            catch { if (!$p.HasExited) { throw }; throw ('GUI exited with code ' + $p.ExitCode + ': ' + [IO.File]::ReadAllText($stderr)) }
        })
        [IO.File]::AppendAllText($log,' automatically collected')
        Invoke-SctUiButton $trial '合格'
        [void](Wait-SctUi 'verdict and evidence were committed' {
            $row = Read-TrialRows (Join-Path $Work 'diagnostics_result.csv')
            $row.合否 -ceq '合格' -and $row.エビデンス
        })
        $row = Read-TrialRows (Join-Path $Work 'diagnostics_result.csv')
        if ($row.試験手順 -cne 'アプリの稼働中に収集する' -or $row.試験規格 -cne '記録が保存される') {
            throw 'Configured import mapping did not preserve the standard result CSV columns.'
        }
        $evidence = Join-Path $Work $row.エビデンス
        $samples = Get-ChildItem -LiteralPath $evidence -Recurse -File -Filter 'process-diagnostics.csv'
        $events = Get-ChildItem -LiteralPath $evidence -Recurse -File -Filter 'application-events.txt'
        $copied = Get-ChildItem -LiteralPath $evidence -Recurse -File -Filter 'fixture.log'
        if (@($samples).Count -ne 1 -or @($events).Count -ne 1 -or @($copied).Count -ne 1) { throw 'The output is missing an automatic evidence file.' }
        $readings = @(Import-Csv -LiteralPath $samples.FullName)
        $guiSample = $readings | Where-Object { $_.kind -eq 'memory' -and $_.pid -eq $p.Id -and $_.executable -eq $exe } | Select-Object -First 1
        $helperSample = $readings | Where-Object { $_.kind -eq 'memory' -and $_.pid -eq $helper.Id -and $_.executable -eq $helperExe } | Select-Object -First 1
        $missing = $readings | Where-Object { $_.kind -eq 'target_not_observed' -and $_.executable -eq $inactive } | Select-Object -First 1
        if (!$guiSample -or !$helperSample -or !$missing -or [long]$guiSample.working_set_bytes -le 0) { throw 'The registered executables were not distinguished by their full paths.' }
        if ([IO.File]::ReadAllText($copied.FullName) -cne [IO.File]::ReadAllText($log) -or
            !([IO.File]::ReadAllText($events.FullName).Contains('登録EXEの完全パス'))) { throw 'The collection output is inconsistent.' }
        [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'),'PASS: mapped CSV import, saved unlimited capture settings, and enabled diagnostics and verdict-triggered collection exported the process, event log, and original log without a manual collection click.')
    } finally {
        if ($helper) {
            try { if (!$helper.HasExited) { $helper.Kill(); [void]$helper.WaitForExit(5000) } }
            finally { $helper.Dispose() }
        }
        Stop-SctPreferenceFixture $p
    }
}
