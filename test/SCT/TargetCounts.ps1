# Show measured scope size in the packaged registration table and sort by numeric count.
function Invoke-SctTargetCount([string]$Package,[string]$Work) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    [void][IO.Directory]::CreateDirectory($Work)
    $install = Join-Path $Work 'app'
    [IO.Compression.ZipFile]::ExtractToDirectory($Package,$install)
    $exe = Join-Path $install 'かわったよ.exe'
    $targets = @()
    foreach ($spec in @(@{Name='Alpha'; Count=3},@{Name='Beta'; Count=2})) {
        $folder = Join-Path $Work $spec.Name
        [void][IO.Directory]::CreateDirectory($folder)
        foreach ($n in 1..$spec.Count) { [IO.File]::WriteAllText((Join-Path $folder "$n.txt"),'counted file') }
        $targets += @{Id=[Guid]::NewGuid().ToString();Path=$folder;DisplayName=$spec.Name;IsFolder=$true;Recursive=$true}
    }
    $file = Join-Path $Work 'Gamma.txt'
    [IO.File]::WriteAllText($file,'only one file')
    $targets += @{Id=[Guid]::NewGuid().ToString();Path=$file;DisplayName='Gamma';IsFolder=$false}
    $settings = @{Version=1;KeepInTray=$false;LowServerLoad=$false;PollSeconds=5;Items=$targets}
    [IO.File]::WriteAllText((Join-Path $install 'settings.json'),($settings | ConvertTo-Json -Depth 4))

    $p = Start-SctUnreadApp $exe
    try {
        $view = Wait-SctUi 'three targets after initial query' {
            $main = Get-SctMonitorWindow $p
            if ($main -and (Get-SctUiLabel $main '最終巡回 ' -Prefix)) { $main }
        }
        $settings = Open-SctTargetsWindow $view $p
        Assert-SctTargetCountOrder $settings @('Alpha:3','Beta:2','Gamma:1') 'default name order with counted files'
        Invoke-SctUiButton $settings '対象ファイル数'
        Assert-SctTargetCountOrder $settings @('Gamma:1','Beta:2','Alpha:3') 'ascending counts'
        Invoke-SctUiButton $settings '対象ファイル数 ▴'
        Assert-SctTargetCountOrder $settings @('Alpha:3','Beta:2','Gamma:1') 'descending counts'

        foreach ($n in 3..5) { [IO.File]::WriteAllText((Join-Path $Work "Beta/$n.txt"),'new counted file') }
        Invoke-SctUiButton $view '↻ 更新'
        Assert-SctTargetCountOrder $settings @('Beta:5','Alpha:3','Gamma:1') 'updated counts retain descending sort'
        $prefs = Open-SctPreferenceWindow $view $p
        if (Get-SctUiLabel $prefs 'Alpha') { throw 'Target rows should not be inside general settings.' }
        $limitLabel = '登録フォルダごとの監視上限（除外後のファイル数）'
        $limit = Get-SctPreferenceValue $prefs $limitLabel
        if ($limit.Current.Value -ne 50000) { throw 'The default watch file limit changed.' }
        $limit.SetValue(2)
        Invoke-SctUiButton $prefs '上限を適用'
        [void](Wait-SctUi 'over-limit status for both larger folders' { Get-SctUiLabel $view '監視失敗 2件 ›' })
        if (![IO.File]::Exists((Join-Path $Work 'Beta/5.txt'))) { throw 'The scan changed a fixture file.' }
        $limit.SetValue(50000)
        Invoke-SctUiButton $prefs '上限を適用'
        Assert-SctTargetCountOrder $settings @('Beta:5','Alpha:3','Gamma:1') 'normal monitoring recovers after restoring the limit'
        [void](Wait-SctUi 'limit errors cleared' { !(Get-SctUiLabel $view '監視失敗 2件 ›') })
    } finally { Stop-SctPreferenceFixture $p }
    [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'),
        'PASS: registration counts 3,2,1 sorted in both directions; after the second folder grew to 5, it moved to the top without changing the selected sort. Lowering the limit marks both oversized folders unavailable; restoring the limit recovers without changing originals.')
}

function Assert-SctTargetCountOrder($Settings,[string[]]$Expected,[string]$Description) {
    [void](Wait-SctUi $Description {
        $scope = [Windows.Automation.TreeScope]::Descendants
        $property = [Windows.Automation.AutomationElement]::ControlTypeProperty
        $itemType = [Windows.Automation.PropertyCondition]::new($property,[Windows.Automation.ControlType]::ListItem)
        $textType = [Windows.Automation.PropertyCondition]::new($property,[Windows.Automation.ControlType]::Text)
        $actual = @($Settings.FindAll($scope,$itemType) | ForEach-Object {
            $labels = @($_.FindAll($scope,$textType) | ForEach-Object { $_.Current.Name })
            $name = @($labels | Where-Object { $_ -cin 'Alpha','Beta','Gamma' })
            if ($name.Count -eq 1) {
                $count = @($labels | Where-Object { $_ -match '^\d+$' })
                if ($count.Count -eq 1) { "$($name[0]):$($count[0])" }
            }
        })
        $actual.Count -eq $Expected.Count -and ($actual -join '|') -ceq ($Expected -join '|')
    })
}
