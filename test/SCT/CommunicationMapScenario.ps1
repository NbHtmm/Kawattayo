# 配布 EXE を UI Automation で操作する。記録は架空、送信は 127.0.0.1 に限る。
function Find-SctMapControl($Scope,[string]$Id,[string]$Name,[int]$OwnerId = 0) {
    $element = [Windows.Automation.AutomationElement]
    $terms = [Collections.Generic.List[Windows.Automation.Condition]]::new()
    if ($Id) { $terms.Add([Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty,$Id)) }
    if ($Name) { $terms.Add([Windows.Automation.PropertyCondition]::new($element::NameProperty,$Name)) }
    if ($OwnerId) { $terms.Add([Windows.Automation.PropertyCondition]::new($element::ProcessIdProperty,$OwnerId)) }
    $criterion = if ($terms.Count -eq 1) { $terms[0] } else { [Windows.Automation.AndCondition]::new($terms.ToArray()) }
    foreach ($match in $Scope.FindAll([Windows.Automation.TreeScope]::Descendants,$criterion)) {
        if (!$match.Current.IsOffscreen) { return $match }
    }
}

function Get-SctMapControl($Scope,[string]$Id,[string]$Name,[int]$OwnerId = 0) {
    Wait-SctUi "visible map control $Id $Name" { Find-SctMapControl $Scope $Id $Name $OwnerId }
}

function Invoke-SctMapButton($Scope,[string]$Id,[string]$Name,[int]$OwnerId = 0) {
    $button = Get-SctMapControl $Scope $Id $Name $OwnerId
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Set-SctMapText($Scope,[string]$Id,[string]$Text,[int]$OwnerId = 0) {
    $box = Get-SctMapControl $Scope $Id '' $OwnerId
    $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($Text)
}

function Get-SctMapText($Scope,[string]$Id,[int]$OwnerId = 0) {
    $box = Get-SctMapControl $Scope $Id '' $OwnerId
    $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
}

function Assert-SctMapLabel($Map,[string]$Id,[string]$Text) {
    [void](Get-SctMapControl $Map $Id $Text)
}

function Write-SctMapPacketFile([string]$Path,[int]$PacketCount,[int]$HostNumber = 1,[switch]$AlternateHost) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    $writer = [IO.BinaryWriter]::new([IO.File]::Create($Path))
    try {
        # PCAP v2.4 / Ethernet. TEST-NET addresses and synthetic UDP data.
        $writer.Write([byte[]]@(212,195,178,161,2,0,4,0,0,0,0,0,0,0,0,0,255,255,0,0,1,0,0,0))
        for ($i=0; $i -lt $PacketCount; $i++) {
            [byte[]]$frame = @(0,0,0,0,0,0,0,0,0,0,0,0,8,0,69,0,0,30,0,0,0,0,64,17,0,0,
                192,0,2,$HostNumber,192,0,2,2,4,210,22,46,0,10,0,0,161,66)
            if ($i % 2 -eq 1) {
                $frame[29] = 2
                $frame[33] = $HostNumber
                $frame[34] = 22
                $frame[35] = 46
                $frame[36] = 4
                $frame[37] = 210
                $frame[42] = 1
            }
            if ($AlternateHost -and $i -eq 1) { $frame[33] = 3 }
            $writer.Write([int]1700000000)
            $writer.Write([int](1000 * ($i * 2 + $HostNumber)))
            $writer.Write([int]$frame.Length)
            $writer.Write([int]$frame.Length)
            $writer.Write($frame)
        }
    } finally { $writer.Dispose() }
}

function Open-SctMapPicker($Map,[int]$OwnerId,[switch]$Folder) {
    Invoke-SctMapButton $Map 'MapRecordingMenu'
    $root = [Windows.Automation.AutomationElement]::RootElement
    $id = if ($Folder) { 'MapReplayOpenFolders' } else { 'MapReplayOpen' }
    Invoke-SctMapButton $root $id '' $OwnerId
    $title = if ($Folder) { '採取フォルダを開く（PCごとのフォルダまたはその親）' }
        else { '通信記録を開く（ETL・PCAPNG・PCAP を複数選択）' }
    Wait-SctUi "map native picker $title" { Get-SctOwnedWindow $OwnerId $title }
}

