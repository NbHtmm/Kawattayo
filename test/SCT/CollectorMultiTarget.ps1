function Invoke-SctCollectorMultiTarget([string]$Package, [string]$Work) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $app = Join-Path $Work 'app'
    $first = Join-Path $Work 'A/logs'
    $second = Join-Path $Work 'B/logs'
    $output = Join-Path $Work 'output'
    foreach ($directory in $first,$second,$output) { [void][IO.Directory]::CreateDirectory($directory) }
    if (Test-Path -LiteralPath $Package -PathType Container) {
        Copy-Item -LiteralPath $Package -Destination $app -Recurse
        $exe = Join-Path $app 'Kawattayo.Avalonia.exe'
    } else {
        [IO.Compression.ZipFile]::ExtractToDirectory($Package,$app)
        $exe = Join-Path $app 'かわったよ.exe'
    }
    $config = Join-Path $Work 'test.ini'
    $firstLog = Join-Path $first 'same.log'
    $secondLog = Join-Path $second 'same.log'
    foreach ($file in $firstLog,$secondLog,$config) { [IO.File]::WriteAllText($file,'old') }
    foreach ($restart in $false,$true) {
        $p = Start-Process -FilePath $exe -ArgumentList '--show-collector' -WindowStyle Hidden -WorkingDirectory $app -PassThru
        try {
            $view = Wait-SctCollector $p ([int]$restart)
            if (!$restart) {
                Set-SctCollectorText $view 'チェックポイント名' 'A・B の開始時点'
                Set-SctCollectorText $view '比較対象パス' ($first + [Environment]::NewLine + $second)
                Invoke-SctUiButton $view 'ファイルを追加…'
                $picker = Wait-SctUi 'native file picker' { Get-SctOwnedWindow $p.Id '比較するファイル' }
                Submit-SctNativePicker $picker $p.Id $config -FilePicker
                [void](Wait-SctUi 'all 3 targets' { Get-SctUiLabel $view '作成前の対象：3件' })
                Invoke-SctUiButton $view 'チェックポイントを作成'
                [void](Wait-SctCollector $p 1)
                [IO.File]::WriteAllText($firstLog,'A log body')
                [IO.File]::WriteAllText($secondLog,'B log body')
                [IO.File]::WriteAllText($config,'config body')
                continue
            }
            Invoke-SctUiButton $view '比較'
            [void](Wait-SctUi 'all 3 differences' {
                Get-SctUiLabel $view '差分・確認不能：3件（確認不能 0件）'
            })
            $a = '更新 ｜ 01-logs ｜ same.log'
            $b = '更新 ｜ 02-logs ｜ same.log'
            $c = '更新 ｜ 03-test.ini ｜ test.ini'
            $filter = $view.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'CollectorTargetFilter'))
            if (!$filter) { throw 'No target filter found.' }
            Set-SctTargetFilter $filter $view '02-logs'
            [void](Wait-SctUi 'filter limits rows to target 2' {
                (Get-SctUiLabel $view $b) -and !(Get-SctUiLabel $view $a) -and !(Get-SctUiLabel $view $c)
            })
            Set-SctTargetFilter $filter $view 'すべての対象'
            (Get-SctDownloadSelection $view $a).Select()
            (Get-SctDownloadSelection $view $b).AddToSelection()
            (Get-SctDownloadSelection $view $c).AddToSelection()
            Submit-SctCollectorDestination $p $view $output
            [void](Wait-SctUi 'all 3 copies written' { Get-SctUiLabel $view '保存 3件 ／ 未保存 0件' -Prefix })
            $paths = @('01-logs/same.log','02-logs/same.log','03-test.ini/test.ini')
            $payloads = @('A log body','B log body','config body')
            for ($i = 0; $i -lt $paths.Count; $i++) {
                if ([IO.File]::ReadAllText((Join-Path $output $paths[$i])) -cne $payloads[$i]) { throw "Wrong copy: $($paths[$i])" }
            }
            [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'),'PASS: one persisted mixed checkpoint, target filter, and three distinct copies.')
        } finally { Stop-SctPreferenceFixture $p }
    }
}

function Set-SctTargetFilter($Filter,$View,[string]$Label) {
    $dropdown = $Filter.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $dropdown.Expand()
    (Get-SctDownloadSelection $View $Label).Select()
    $dropdown.Collapse()
}
