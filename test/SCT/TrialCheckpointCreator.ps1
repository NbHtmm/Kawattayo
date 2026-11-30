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
            Get-SctUiLabel $trial '起動前のログと設定 / 3対象 / ' -Prefix
        })
        Save-SctCheckpointWindow $p.Id $trial (Join-Path $Work 'Kawattayo-Trial-Checkpoint.png')
        $dismiss = Open-SctCheckpointCreator $p $trial
        Invoke-SctUiButton $dismiss 'キャンセル'
        [void](Wait-SctUi 'cancel leaves baseline unchanged' {
            !(Get-SctOwnedWindow $p.Id 'かわったよ | チェックポイント作成') -and
                (Get-SctUiLabel $trial '起動前のログと設定 / 3対象 / ' -Prefix)
        })
        [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'),
            'PASS SCT-TW-09: trial opens dark creator, picks two folders and a file, selects saved baseline, and supports cancel.')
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