function Open-SctMapRecording($Map,[int]$OwnerId,[string]$Path,[switch]$Folder) {
    $picker = Open-SctMapPicker $Map $OwnerId -Folder:$Folder
    Submit-SctNativePicker $picker $OwnerId $Path -FilePicker:(!$Folder)
    if ($Folder) {
        # Windows may first navigate into the folder, then accept it on the second submit.
        $title = '採取フォルダを開く（PCごとのフォルダまたはその親）'
        $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'1001')
        $watch = [Diagnostics.Stopwatch]::StartNew()
        do {
            $dialog = Get-SctOwnedWindow $OwnerId $title
            if (!$dialog) { break }
            $address = $dialog.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
            if ($address -and $address.Current.Name.EndsWith($Path,[StringComparison]::OrdinalIgnoreCase)) {
                Submit-SctNativePicker $dialog $OwnerId $Path
                break
            }
            Start-Sleep -Milliseconds 150
        } while ($watch.Elapsed.TotalSeconds -lt 4)
    }
    Assert-SctMapLabel $Map 'MapCaptureMode' '記録再生'
}

function Assert-SctMapVisibility($Map,[string]$Present,[string]$Absent) {
    [void](Get-SctMapControl $Map $Present)
    if (Find-SctMapControl $Map $Absent) { throw "Another mode's control is visible: $Absent" }
}

function Close-SctMapPicker($Picker) {
    $Picker.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
}

function Save-SctMapWindow($Map,[int]$OwnerId,[string]$Path) {
    Add-Type -AssemblyName System.Drawing
    Add-SctAppearanceCaptureType
    $handle = [IntPtr]$Map.Current.NativeWindowHandle
    $verified = 0
    $box = [SctAppearanceNative+Rect]::new()
    if (![SctAppearanceNative]::GetWindowThreadProcessId($handle,[ref]$verified) -or $verified -ne $OwnerId -or
        ![SctAppearanceNative]::GetWindowRect($handle,[ref]$box)) { throw 'Cannot verify fixture screenshot window.' }
    $bitmap = [Drawing.Bitmap]::new(($box.Right-$box.Left),($box.Bottom-$box.Top))
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $dc = $graphics.GetHdc()
        try {
            if (![SctAppearanceNative]::PrintWindow($handle,$dc,2)) { throw 'Fixture screenshot failed.' }
        } finally { $graphics.ReleaseHdc($dc) }
        $bitmap.Save($Path,[Drawing.Imaging.ImageFormat]::Png)
    } finally { $graphics.Dispose(); $bitmap.Dispose() }
}

function Test-SctMapLivePause($Map) {
    Assert-SctMapLabel $Map 'MapCaptureMode' 'ライブ観測'
    Assert-SctMapVisibility $Map 'MapCaptureAll' 'MapReplayPlay'
    Invoke-SctMapButton $Map 'MapPauseDisplay'
    Assert-SctMapLabel $Map 'MapStatus' '表示を一時停止中'
    Invoke-SctMapButton $Map 'MapPauseDisplay' '表示を再開'
    Assert-SctMapLabel $Map 'MapPauseDisplay' '表示を一時停止'
    [void](Wait-SctUi 'snapshot after resuming' {
        $state = Find-SctMapControl $Map 'MapStatus'
        if ($state -and $state.Current.Name -match '^更新 \d{2}:') { $state }
    })
}

function Test-SctMapChildSettings($Map,$Process,[string]$Install,[string]$Work) {
    Invoke-SctMapButton $Map 'CommunicationMapSettings'
    $settings = Wait-SctUi 'communication-specific settings dialog' {
        Get-SctOwnedWindow $Process.Id '通信マップの設定'
    }
    $auto = (Get-SctMapControl $settings '' '通信マップを開いている間は常に観測').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    $auto.Toggle()
    $interval = Get-SctMapControl $settings 'MapConnectionInterval'
    if ($interval.Current.IsEnabled) { throw 'Automatic observation must disable connection interval.' }
    Invoke-SctMapButton $settings '' 'キャンセル'
    Assert-SctMapLabel $Map 'MapObservationStatus' '観測オフ'

    Invoke-SctMapButton $Map 'CommunicationMapSettings'
    $settings = Wait-SctUi 'reopened communication-specific settings dialog' {
        Get-SctOwnedWindow $Process.Id '通信マップの設定'
    }
    if (!(Get-SctMapControl $settings 'MapConnectionInterval').Current.IsEnabled) { throw 'Cancel applied the automatic setting.' }
    $udp = (Get-SctMapControl $settings '' 'UDPポートと通信線を表示').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    $udp.Toggle()
    Save-SctMapWindow $settings $Process.Id (Join-Path $Work 'map-settings.png')
    Invoke-SctMapButton $settings '' '保存'
    $filter = (Get-SctMapControl $Map 'MapIncludeUdp').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if ($filter.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off) { throw 'UDP display setting did not reach the map.' }
    $saved = [IO.File]::ReadAllText((Join-Path $Install 'communication-map.json')) | ConvertFrom-Json
    if ($saved.Display.AlwaysObserve -ne $false -or $saved.Display.ShowUdp -ne $false) { throw 'Incorrect map preferences persisted.' }

    $common = Open-SctCommonSettings $Map $Process
    $theme = (Get-SctMapControl $common '' 'ダークモード').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if ($theme.Current.ToggleState -ne [Windows.Automation.ToggleState]::On) { throw 'Common settings did not inherit dark mode.' }
    $theme.Toggle()
    Assert-SctAppearance $Process.Id @($Map,$common) '#F5F6F8'
    $theme.Toggle()
    Assert-SctAppearance $Process.Id @($Map,$common) '#20242B'
    $common.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
    Assert-SctMapLabel $Map 'MapCaptureMode' 'ライブ観測'
}

