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

function Write-SctMapPacketFile([string]$Path,[int]$PacketCount,[int]$HostNumber = 1) {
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

function Test-SctMapCaptureOptions($Map,[int]$OwnerId,[string]$Install) {
    $root = [Windows.Automation.AutomationElement]::RootElement
    Invoke-SctMapButton $Map 'MapCaptureOptions'
    Set-SctMapText $root 'MapCaptureMinutes' 'invalid' $OwnerId
    Set-SctMapText $root 'MapCaptureSize' '64' $OwnerId
    $toggle = (Get-SctMapControl $root 'MapFullCaptureOwners' '' $OwnerId).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    $toggle.Toggle()
    Invoke-SctMapButton $root 'MapCaptureOptionsClose' '' $OwnerId

    # 無効な設定はネイティブ採取を一切開始せず、修正用パネルに戻る。
    Invoke-SctMapButton $Map 'MapCaptureAll'
    $message = Get-SctMapControl $Map 'MapCaptureStatus'
    if ($message.Current.Name -notmatch '時間|分') { throw "Expected time validation: $($message.Current.Name)" }
    if ((Get-SctMapText $root 'MapCaptureSize' $OwnerId) -ne '64' -or
        (Get-SctMapText $root 'MapCaptureMinutes' $OwnerId) -ne 'invalid') { throw 'Capture edits were lost.' }
    $ownerOption = (Get-SctMapControl $root 'MapFullCaptureOwners' '' $OwnerId).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if ($ownerOption.Current.ToggleState -ne [Windows.Automation.ToggleState]::On) { throw 'Owner option reset.' }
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

function Test-SctMapSeek($Map) {
    $seek = (Get-SctMapControl $Map 'MapReplaySeek').GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern)
    if ($seek.Current.Maximum -ne 2) { throw 'Seek range is not three packets.' }
    $seek.SetValue(2)
    Assert-SctMapLabel $Map 'MapReplayCurrent' '3 / 3'
    $seek.SetValue(1)
    Assert-SctMapLabel $Map 'MapReplayCurrent' '2 / 3'
    Assert-SctMapLabel $Map 'MapReplayDirection' 'UDP  192.0.2.2:5678 → 192.0.2.1:1234'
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

function Test-SctMapMockFromRecording($Map) {
    Assert-SctMapVisibility $Map 'MapReplayPlay' 'MapMockFromNode'
    Invoke-SctMapButton $Map 'MapTopologyNode' '192.0.2.2'
    Invoke-SctMapButton $Map 'MapMockFromNode'
    [void](Get-SctMapControl $Map 'MapMockIncoming')
    Invoke-SctMapButton $Map 'MapMockUseRequest'
    if ((Get-SctMapText $Map 'MapMockPattern') -replace '\s','' -cne 'A142') { throw 'Observed request was not copied.' }
    $probe = [Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
    try { $port = $probe.Client.LocalEndPoint.Port } finally { $probe.Dispose() }
    Set-SctMapText $Map 'MapMockPort0' "$port"
    Set-SctMapText $Map 'MapMockReply' '01'
    Invoke-SctMapButton $Map 'MapMockAddRule'
    Invoke-SctMapButton $Map 'MapLiveTab'
    Assert-SctMapVisibility $Map 'MapReplayPlay' 'MapMockStart'
    Invoke-SctMapButton $Map 'MapMockTab'
    if ((Get-SctMapText $Map 'MapMockPort0') -ne "$port") { throw 'Draft port was lost when navigating.' }
    Invoke-SctMapButton $Map 'MapMockStart'
    [void](Wait-SctUi 'mock worker is ready' {
        $status = Find-SctMapControl $Map 'MapMockStatus'
        if ($status -and $status.Current.Name -like '模擬中 · PID *') { $status }
    })
    $client = [Net.Sockets.UdpClient]::new()
    $target = [Net.IPEndPoint]::new([Net.IPAddress]::Loopback,$port)
    try { Assert-SctMockReply $client $target 1 } finally { $client.Dispose() }
    Invoke-SctMapButton $Map 'MapMockStop'
    [void](Wait-SctUi 'fixture port released' {
        try { $socket = [Net.Sockets.UdpClient]::new($target); $socket.Dispose(); $true }
        catch [Net.Sockets.SocketException] { $false }
    })
}

function Invoke-SctCommunicationMap([string]$Package,[string]$Work,[string]$CaseId) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    [void][IO.Directory]::CreateDirectory($Work)
    $install = Join-Path $Work 'app'
    [IO.Compression.ZipFile]::ExtractToDirectory($Package,$install)
    [IO.File]::WriteAllText((Join-Path $install 'settings.json'),
        '{"Version":1,"KeepInTray":false,"Items":[],"DarkMode":true}')
    [IO.File]::WriteAllText((Join-Path $install 'communication-map.json'),
        '{"Aliases":{},"Groups":{},"Display":{"AlwaysObserve":false,"TraceVisibleHosts":false}}')
    $recording = Join-Path $Work 'recordings/SCT PC A/fixture.pcap'
    Write-SctMapPacketFile $recording 3
    $fingerprint = (Get-FileHash -LiteralPath $recording).Hash
    $p = Start-SctUnreadApp (Join-Path $install 'かわったよ.exe')
    try {
        $main = Wait-SctUi 'monitor before opening map' { Get-SctMonitorWindow $p }
        Invoke-SctUiButton $main 'ツール ▾'
        Invoke-TrialMenuItem $p.Id '通信マップ'
        $map = Wait-SctUi 'packaged communication map' { Get-SctOwnedWindow $p.Id 'かわったよ | 通信マップ' }
        if ($CaseId -in 'SCT-MAP-006','SCT-MAP-007','SCT-MAP-008','SCT-MAP-009','SCT-MAP-011') {
            Open-SctMapRecording $map $p.Id $recording
        }
        switch ($CaseId) {
            'SCT-MAP-002' { Test-SctMapLivePause $map }
            'SCT-MAP-003' { Test-SctMapCaptureOptions $map $p.Id $install }
            'SCT-MAP-004' { Test-SctMapDisplaySet $map $p.Id $install }
            'SCT-MAP-005' { Test-SctMapZoom $map }
            'SCT-MAP-006' { Test-SctMapStep $map }
            'SCT-MAP-007' { Test-SctMapSeek $map }
            'SCT-MAP-008' { Test-SctMapCancel $map $p.Id }
            'SCT-MAP-009' { Test-SctMapSwitch $map }
            'SCT-MAP-010' {
                Write-SctMapPacketFile (Join-Path $Work 'recordings/SCT PC B/fixture.pcap') 2 3
                Open-SctMapRecording $map $p.Id (Join-Path $Work 'recordings') -Folder
                Test-SctMapMachines $map $p.Id
            }
            'SCT-MAP-011' { Test-SctMapMockFromRecording $map }
            default { throw "Unknown communication-map case: $CaseId" }
        }
        if ((Get-FileHash -LiteralPath $recording).Hash -ne $fingerprint) { throw 'Original capture was modified.' }
        # 記録と模擬にだけ架空の端点が出ている。実PCのライブ画面は撮影しない。
        if ($CaseId -in 'SCT-MAP-007','SCT-MAP-010','SCT-MAP-011') {
            Save-SctMapWindow $map $p.Id (Join-Path $Work 'map.png')
        }
        $map.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'),"$CaseId PASS: packaged UI journey and original capture SHA-256 $fingerprint.")
    } finally { Stop-SctPreferenceFixture $p }
}
