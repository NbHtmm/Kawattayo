# Exercise the real workspace window and native CSV pickers in an isolated fixture.
function Invoke-SctTrialResult([string]$Package, [string]$Work) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $app = Join-Path $Work 'app'
    [void][IO.Directory]::CreateDirectory($Work)
    if (Test-Path -LiteralPath $Package -PathType Container) {
        Copy-Item -LiteralPath $Package -Destination $app -Recurse
        $exe = Join-Path $app 'Kawattayo.Avalonia.exe'
    } else {
        [IO.Compression.ZipFile]::ExtractToDirectory($Package,$app)
        $exe = Join-Path $app 'かわったよ.exe'
    }
    [IO.File]::WriteAllText((Join-Path $app 'settings.json'), '{"Version":1,"KeepInTray":false,"Items":[]}')
    $spec = Join-Path $Work 'plan.csv'
    $result = Join-Path $Work 'plan_result.csv'
    $restored = Join-Path $Work 'restored_result.csv'
    $header = '試験番号,試験大,試験中,試験小,詳細項目,試験手順,試験規格'
    $p = Start-SctUnreadApp $exe
    try {
        $main = Wait-SctUi 'monitor window' { Get-SctMonitorWindow $p }
        Invoke-SctUiButton $main 'ツール ▾'
        Invoke-TrialMenuItem $p.Id '試験ワークスペース'
        $workspace = Wait-SctUi 'trial window' { Get-SctOwnedWindow $p.Id 'かわったよ | 試験ワークスペース' }
        Open-TrialCsvDialog $p.Id $workspace 'テンプレート生成…' '試験項目テンプレートの保存先' $spec -Save
        [void](Wait-SctUi 'template with headings' { (Test-Path -LiteralPath $spec) -and [IO.File]::ReadAllText($spec).Trim() -ceq $header })
        [IO.File]::AppendAllText($spec,"01-02-03-04,大,中,小,起動,ボタンを押す,ログが出る" + [Environment]::NewLine)
        $specHash = (Get-FileHash -LiteralPath $spec).Hash
        Open-TrialCsvDialog $p.Id $workspace 'CSVを選択…' '試験項目または結果CSVを選択' $spec
        [void](Wait-SctUi 'new CSV and backup' { (Test-Path -LiteralPath $result) -and (Test-Path -LiteralPath ($result + '.bak')) })
        Select-TrialCase $workspace '01-02-03-04  起動'
        Invoke-SctUiButton $workspace '手順・規格を編集…'
        $edit = Wait-SctUi 'edit dialog' { Get-SctOwnedWindow $p.Id '試験項目を編集' }
        $procedure = '改訂した手順,' + [Environment]::NewLine + '"スイッチ"を押す'
        Set-TrialValue $edit 'TrialCaseField5' $procedure
        Invoke-SctUiButton $edit '保存'
        [void](Wait-SctUi 'edited procedure saved' { (Read-TrialRows $result).試験手順.Replace([string][char]13, "") -ceq $procedure.Replace([string][char]13, "") })
        $gitHistory = Link-SctTrialGit $p $workspace $Work
        Invoke-SctUiButton $workspace 'SHAを選択 ▾'
        Invoke-TrialMenuItem $p.Id 'さらに前のコミット…'
        $older = Wait-SctUi 'older Git commits dialog' { Get-SctOwnedWindow $p.Id 'Gitコミット履歴' }
        [void](Wait-SctUi 'older list starts at commit 21' { Get-SctUiLabel $older '21 ～ 24 件目' })
        (Get-SctDownloadSelection $older ($gitHistory[4].Substring(0,8) + '  Trial commit 04')).Select()
        Invoke-SctUiButton $older 'このSHAを選択'
        $linkedSha = $gitHistory[4]
        $selectedLabel = 'SHA：' + $linkedSha.Substring(0,8) + ' ▾'
        [void](Wait-SctUi 'selected SHA queued for next run' { Get-SctUiLabel $workspace $selectedLabel })
        Invoke-SctUiButton $workspace '試験開始'
        [void](Wait-SctUi 'trial started and automatically saved the linked HEAD' {
            (Get-SctUiLabel $workspace '不合格') -and (Read-TrialRows $result).'Git SHA' -ceq $linkedSha
        })
        Invoke-SctUiButton $workspace $selectedLabel
        Invoke-TrialMenuItem $p.Id ($gitHistory[5].Substring(0,8) + '  Trial commit 05')
        [void](Wait-SctUi '20th newest commit is selectable and saved' { (Read-TrialRows $result).'Git SHA' -ceq $gitHistory[5] })
        $sha = 'a' * 40
        Invoke-SctUiButton $workspace '設定…'
        Invoke-TrialMenuItem $p.Id 'Git SHAを手入力…'
        $git = Wait-SctUi 'Git SHA dialog' { Get-SctOwnedWindow $p.Id '試験したGitコミット' }
        Set-TrialValue $git 'TrialShaText' $sha
        Invoke-SctUiButton $git 'このSHAを記録'
        [void](Wait-SctUi 'Git SHA persisted' { (Read-TrialRows $result).'Git SHA' -ceq $sha })
        $locked = [IO.File]::Open($result,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
        try {
            Set-TrialValue $workspace 'TrialResultText' '保存を一時保留した結果'
            [void](Wait-SctUi 'unsaved status while file is held' { Get-SctUiLabel $workspace '未保存' })
        } finally { $locked.Dispose() }
        Invoke-SctUiButton $workspace '保存を再試行'
        [void](Wait-SctUi 'retained text saved after unlock' { (Read-TrialRows $result).試験結果 -ceq '保存を一時保留した結果' })
        Set-TrialValue $workspace 'TrialResultText' '自動保存された試験結果'
        [void](Wait-SctUi 'result autosaved' { (Read-TrialRows $result).試験結果 -ceq '自動保存された試験結果' })
        Invoke-SctUiButton $workspace '合格'
        [void](Wait-SctUi 'pass is persisted' {
            $row = Read-TrialRows $result
            $row.合否 -ceq '合格' -and $row.完了日時 -and $row.試験結果 -ceq '自動保存された試験結果'
        })
        Invoke-SctUiButton $workspace '挿入…'
        $insert = Wait-SctUi 'insert dialog' { Get-SctOwnedWindow $p.Id '試験項目を挿入' }
        Set-TrialValue $insert 'TrialCaseField0' '01-02-03-05'
        Set-TrialValue $insert 'TrialCaseField4' '追加項目'
        Invoke-SctUiButton $insert '保存'
        [void](Wait-SctUi 'inserted case saved' { @(Read-TrialRows $result).Count -eq 2 })
        Invoke-SctUiButton $workspace '削除…'
        $delete = Wait-SctUi 'delete dialog' { Get-SctOwnedWindow $p.Id '試験項目を削除' }
        Invoke-SctUiButton $delete '項目を削除する'
        [void](Wait-SctUi 'deleted case removed while backup keeps it' { @(Read-TrialRows $result).Count -eq 1 })
        Stop-SctPreferenceFixture $p
        $p = $null
        $cleanApp = Join-Path $Work 'clean'
        [void][IO.Directory]::CreateDirectory($cleanApp)
        Get-ChildItem -LiteralPath $app -File | Where-Object {
            $_.Extension -in '.exe','.dll','.json' -and $_.Name -ne 'settings.json'
        } | Copy-Item -Destination $cleanApp
        [IO.File]::WriteAllText((Join-Path $cleanApp 'settings.json'), '{"Version":1,"KeepInTray":false,"Items":[]}')
        $p = Start-SctUnreadApp (Join-Path $cleanApp ([IO.Path]::GetFileName($exe)))
        $main = Wait-SctUi 'clean monitor window' { Get-SctMonitorWindow $p }
        Invoke-SctUiButton $main 'ツール ▾'
        Invoke-TrialMenuItem $p.Id '試験ワークスペース'
        $workspace = Wait-SctUi 'clean trial window' { Get-SctOwnedWindow $p.Id 'かわったよ | 試験ワークスペース' }
        Open-TrialCsvDialog $p.Id $workspace 'CSVを選択…' '試験項目または結果CSVを選択' $result
        Select-TrialCase $workspace '01-02-03-04  起動'
        [void](Wait-SctUi 'result loaded without previous database' {
            $value = (Get-TrialControl $workspace 'TrialResultText').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
            $value.Current.Value -ceq '自動保存された試験結果' -and
                (Get-SctUiLabel $workspace '01-02-03-04  起動  ｜ 第1回  合格' -Prefix)
        })
        Open-TrialCsvDialog $p.Id $workspace 'バックアップから復元…' '復元する結果CSVのバックアップ' ($result + '.bak')
        $picker = Wait-SctUi 'backup restore destination' { Get-SctOwnedWindow $p.Id '復元した結果CSVの保存先' }
        Submit-TrialSave $p.Id $picker $restored
        [void](Wait-SctUi 'restored backup is a separate CSV' {
            (Test-Path -LiteralPath $restored) -and @(Read-TrialRows $restored).Count -eq 2 -and
            @(Read-TrialRows $result).Count -eq 1 -and (Get-FileHash -LiteralPath $spec).Hash -eq $specHash
        })
        if ((Read-TrialRows $restored | Select-Object -First 1).合否 -cne '合格') { throw 'Restored verdict is wrong' }
        [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'), 'PASS template, original unchanged, edit, autosave, one-click pass, recent, older and manual SHA, insert, delete and recovery.')
    } finally { if ($p) { Stop-SctPreferenceFixture $p } }
}

function Read-TrialRows([string]$path) {
    $file = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read,
        ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try {
        $reader = [IO.StreamReader]::new($file)
        try { $reader.ReadToEnd() | ConvertFrom-Csv } finally { $reader.Dispose() }
    } finally { $file.Dispose() }
}

function Invoke-TrialMenuItem([int]$processId, [string]$label) {
    $item = Wait-SctUi "menu choice $label" {
        $type = [Windows.Automation.AutomationElement]
        $condition = [Windows.Automation.AndCondition]::new(
            [Windows.Automation.PropertyCondition]::new($type::NameProperty, $label),
            [Windows.Automation.PropertyCondition]::new($type::ProcessIdProperty, $processId))
        $type::RootElement.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
    }
    $item.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Open-TrialCsvDialog([int]$processId,$window,[string]$label,[string]$title,[string]$path,[switch]$Save) {
    Invoke-SctUiButton $window '試験項目インポート ▾'
    Invoke-TrialMenuItem $processId $label
    $picker = Wait-SctUi "native picker $title" { Get-SctOwnedWindow $processId $title }
    if ($Save) { Submit-TrialSave $processId $picker $path }
    else { Submit-SctNativePicker $picker $processId $path -FilePicker }
}

function Submit-TrialSave([int]$processId,$picker,[string]$path) {
    $scope = [Windows.Automation.TreeScope]::Descendants
    $type = [Windows.Automation.AutomationElement]
    $name = $picker.FindFirst($scope, [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new($type::AutomationIdProperty,'1001'),
        [Windows.Automation.PropertyCondition]::new($type::ClassNameProperty,'Edit')))
    $submit = $picker.FindFirst($scope, [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new($type::AutomationIdProperty,'1'),
        [Windows.Automation.PropertyCondition]::new($type::ClassNameProperty,'Button')))
    Submit-SctLicenseSave $processId $name $submit $path
}

function Select-TrialCase($workspace,[string]$label) {
    $row = Wait-SctUi "trial case $label" { Get-SctUiLabel $workspace $label }
    $selection = $null
    while ($row -and !$row.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern,[ref]$selection)) {
        $row = [Windows.Automation.TreeWalker]::RawViewWalker.GetParent($row)
    }
    if (!$selection) { throw 'Could not select the trial case' }
    $selection.Select()
}

function Get-TrialControl($window,[string]$id) {
    Wait-SctUi "control $id" {
        $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$id))
    }
}