function Test-SctMapCaptureOptions($Map,[int]$OwnerId,[string]$Install) {
    $root = [Windows.Automation.AutomationElement]::RootElement
    Invoke-SctMapButton $Map 'MapCaptureOptions'
    Set-SctMapText $root 'MapCaptureMinutes' 'invalid' $OwnerId
    Set-SctMapText $root 'MapCaptureSize' '64' $OwnerId
    Invoke-SctMapButton $root 'MapCaptureOptionsClose' '' $OwnerId

    # 無効な設定はネイティブ採取を一切開始せず、修正用パネルに戻る。
    Invoke-SctMapButton $Map 'MapCaptureAll'
    $null = Get-SctMapControl $root 'MapPacketCaptureMethod' '' $OwnerId
    $ownerMethod = Get-SctMapControl $root 'MapExeCaptureMethod' '' $OwnerId
    $ownerDrop = $ownerMethod.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $ownerDrop.Expand()
    $netshOwner = Get-SctMapControl $root 'MapOwnerOptionNetsh' '' $OwnerId
    $netshOwner.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $ownerDrop.Collapse()
    $null = Get-SctMapControl $root '' 'netsh の1セッションで両方を記録します。' $OwnerId
    Invoke-SctMapButton $root 'MapCaptureConfirm' '' $OwnerId
    $message = Get-SctMapControl $Map 'MapCaptureStatus'
    if ($message.Current.Name -notmatch '時間|分') { throw "Expected time validation: $($message.Current.Name)" }
    if ((Get-SctMapText $root 'MapCaptureSize' $OwnerId) -ne '64' -or
        (Get-SctMapText $root 'MapCaptureMinutes' $OwnerId) -ne 'invalid') { throw 'Capture edits were lost.' }
    Set-SctMapText $root 'MapCaptureMinutes' '5' $OwnerId
    Invoke-SctMapButton $root 'MapCaptureOptionsClose' '' $OwnerId
    Assert-SctMapLabel $Map 'MapCaptureMode' 'ライブ観測'
    if (Test-Path -LiteralPath (Join-Path $Install 'captures')) { throw 'Invalid settings unexpectedly produced a recording.' }
}

function Test-SctMapDisplaySet($Map,[int]$OwnerId,[string]$Install) {
    $root = [Windows.Automation.AutomationElement]::RootElement
    Invoke-SctMapButton $Map 'MapNewDisplaySet'
    Set-SctMapText $root 'MapDisplaySetName' '試験セット A' $OwnerId
    Invoke-SctMapButton $root 'MapCreateDisplaySet' '' $OwnerId
    $sets = Get-SctMapControl $Map 'MapDisplaySets'
    $selected = $sets.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
    if (@($selected).Count -ne 1 -or $selected[0].Current.Name -ne '試験セット A') { throw 'New display set was not selected.' }
    $data = [IO.File]::ReadAllText((Join-Path $Install 'communication-map.json')) | ConvertFrom-Json
    if ('試験セット A' -cnotin $data.Groups.PSObject.Properties.Name) { throw 'Display set not saved to this installation.' }
}

function Test-SctMapZoom($Map) {
    Assert-SctMapLabel $Map 'MapZoomPercent' '100%'
    Invoke-SctMapButton $Map 'MapZoomIn'
    Assert-SctMapLabel $Map 'MapZoomPercent' '115%'
    Invoke-SctMapButton $Map 'MapZoomActual'
    Assert-SctMapLabel $Map 'MapZoomPercent' '100%'
    Invoke-SctMapButton $Map 'MapZoomOut'
    Assert-SctMapLabel $Map 'MapZoomPercent' '87%'
    Invoke-SctMapButton $Map 'MapZoomActual'
    Assert-SctMapLabel $Map 'MapZoomPercent' '100%'
}

