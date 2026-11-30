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
        '試験番号,試験大,試験中,試験小,詳細項目,試験手順,試験規格',
        '01-01-01-01,起動,観測,診断,動作記録,アプリの稼働中に収集する,記録が保存される'
    ),[Text.UTF8Encoding]::new($true))
    $exe = Join-Path $app 'かわったよ.exe'
    $p = Start-SctUnreadApp $exe
    try {
        $main = Wait-SctUi 'monitor' { Get-SctMonitorWindow $p }
        Invoke-SctUiButton $main 'ツール ▾'
        Invoke-TrialMenuItem $p.Id '試験ワークスペース'
        $trial = Wait-SctUi 'trial workspace' { Get-SctOwnedWindow $p.Id 'かわったよ | 試験ワークスペース' }
        Open-TrialCsvDialog $p.Id $trial 'CSVを選択…' '試験項目または結果CSVを選択' $spec
        Select-TrialCase $trial '01-01-01-01  動作記録'

        Invoke-SctUiButton $trial '設定…'
        Invoke-TrialMenuItem $p.Id '試験の実行支援…'
        $options = Wait-SctUi 'diagnostics settings' { Get-SctOwnedWindow $p.Id '試験の実行支援' }
        Set-TrialValue $options 'TrialDiagnosticsExecutable' $exe
        $automatic = Get-SctUiLabel $options '合格・不合格を確定する前に差分を収集する'
        $automatic.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
        Invoke-SctUiButton $options '保存'
        [void](Wait-SctUi 'settings saved' { Get-SctUiLabel $trial '実行支援の設定を保存しました。次の試験から適用します。' })

        $editor = Open-SctCheckpointCreator $p $trial
        Set-SctCollectorText $editor 'チェックポイント名' 'before run'
        Add-SctCheckpointPickerTarget $p $editor $source
        Invoke-SctUiButton $editor '作成'
        [void](Wait-SctUi 'baseline used' { Get-SctUiLabel $trial '比較基準を選んだら「試験開始」を押してください。' })
        Invoke-SctUiButton $trial '試験開始'
        [void](Wait-SctUi 'process observation was started' { Get-SctUiLabel $trial '観測中：かわったよ.exe' -Prefix })
        [IO.File]::AppendAllText($log,' automatically collected')
        Invoke-SctUiButton $trial '合格'
        [void](Wait-SctUi 'verdict and evidence were committed' {
            $row = Read-TrialRows (Join-Path $Work 'diagnostics_result.csv')
            $row.合否 -ceq '合格' -and $row.エビデンス
        })
        $row = Read-TrialRows (Join-Path $Work 'diagnostics_result.csv')
        $evidence = Join-Path $Work $row.エビデンス
        $samples = Get-ChildItem -LiteralPath $evidence -Recurse -File -Filter 'process-diagnostics.csv'
        $events = Get-ChildItem -LiteralPath $evidence -Recurse -File -Filter 'application-events.txt'
        $copied = Get-ChildItem -LiteralPath $evidence -Recurse -File -Filter 'fixture.log'
        if (@($samples).Count -ne 1 -or @($events).Count -ne 1 -or @($copied).Count -ne 1) { throw 'The output is missing an automatic evidence file.' }
        $readings = @(Import-Csv -LiteralPath $samples.FullName | Where-Object { $_.kind -eq 'memory' -and $_.pid -eq $p.Id })
        if ($readings.Count -eq 0 -or [long]$readings[0].working_set_bytes -le 0) { throw 'No memory sample for the exact fixture executable.' }
        if ([IO.File]::ReadAllText($copied.FullName) -cne [IO.File]::ReadAllText($log) -or
            !([IO.File]::ReadAllText($events.FullName).Contains('登録EXEの完全パス'))) { throw 'The collection output is inconsistent.' }
        [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'),'PASS: enabled diagnostics and verdict-triggered collection exported the process, event log, and original log without a manual collection click.')
    } finally { Stop-SctPreferenceFixture $p }
}
