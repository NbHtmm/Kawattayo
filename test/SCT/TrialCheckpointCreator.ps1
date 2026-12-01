function Invoke-SctTrialCheckpointCreator([string]$Package,[string]$Work) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
    Add-SctAppearanceCaptureType
    $app = Join-Path $Work 'app'
    $folderA = Join-Path $Work 'Application A/logs'
    $folderB = Join-Path $Work 'Application B/logs'
    foreach ($folder in $folderA,$folderB) {
        [void][IO.Directory]::CreateDirectory($folder)
        [IO.File]::WriteAllText((Join-Path $folder 'startup.log'),'sample log')
    }
    $config = Join-Path $Work 'application.ini'
    [IO.File]::WriteAllText($config,'fixture=true')
    [IO.Compression.ZipFile]::ExtractToDirectory($Package,$app)
    [IO.File]::WriteAllText((Join-Path $app 'settings.json'),
        '{"Version":1,"KeepInTray":false,"DarkMode":true,"Items":[]}')
    $spec = Join-Path $Work 'sample-test.csv'
    [IO.File]::WriteAllLines($spec, @(
        '試験番号,試験大,試験中,試験小,詳細項目,試験手順,試験規格',
        '01-01-01-01,起動,動作確認,ログ,起動時のログ確認,アプリを起動してログを確認する,起動完了の行があること'
    ), [Text.UTF8Encoding]::new($true))
    $p = Start-SctUnreadApp (Join-Path $app 'かわったよ.exe')
    try {
        $main = Wait-SctUi 'monitor window' { Get-SctMonitorWindow $p }
        Invoke-SctUiButton $main 'ツール ▾'
        Invoke-TrialMenuItem $p.Id '試験ワークスペース'
        $trial = Wait-SctUi 'trial window' { Get-SctOwnedWindow $p.Id 'かわったよ | 試験ワークスペース' }
        Open-TrialCsvDialog $p.Id $trial 'CSVを選択…' '試験項目または結果CSVを選択' $spec
        Select-TrialCase $trial '01-01-01-01  起動時のログ確認'
        $editor = Open-SctCheckpointCreator $p $trial
        if (Get-SctOwnedWindow $p.Id 'かわったよ · 差分収集') { throw 'Trial did not open its own checkpoint creator.' }
        Assert-SctAppearance $p.Id @($editor) '#20242B'
        Set-SctCollectorText $editor 'チェックポイント名' '起動前のログと設定'
        Add-SctCheckpointPickerTarget $p $editor $folderA
        Add-SctCheckpointPickerTarget $p $editor $folderB
        Add-SctCheckpointPickerTarget $p $editor $config -File
        [void](Wait-SctUi 'all three visible paths' {
            (Get-SctUiLabel $editor '対象：3件 ／ 最大32件') -and
                (Get-SctUiLabel $editor $folderA) -and (Get-SctUiLabel $editor $folderB) -and (Get-SctUiLabel $editor $config)
        })
        Save-SctCheckpointWindow $p.Id $editor (Join-Path $Work 'Kawattayo-Checkpoint-Create.png')
        Invoke-SctUiButton $editor '作成'
        [void](Wait-SctUi 'created checkpoint selected as evidence baseline' {
            (Get-SctUiLabel $trial '比較基準を選んだら「試験開始」を押してください。')
        })
        Save-SctCheckpointWindow $p.Id $trial (Join-Path $Work 'Kawattayo-Trial-Checkpoint.png')
        $dismiss = Open-SctCheckpointCreator $p $trial
        Invoke-SctUiButton $dismiss 'キャンセル'
        [void](Wait-SctUi 'cancel leaves baseline unchanged' {
            !(Get-SctOwnedWindow $p.Id 'かわったよ | チェックポイント作成') -and
                ((Get-SctUiLabel $trial '比較基準を選んだら「試験開始」を押してください。'))
        })
        Assert-SctEvidencePanel $p $trial $Work $folderA $folderB
        [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'),
            'PASS SCT-TW-09: dark creator and mixed baseline, cancel, collection summary, preview, search, collapse, embedded event log, evidence diff and historical view.')
    } finally { Stop-SctPreferenceFixture $p }
}