function Test-SctMapStep($Map) {
    Assert-SctMapVisibility $Map 'MapReplayPlay' 'MapCaptureAll'
    Assert-SctMapLabel $Map 'MapReplayCurrent' '1 / 3'
    Invoke-SctMapButton $Map 'MapReplayNext'
    Assert-SctMapLabel $Map 'MapReplayCurrent' '2 / 3'
    Assert-SctMapLabel $Map 'MapReplayDirection' 'UDP  192.0.2.2:5678 → 192.0.2.1:1234'
    Invoke-SctMapButton $Map 'MapReplayPrevious'
    Assert-SctMapLabel $Map 'MapReplayCurrent' '1 / 3'
    Assert-SctMapLabel $Map 'MapReplayDirection' 'UDP  192.0.2.1:1234 → 192.0.2.2:5678'
}

function Test-SctMapSequenceExport($Map,[int]$OwnerId,[string]$Work) {
    Invoke-SctMapButton $Map 'MapReplaySequence'
    $diagram = Wait-SctUi 'recorded sequence diagram' { Get-SctOwnedWindow $OwnerId '通信シーケンス図' }
    Invoke-SctMapButton $diagram 'MapReplaySequenceExport'
    $picker = Wait-SctUi 'PlantUML save picker' { Get-SctOwnedWindow $OwnerId '通信シーケンス図をPlantUMLで保存' }
    $path = Join-Path $Work 'sequence.puml'
    Submit-SctNativePicker $picker $OwnerId $path -SavePicker
    $null = Wait-SctUi 'PlantUML saved' {
        $status = Find-SctMapControl $diagram 'MapReplaySequenceExportStatus'
        $status -and $status.Current.Name -eq '3 パケットの図を保存しました。'
    }
    $arrows = @([IO.File]::ReadAllLines($path,[Text.UTF8Encoding]::new($false,$true)) | Where-Object { $_ -match '^P\d+ -> P\d+ : ' })
    if ($arrows.Count -ne 3 -or $arrows[0] -notlike 'P1 -> P2 : *' -or $arrows[1] -notlike 'P2 -> P1 : *') {
        throw 'PlantUML did not contain the three packets in recorded direction.'
    }
    $diagram.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
}

function Test-SctMapSeek($Map) {
    Assert-SctMapLabel $Map 'MapReplayPlay' '再生'
    Assert-SctMapLabel $Map 'MapReplayPrevious' '前のパケット'
    Assert-SctMapLabel $Map 'MapReplayNext' '次のパケット'
    $seekControl = Get-SctMapControl $Map 'MapReplaySeek'
    $position = (Get-SctMapControl $Map 'MapReplayCurrent').Current.BoundingRectangle
    $play = (Get-SctMapControl $Map 'MapReplayPlay').Current.BoundingRectangle
    $range = $seekControl.Current.BoundingRectangle
    $centerY = $range.Top + $range.Height / 2
    if ($range.Width -lt 90 -or $range.Left -lt $play.Right -or $position.Left -lt $range.Right -or
        [Math]::Abs($centerY - ($play.Top + $play.Height / 2)) -gt 12 -or
        [Math]::Abs($centerY - ($position.Top + $position.Height / 2)) -gt 12) {
        throw 'Playback buttons, seek slider and packet position are not on the same row.'
    }
    $seek = $seekControl.GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern)
    if ($seek.Current.Maximum -ne 2) { throw 'Seek range is not three packets.' }
    $seek.SetValue(2)
    Assert-SctMapLabel $Map 'MapReplayCurrent' '3 / 3'
    $seek.SetValue(1)
    Assert-SctMapLabel $Map 'MapReplayCurrent' '2 / 3'
    Assert-SctMapLabel $Map 'MapReplayDirection' 'UDP  192.0.2.2:5678 → 192.0.2.1:1234'
}

# 別の相手に向かう線とピンが、初期位置のまま全体表示に現れる。
function Test-SctMapOverview($Map) {
    Assert-SctMapLabel $Map 'MapReplayCurrent' '1 / 3'
    $pin = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, 'MapTopologyPin')
    $scope = [Windows.Automation.TreeScope]::Descendants
    $before = $Map.FindAll($scope, $pin).Count
    $toggle = (Get-SctMapControl $Map 'MapReplayAllParticipants').GetCurrentPattern(
        [Windows.Automation.TogglePattern]::Pattern)
    $toggle.Toggle()
    [void](Wait-SctUi 'pins of later packets shown at the start' { $Map.FindAll($scope, $pin).Count -gt $before })
    Assert-SctMapLabel $Map 'MapReplayCurrent' '1 / 3'
    $toggle.Toggle()
    [void](Wait-SctUi 'pins follow playback again' { $Map.FindAll($scope, $pin).Count -eq $before })
}