function Set-TrialValue($window,[string]$id,[string]$value) {
    (Get-TrialControl $window $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}

function Link-SctTrialGit($Process,$Workspace,[string]$Work) {
    $folder = Join-Path $Work 'trial-git'
    [void][IO.Directory]::CreateDirectory($folder)
    & git -C $folder init -q
    if ($LASTEXITCODE -ne 0) { throw 'Cannot initialize fixture Git repository.' }
    $history = @{}
    foreach ($n in 1..24) {
        $subject = 'Trial commit {0:00}' -f $n
        & git -C $folder -c user.name=Kawattayo-SCT -c user.email=test@example.invalid -c commit.gpgsign=false commit -q --allow-empty -m $subject
        if ($LASTEXITCODE -ne 0) { throw 'Cannot create fixture commit.' }
        $history[$n] = (& git -C $folder rev-parse HEAD).Trim()
    }
    Invoke-SctUiButton $Workspace 'Gitと連携'
    $dialog = Wait-SctUi 'Git setup' { Get-SctOwnedWindow $Process.Id 'Git連携設定' }
    Set-SctCollectorText $dialog 'Gitリポジトリのパス' 'relative'
    Invoke-SctUiButton $dialog '連携する'
    [void](Wait-SctUi 'reject relative paths without saving' {
        Get-SctUiLabel $dialog '連携できません：フォルダを絶対パスで指定してください。'
    })
    Set-SctCollectorText $dialog 'Gitリポジトリのパス' $folder
    Invoke-SctUiButton $dialog '連携する'
    [void](Wait-SctUi 'Git linked' { Get-SctUiLabel $Workspace 'Git連携済' })
    Invoke-SctUiButton $Workspace 'Git連携済'
    $dialog = Wait-SctUi 'Git setup can be opened again' { Get-SctOwnedWindow $Process.Id 'Git連携設定' }
    $value = (Get-SctCollectorEdit $dialog 'Gitリポジトリのパス').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    if ($value.Current.Value -ine $folder) { throw 'The configured repository is not selected when editing.' }
    Invoke-SctUiButton $dialog '連携を解除'
    [void](Wait-SctUi 'Git unlinked' { Get-SctUiLabel $Workspace 'Gitと連携' })
    Invoke-SctUiButton $Workspace 'Gitと連携'
    $dialog = Wait-SctUi 'Git setup to reconnect' { Get-SctOwnedWindow $Process.Id 'Git連携設定' }
    Set-SctCollectorText $dialog 'Gitリポジトリのパス' $folder
    Invoke-SctUiButton $dialog '連携する'
    [void](Wait-SctUi 'Git reconnected' { Get-SctUiLabel $Workspace 'Git連携済' })
    return $history
}