function Save-SctCheckpointWindow([int]$ProcessId,$Window,[string]$Path) {
    $hwnd = [IntPtr]$Window.Current.NativeWindowHandle
    $pidCheck = 0
    $area = [SctAppearanceNative+Rect]::new()
    if (![SctAppearanceNative]::GetWindowThreadProcessId($hwnd,[ref]$pidCheck) -or $pidCheck -ne $ProcessId -or
        ![SctAppearanceNative]::GetWindowRect($hwnd,[ref]$area)) { throw 'Capture requires a fixture-owned window.' }
    $bitmap = [Drawing.Bitmap]::new(($area.Right - $area.Left),($area.Bottom - $area.Top))
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $dc = $graphics.GetHdc()
        try { if (![SctAppearanceNative]::PrintWindow($hwnd,$dc,2)) { throw 'Window capture failed.' } }
        finally { $graphics.ReleaseHdc($dc) }
        $bitmap.Save($Path,[Drawing.Imaging.ImageFormat]::Png)
    } finally { $graphics.Dispose(); $bitmap.Dispose() }
}

function Assert-SctEvidencePanel($Process,$Trial,[string]$Work,[string]$First,[string]$Second) {
    [void](Wait-SctUi 'pre-trial evidence guidance' {
        (Get-SctUiLabel $Trial '比較基準を選んだら「試験開始」を押してください。') -and
        !(Get-SctUiLabel $Trial 'ログを検索')
    })
    $procedure = (Get-SctCollectorEdit $Trial '試験手順本文').Current.BoundingRectangle
    $criteria = (Get-SctCollectorEdit $Trial '試験規格本文').Current.BoundingRectangle
    if ($procedure.IsEmpty -or $criteria.IsEmpty -or [Math]::Abs($procedure.Width - $criteria.Width) -gt 1 -or
        [Math]::Abs($procedure.Height - $criteria.Height) -gt 1) { throw 'Procedure and criteria have unequal viewing areas.' }
    Save-SctCheckpointWindow $Process.Id $Trial (Join-Path $Work 'Kawattayo-Evidence-Before.png')
    Invoke-SctUiButton $Trial '試験開始'
    [void](Wait-SctUi 'collect is enabled on the active trial' {
        $action = Get-SctUiLabel $Trial '変更ファイルを収集'
        $action -and $action.Current.IsEnabled
    })
    [IO.File]::AppendAllText((Join-Path $First 'startup.log'), "`r`n[INFO] device initialization complete")
    [IO.File]::WriteAllText((Join-Path $First 'timings.log'), '[INFO] initialization duration 470 ms')
    [IO.File]::Delete((Join-Path $Second 'startup.log'))
    Invoke-SctUiButton $Trial '変更ファイルを収集'
    [void](Wait-SctUi 'summary distinguishes saved and deleted files' {
        Get-SctUiLabel $Trial '保存 2 件  ·  削除 1 件  ·  未保存 0 件'
    })
    Set-SctCollectorText $Trial 'ログの検索語' 'initialization'
    Invoke-SctUiButton $Trial 'ログを検索'
    [void](Wait-SctUi 'inline match count and displayed preview' {
        $edit = Get-SctCollectorEdit $Trial 'ログプレビュー'
        (Get-SctUiLabel $Trial '1 / 2') -and $edit -and
            $edit.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value.Contains('device initialization complete')
    })
    Save-SctCheckpointWindow $Process.Id $Trial (Join-Path $Work 'Kawattayo-Evidence-Results.png')
    Invoke-SctUiButton $Trial '次の一致'
    [void](Wait-SctUi 'next inline match' {
        $edit = Get-SctCollectorEdit $Trial 'ログプレビュー'
        (Get-SctUiLabel $Trial '2 / 2') -and $edit -and
            $edit.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value.Contains('initialization duration 470 ms')
    })
    Invoke-SctUiButton $Trial '前の一致'
    [void](Wait-SctUi 'previous inline match' { Get-SctUiLabel $Trial '1 / 2' })
    Set-SctCollectorText $Trial 'ログの検索語' 'not-found-in-the-logs'
    Invoke-SctUiButton $Trial 'ログを検索'
    [void](Wait-SctUi 'zero-result search feedback without a results row' {
        (Get-SctUiLabel $Trial '一致なし') -and !(Get-SctUiLabel $Trial '次の一致') -and
            !(Get-SctUiLabel $Trial '結果を閉じる')
    })
    Invoke-SctUiButton $Trial 'エビデンスの折りたたみ'
    [void](Wait-SctUi 'evidence content collapsed' { !(Get-SctUiLabel $Trial '変更ファイルを収集') })
    Invoke-SctUiButton $Trial 'エビデンスの折りたたみ'
    [void](Wait-SctUi 'evidence expanded with same collection' {
        Get-SctUiLabel $Trial '保存 2 件  ·  削除 1 件  ·  未保存 0 件'
    })
    Assert-SctEmbeddedEventLog $Process $Trial
    Assert-SctEvidenceDiff $Process $Trial $Work $First
    Invoke-SctUiButton $Trial '合格'
    [void](Wait-SctUi 'first run complete' { Get-SctUiLabel $Trial '再試験を開始' })
    Invoke-SctUiButton $Trial '再試験を開始'
    [void](Wait-SctUi 'second run no baseline' { Get-SctUiLabel $Trial '比較基準がありません。画像の追加はできます。' })
    Invoke-SctUiButton $Trial '選択した回のエビデンスを閲覧'
    [void](Wait-SctUi 'past evidence view is read-only' {
        (Get-SctUiLabel $Trial '過去の試験結果を表示中。追加・収集はできません。') -and
        !(Get-SctUiLabel $Trial '変更ファイルを収集')
    })
    Invoke-SctUiButton $Trial '最新の試験に戻る'
    [void](Wait-SctUi 'restored active trial' {
        (Get-SctUiLabel $Trial '比較基準がありません。画像の追加はできます。') -and
        !(Get-SctUiLabel $Trial '最新の試験に戻る')
    })
    Invoke-SctUiButton $Trial '不合格'
    [void](Wait-SctUi 'failed outcome completes and saves in one click' {
        $row = Read-TrialRows (Join-Path $Work 'sample-test_result.csv')
        $row.合否 -ceq '不合格' -and $row.完了日時
    })
}