# 上部の検索から開き、一致一覧を切り替えても同じ時系列上で移動できる。
function Test-SctMapSearch($Map) {
    Invoke-SctMapButton $Map 'MapReplayFind'
    Set-SctMapText $Map 'MapReplayFindQuery' '192.0.2.1'
    Set-SctMapText $Map 'MapReplayFindPort' '65536'
    Invoke-SctMapButton $Map 'MapReplayFindSubmit'
    Assert-SctMapLabel $Map 'MapReplayFindStatus' 'ポートは 0～65535 の整数を入力してください。'
    Set-SctMapText $Map 'MapReplayFindPort' '1234'
    Invoke-SctMapButton $Map 'MapReplayFindSubmit'
    Assert-SctMapLabel $Map 'MapReplayFindStatus' '一致 1 / 2 件'
    $box = Get-SctMapControl $Map 'MapReplayFindOnly'
    $box.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    Invoke-SctMapButton $Map 'MapReplayFindNext'
    Assert-SctMapLabel $Map 'MapReplayFindStatus' '一致 2 / 2 件'
    Assert-SctMapLabel $Map 'MapReplayCurrent' '3 / 3'
    Invoke-SctMapButton $Map 'MapReplayPaneDockCloseSearch'
    [void](Wait-SctUi 'search panel closed' { !(Find-SctMapControl $Map 'MapReplayFindQuery') })
    Invoke-SctMapButton $Map 'MapReplayFind'
    if ((Get-SctMapText $Map 'MapReplayFindQuery') -or (Get-SctMapText $Map 'MapReplayFindPort')) {
        throw 'Reopening the search panel kept the old IP or port condition.'
    }
    Assert-SctMapLabel $Map 'MapReplayFindStatus' '検索条件を入力してください。'
    Assert-SctMapLabel $Map 'MapReplayCurrent' '3 / 3'
}

function Test-SctMapCancel($Map,[int]$OwnerId) {
    Invoke-SctMapButton $Map 'MapReplayNext'
    Assert-SctMapLabel $Map 'MapReplayCurrent' '2 / 3'
    $dialog = Open-SctMapPicker $Map $OwnerId
    Close-SctMapPicker $dialog
    [void](Wait-SctUi 'recording menu available after cancel' {
        $menu = Find-SctMapControl $Map 'MapRecordingMenu'
        $menu -and $menu.Current.IsEnabled
    })
    Assert-SctMapLabel $Map 'MapCaptureMode' '記録再生'
    Assert-SctMapLabel $Map 'MapReplayCurrent' '2 / 3'
    Invoke-SctMapButton $Map 'MapReplayNext'
    Assert-SctMapLabel $Map 'MapReplayCurrent' '3 / 3'
}

function Test-SctMapSwitch($Map) {
    Invoke-SctMapButton $Map 'MapReplayNext'
    Invoke-SctMapButton $Map 'MapZoomActual'
    Invoke-SctMapButton $Map 'MapZoomIn'
    Assert-SctMapLabel $Map 'MapZoomPercent' '115%'
    Invoke-SctMapButton $Map 'MapCaptureSwitch'
    Assert-SctMapLabel $Map 'MapCaptureMode' 'ライブ観測'
    Assert-SctMapVisibility $Map 'MapProcessSearch' 'MapReplaySeek'
    Assert-SctMapLabel $Map 'MapZoomPercent' '100%'
    Invoke-SctMapButton $Map 'MapCaptureSwitch'
    Assert-SctMapLabel $Map 'MapCaptureMode' '記録再生'
    Assert-SctMapLabel $Map 'MapZoomPercent' '115%'
    Assert-SctMapLabel $Map 'MapReplayCurrent' '2 / 3'
}

function Test-SctMapMachines($Map,[int]$OwnerId) {
    Assert-SctMapLabel $Map 'MapReplayCurrent' '1 / 5'
    $root = [Windows.Automation.AutomationElement]::RootElement
    Invoke-SctMapButton $Map 'MapReplayMachines'
    $box = Wait-SctUi 'fixture machine choice' {
        $choice = Find-SctMapControl $root '' 'PC 2 ・ SCT PC B' $OwnerId
        if (!$choice) { $choice = Find-SctMapControl $root '' 'PC 1 ・ SCT PC B' $OwnerId }
        $choice
    }
    $box.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    Invoke-SctMapButton $root 'MapReplayApplyMachines' '' $OwnerId
    Assert-SctMapLabel $Map 'MapReplayMachines' '採取元: 1/2'
    Assert-SctMapLabel $Map 'MapReplayCurrent' '1 / 3'
    Invoke-SctMapButton $Map 'MapReplayMachines'
    Invoke-SctMapButton $root '' 'すべて選択' $OwnerId
    Invoke-SctMapButton $root 'MapReplayApplyMachines' '' $OwnerId
    Assert-SctMapLabel $Map 'MapReplayCurrent' '1 / 5'
}

function Test-SctMapSelectedCaptureDialog($Map,[int]$OwnerId,[int]$MockPid,[int]$Port,[string]$Work) {
    Invoke-SctMapButton $Map 'MapCaptureSwitch'
    Assert-SctMapLabel $Map 'MapCaptureMode' 'ライブ観測'
    Invoke-SctMapButton $Map 'MapZoomFit'
    $node = Wait-SctUi 'live mock node with launched PID' {
        $id = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::AutomationIdProperty,'MapTopologyNode')
        $Map.FindAll([Windows.Automation.TreeScope]::Descendants,$id) | Where-Object {
            !$_.Current.IsOffscreen -and $_.Current.Name.EndsWith(" / PID $MockPid / 模擬",[StringComparison]::Ordinal)
        } | Select-Object -First 1
    }
    $node.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $picker = Get-SctMapControl $Map 'MapCaptureProcessAddress'
    $picker.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $root = [Windows.Automation.AutomationElement]::RootElement
    $address = Wait-SctUi 'mock loopback address option' {
        $option = Find-SctMapControl $root '' '127.0.0.1' $OwnerId
        if ($option -and $option.Current.ControlType -ne [Windows.Automation.ControlType]::ListItem) {
            $option = [Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($option)
        }
        if ($option -and $option.Current.ControlType -eq [Windows.Automation.ControlType]::ListItem) { $option }
    }
    $address.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $picker.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Invoke-SctMapButton $Map 'MapCaptureSelectedProcess'
    $dialog = Wait-SctUi 'selected communications capture dialog' {
        Get-SctOwnedWindow $OwnerId '選択した通信のパケット取得'
    }
    $target = Get-SctMapControl $dialog '' "UDP  127.0.0.1:$Port（相手を限定しない）"
    $selection = $target.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    [void](Get-SctMapControl $dialog '' '対象: 1 / 1 件')
    $selection.Toggle()
    [void](Get-SctMapControl $dialog '' '対象: 0 / 1 件')
    $launch = Get-SctMapControl $dialog '' 'Wiresharkでライブ取得を設定'
    if ($launch.Current.IsEnabled) { throw 'Wireshark action was enabled with no endpoints selected.' }
    $selection.Toggle()
    [void](Get-SctMapControl $dialog '' '対象: 1 / 1 件')
    Invoke-SctMapButton $dialog '' '参照…'
    $exePicker = Wait-SctUi 'Wireshark executable picker' { Get-SctOwnedWindow $OwnerId 'Wireshark.exe を選択' }
    Close-SctMapPicker $exePicker
    [void](Wait-SctUi 'Wireshark picker closed' { !(Get-SctOwnedWindow $OwnerId 'Wireshark.exe を選択') })
    if (Find-SctMapControl $dialog '' 'Wiresharkで結果を開く') { throw 'An empty result action is shown before capture.' }
    Save-SctMapWindow $dialog $OwnerId (Join-Path $Work 'map-selected-capture.png')
    Invoke-SctMapButton $dialog '' '閉じる'
    Invoke-SctMapButton $Map 'MapMockTab'
}