function Assert-SctEmbeddedEventLog($Process,$Trial) {
    Invoke-SctUiButton $Trial 'イベントログ…'
    $dialog = Wait-SctUi 'embedded event log window' { Get-SctOwnedWindow $Process.Id '試験のWindowsイベントログ' }
    [void](Wait-SctUi 'log query finished' {
        $button = Get-SctUiLabel $dialog '再読込'
        $button -and $button.Current.IsEnabled
    })
    $timeResult = Get-SctUiLabel $dialog '試験時間内に重大・エラー・警告は見つかりませんでした。'
    if (!$timeResult) {
        # 試験時間内の偶発イベントは本文を取得せずに件数表示だけを確認する。
        $timeResult = Get-SctUiLabel $dialog '重大・エラー・警告：' -Prefix
    }
    if (!$timeResult) {
        $err = Get-SctUiLabel $dialog '読み込めません：' -Prefix
        throw ('No event query result: ' + $err.Current.Name)
    }
    Invoke-SctUiButton $dialog '閉じる'
    [void](Wait-SctUi 'event dialog closed' { !(Get-SctOwnedWindow $Process.Id '試験のWindowsイベントログ') })
}

function Assert-SctEvidenceDiff($Process,$Trial,[string]$Work,[string]$First) {
    $common = Open-SctExternalIntegrations $Process $Trial 'Gitと連携'
    Assert-SctWinMergeIntegration $Process $common $Work
    $common.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
    $path = Join-Path $First 'startup.log'
    [IO.File]::AppendAllText($path, [Environment]::NewLine + '[INFO] second capture')
    Invoke-SctUiButton $Trial '変更ファイルを収集'
    [void](Wait-SctUi 'second capture contains updated file' {
        $action = Get-SctUiLabel $Trial '変更ファイルを収集'
        $copies = @(Get-ChildItem -LiteralPath (Join-Path $Work 'sample-test_result_evidence/.working') -Recurse -Filter 'startup.log' -File)
        $action -and $action.Current.IsEnabled -and $copies.Count -eq 2
    })
    $row = Wait-SctUi 'target evidence row' { Get-SctUiLabel $Trial '01-logs\startup.log ｜ 収集済み' }
    Show-SctTargetContextMenu $Trial $row $Process.Id
    Invoke-TrialMenuItem $Process.Id '差分'
    $log = Join-Path $Work 'comparison fixture/args.txt'
    [void](Wait-SctUi 'right click diff launched with both historical captures' {
        if (!(Test-Path -LiteralPath $log)) { return }
        try { $argsRead = [IO.File]::ReadAllLines($log) } catch [IO.IOException] { return }
        if ($argsRead.Length -ne 5 -or ($argsRead[0..2] -join ' ') -cne '/wl /wr /u') { return }
        if ($argsRead[3] -ieq $argsRead[4] -or
            [IO.Path]::GetFileName($argsRead[3]) -ne 'startup.log' -or [IO.Path]::GetFileName($argsRead[4]) -ne 'startup.log') { return }
        $previous = [IO.File]::ReadAllText($argsRead[3])
        $recent = [IO.File]::ReadAllText($argsRead[4])
        !$previous.Contains('second capture') -and $recent.Contains('second capture')
    })
}