function Test-SctMapMockFromRecording($Map,[int]$OwnerId,[string]$Work) {
    Assert-SctMapVisibility $Map 'MapReplayPlay' 'MapMockFromNode'
    Invoke-SctMapButton $Map 'MapZoomFit'
    $node = Get-SctMapControl $Map 'MapTopologyNode' '192.0.2.2'
    Invoke-SctVerifiedClick $node '192.0.2.2' 0x0008 0x0010
    $root = [Windows.Automation.AutomationElement]::RootElement
    Invoke-SctMapButton $root 'MapContextCreateMock' '' $OwnerId
    [void](Get-SctMapControl $Map 'MapMockIncoming')
    Invoke-SctMapButton $Map 'MapMockUseRequest'
    if ((Get-SctMapText $Map 'MapMockPattern') -replace '\s','' -cne 'A142') { throw 'Observed request was not copied.' }
    $probe = [Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
    try { $port = $probe.Client.LocalEndPoint.Port } finally { $probe.Dispose() }
    Set-SctMapText $Map 'MapMockPort0' "$port"
    Set-SctMapText $Map 'MapMockReply' '01'
    Invoke-SctMapButton $Map 'MapMockAddRule'
    [void](Get-SctMapControl $Map 'MapReplayPlay')
    [void](Get-SctMapControl $Map 'MapZoomActual')
    Invoke-SctMapButton $Map 'MapReplayPaneDockCloseMock'
    Assert-SctMapVisibility $Map 'MapReplayPlay' 'MapMockStart'
    Invoke-SctMapButton $Map 'MapMockTab'
    [void](Get-SctMapControl $Map 'MapZoomActual')
    if ((Get-SctMapText $Map 'MapMockPort0') -ne "$port") { throw 'Draft port was lost when navigating.' }
    Save-SctMapWindow $Map $OwnerId (Join-Path $Work 'replay-with-mock.png')
    Invoke-SctMapButton $Map 'MapMockStart'
    $running = Wait-SctUi 'mock worker is ready' {
        $status = Find-SctMapControl $Map 'MapMockStatus'
        if ($status -and $status.Current.Name -match '^模擬中 · PID ([0-9]+) ·') { [int]$Matches[1] }
    }
    $client = [Net.Sockets.UdpClient]::new()
    $target = [Net.IPEndPoint]::new([Net.IPAddress]::Loopback,$port)
    try { Assert-SctMockReply $client $target 1 } finally { $client.Dispose() }
    Test-SctMapSelectedCaptureDialog $Map $OwnerId $running $port $Work
    Invoke-SctMapButton $Map 'MapMockStop'
    [void](Wait-SctUi 'fixture port released' {
        try { $socket = [Net.Sockets.UdpClient]::new($target); $socket.Dispose(); $true }
        catch [Net.Sockets.SocketException] { $false }
    })
}

function Invoke-SctMapDisplayCommand($Map, [string]$ActionId) {
    Invoke-SctMapButton $Map 'MapDisplayMenu'
    $root = [Windows.Automation.AutomationElement]::RootElement
    Invoke-SctMapButton $root $ActionId '' $Map.Current.ProcessId
}

# 事前に保存した配置を復元し、選択を保ったまま既定に戻せることを配布 EXE で確認する。
function Test-SctMapReplayPanes($Map,[string]$Settings) {
    $list = Get-SctMapControl $Map 'MapReplayPacketList'
    $details = Get-SctMapControl $Map 'MapReplayDirection'
    if ($details.Current.BoundingRectangle.Top -ge $list.Current.BoundingRectangle.Top) {
        throw 'Saved vertical layout did not place details above the packet list.'
    }
    Test-SctMapStep $Map
    $before = (Get-SctMapControl $Map 'MapReplayCurrent').Current.Name
    Invoke-SctMapDisplayCommand $Map 'MapReplayResetPanes'
    [void](Wait-SctUi 'default horizontal replay layout' {
        $list = Find-SctMapControl $Map 'MapReplayPacketList'
        $details = Find-SctMapControl $Map 'MapReplayDirection'
        $list -and $details -and $details.Current.BoundingRectangle.Left -gt $list.Current.BoundingRectangle.Left
    })
    Assert-SctMapLabel $Map 'MapReplayCurrent' $before
    Assert-SctMapVisibility $Map 'MapZoomActual' 'MapReplayPaneDockCloseGraph'
    Invoke-SctMapDisplayCommand $Map 'MapReplayToggleGraphGrip'
    [void](Get-SctMapControl $Map 'MapReplayPaneDockCloseGraph')
    Invoke-SctMapDisplayCommand $Map 'MapReplayToggleGraphGrip'
    Invoke-SctMapDisplayCommand $Map 'MapReplayHidePaneGraph'
    [void](Wait-SctUi 'replay graph closed' { !(Find-SctMapControl $Map 'MapZoomActual') })
    Assert-SctMapLabel $Map 'MapReplayCurrent' $before
    Invoke-SctMapButton $Map 'MapCaptureSwitch'
    Assert-SctMapVisibility $Map 'MapZoomActual' 'MapLivePaneDockCloseGraph'
    Invoke-SctMapButton $Map 'MapLivePaneDockCloseInspector'
    [void](Wait-SctUi 'live inspector closed' { !(Find-SctMapControl $Map 'MapLivePaneDockCloseInspector') })
    Invoke-SctMapDisplayCommand $Map 'MapLiveResetPanes'
    [void](Get-SctMapControl $Map 'MapLivePaneDockCloseInspector')
    Invoke-SctMapButton $Map 'MapCaptureSwitch'
    [void](Wait-SctUi 'replay graph remains closed' { !(Find-SctMapControl $Map 'MapZoomActual') })
    Invoke-SctMapDisplayCommand $Map 'MapReplayShowPaneGraph'
    [void](Get-SctMapControl $Map 'MapZoomActual')
    Assert-SctMapLabel $Map 'MapReplayCurrent' $before
    Invoke-SctMapDisplayCommand $Map 'MapReplayResetPanes'
    $layout = (Get-Content -LiteralPath $Settings -Raw -Encoding UTF8 | ConvertFrom-Json).ReplayWorkspace
    if ($layout.Mode -ne 'vertical' -or $layout.Children[0].Panes[0] -ne 'Graph' -or
        $layout.Children[1].Mode -ne 'horizontal' -or $layout.Children[1].Children[0].Panes[0] -ne 'Packets') {
        throw 'Reset replay layout was not saved.'
    }
}

function Invoke-SctCommunicationMap([string]$Package,[string]$Work,[string]$CaseId) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    [void][IO.Directory]::CreateDirectory($Work)
    $install = Join-Path $Work 'app'
    [IO.Compression.ZipFile]::ExtractToDirectory($Package,$install)
    [IO.File]::WriteAllText((Join-Path $install 'settings.json'),
        '{"Version":1,"KeepInTray":false,"Items":[],"DarkMode":true}')
    $mapSettings = Join-Path $install 'communication-map.json'
    $preferences = @{
        Aliases = @{}
        Groups = @{}
        Display = @{ AlwaysObserve = $false; TraceVisibleHosts = $false }
    }
    if ($CaseId -eq 'SCT-MAP-012') {
        $preferences.ReplayPanes = @{ Mode = 'vertical'; DetailsFirst = $true; Ratio = 0.5 }
    }
    [IO.File]::WriteAllText($mapSettings, ($preferences | ConvertTo-Json -Depth 4))
    $recording = Join-Path $Work 'recordings/SCT PC A/fixture.pcap'
    Write-SctMapPacketFile $recording 3 -AlternateHost:($CaseId -eq 'SCT-MAP-013')
    $fingerprint = (Get-FileHash -LiteralPath $recording).Hash
    $p = Start-SctUnreadApp (Join-Path $install 'かわったよ.exe')
    try {
        $main = Wait-SctUi 'monitor before opening map' { Get-SctMonitorWindow $p }
        Invoke-SctUiButton $main 'ツール ▾'
        Invoke-TrialMenuItem $p.Id '通信マップ'
        $map = Wait-SctUi 'packaged communication map' { Get-SctOwnedWindow $p.Id 'かわったよ | 通信マップ' }
        if ($CaseId -in 'SCT-MAP-006','SCT-MAP-007','SCT-MAP-008','SCT-MAP-009','SCT-MAP-011','SCT-MAP-012','SCT-MAP-013') {
            Open-SctMapRecording $map $p.Id $recording
        }
        switch ($CaseId) {
            'SCT-MAP-002' {
                Test-SctMapLivePause $map
                Test-SctMapChildSettings $map $p $install $Work
            }
            'SCT-MAP-003' { Test-SctMapCaptureOptions $map $p.Id $install }
            'SCT-MAP-004' { Test-SctMapDisplaySet $map $p.Id $install }
            'SCT-MAP-005' { Test-SctMapZoom $map }
            'SCT-MAP-006' {
                Test-SctMapStep $map
                Test-SctMapSequenceExport $map $p.Id $Work
            }
            'SCT-MAP-007' { Test-SctMapSeek $map }
            'SCT-MAP-008' { Test-SctMapCancel $map $p.Id }
            'SCT-MAP-009' { Test-SctMapSwitch $map }
            'SCT-MAP-010' {
                Write-SctMapPacketFile (Join-Path $Work 'recordings/SCT PC B/fixture.pcap') 2 3
                Open-SctMapRecording $map $p.Id (Join-Path $Work 'recordings') -Folder
                Test-SctMapMachines $map $p.Id
            }
            'SCT-MAP-011' { Test-SctMapMockFromRecording $map $p.Id $Work }
            'SCT-MAP-012' { Test-SctMapReplayPanes $map $mapSettings }
            'SCT-MAP-013' {
                Test-SctMapOverview $map
                Test-SctMapSearch $map
            }
            default { throw "Unknown communication-map case: $CaseId" }
        }
        if ((Get-FileHash -LiteralPath $recording).Hash -ne $fingerprint) { throw 'Original capture was modified.' }
        # 記録と模擬にだけ架空の端点が出ている。実PCのライブ画面は撮影しない。
        if ($CaseId -in 'SCT-MAP-007','SCT-MAP-010','SCT-MAP-011','SCT-MAP-013') {
            Save-SctMapWindow $map $p.Id (Join-Path $Work 'map.png')
        }
        $map.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'),"$CaseId PASS: packaged UI journey and original capture SHA-256 $fingerprint.")
    } finally { Stop-SctPreferenceFixture $p }
}
