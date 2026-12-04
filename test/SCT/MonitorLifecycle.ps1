# These local cases exercise real file operations and visible GUI outcomes, not the monitor's internal state.
function Invoke-SctMonitorLifecycle([string]$Package, [string]$Work, [string]$Mode) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    [void][IO.Directory]::CreateDirectory($Work)
    $install = Join-Path $Work 'app'
    [IO.Compression.ZipFile]::ExtractToDirectory($Package, $install)
    $exe = Join-Path $install 'かわったよ.exe'
    $root = Join-Path $Work 'SCT-Watch'
    [void][IO.Directory]::CreateDirectory($root)
    $file = Join-Path $root 'lifecycle.txt'
    [IO.File]::WriteAllText($file, 'initial')
    $folder = $Mode -notin 'FileLifecycle','PauseResume'
    $target = @{ Id = [guid]::NewGuid().ToString(); Path = $(if ($folder) { $root } else { $file });
        IsFolder = $folder; Recursive = $folder; RecursiveOverride = $folder }
    $settings = @{ Version = 1; Items = @($target); KeepInTray = $false; PollSeconds = 5;
        LowServerLoad = $false; NotifyDeleted = $true; WaitForStable = $false; ExcludedFilePatterns = @('~$*','*.tmp') }
    if ($Mode -eq 'Recursion') {
        $target.Recursive = $false
        $target.RecursiveOverride = $null
        $settings.RecursiveFolders = $false
        [void][IO.Directory]::CreateDirectory((Join-Path $root 'depth'))
        [IO.File]::WriteAllText((Join-Path $root 'depth/deep.txt'),'exists before recursive baseline')
    }
    if ($Mode -eq 'LowLoadWatcher') {
        $settings.LowServerLoad = $true
        [void][IO.Directory]::CreateDirectory((Join-Path $root 'depth'))
        [IO.File]::WriteAllText((Join-Path $root 'depth/deep.txt'),'initial nested content')
    }
    $settingsPath = Join-Path $install 'settings.json'
    if (Test-Path -LiteralPath $settingsPath) { throw 'Expected a clean fixture.' }
    [IO.File]::WriteAllText($settingsPath, ($settings | ConvertTo-Json -Depth 5))
    $evidence = Join-Path $Work 'observations.txt'
    $p = Start-SctUnreadApp $exe
    try {
        $view = Wait-SctUi 'completed clean baseline' {
            $main = Get-SctMonitorWindow $p
            if ($main -and (Get-SctUiLabel $main '未読 0 件') -and (Get-SctUiLabel $main '最終巡回 ' -Prefix)) { $main }
        }
        # 版番号を実行ファイルのメタデータと照合し、RC が安定版に見えないことも確認する。
        $productVersion = ([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion -split '\+', 2)[0]
        $expectedTitle = "かわったよ v$productVersion · Avalonia"
        if ($productVersion -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or $view.Current.Name -cne $expectedTitle) {
            throw "Version mismatch: expected '$expectedTitle', got '$($view.Current.Name)'."
        }
        switch ($Mode) {
            'FolderOffline' { Test-SctLocalFolderOffline $p $view $root $file $evidence }
            'Exclusions' { Test-SctFolderExclusions $p $view $root $evidence }
            'Recursion' { Test-SctRecursion $p $view $root $file $evidence }
            'History' { Test-SctHistory $p $view $root $evidence }
            'FileLifecycle' { Test-SctFileLifecycle $p $view $file $evidence }
            'PauseResume' { Test-SctPauseResume $p $view $file $evidence }
            'LowLoadWatcher' { Test-SctLowLoadWatcher $p $view $root $evidence }
            default { throw "Unknown GUI scenario: $Mode." }
        }
    } finally {
        try {
            if (!$p.HasExited -and !($p.CloseMainWindow() -and $p.WaitForExit(5000))) {
                $p.Kill() # Only the fixture process created above.
                [void]$p.WaitForExit(5000)
            }
        } finally { $p.Dispose() }
    }
}



function Test-SctLowLoadWatcher($Process, $View, [string]$Root, [string]$Evidence) {
    # The subscription status moved with the target table, not the general preferences.
    Invoke-SctUiButton $View '監視対象'
    [void](Wait-SctUi 'target table with change notification subscription' {
        $window = Get-SctOwnedWindow $Process.Id 'かわったよ | 監視対象'
        if ($window -and (Get-SctUiLabel $window '通知待機中')) { $window }
    })
    $nested = Join-Path $Root 'depth/deep.txt'
    $new = Join-Path $Root 'added.txt'
    [IO.File]::WriteAllText($nested, 'existing file updated in the nested directory')
    [IO.File]::WriteAllText($new, 'added while subscribed')
    # Do not invoke a full refresh: both updates must appear during automatic monitoring.
    $view = Wait-SctUi 'two changes detected automatically using the low-load configuration' {
        $main = Get-SctMonitorWindow $Process
        if ($main -and (Get-SctUiLabel $main '未読 2 件')) { $main }
    }
    Invoke-SctUiButton $view 'すべて展開'
    $view = Wait-SctUi 'nested and top-level file rows' {
        $main = Get-SctMonitorWindow $Process
        if ($main -and (Get-SctUiLabel $main 'deep.txt を既読にする') -and
            (Get-SctUiLabel $main 'added.txt を既読にする')) { $main }
    }
    Invoke-SctUiButton $view '履歴'
    $history = Wait-SctUi 'both paths in history' {
        $window = Get-SctOwnedWindow $Process.Id 'かわったよ | 変更履歴'
        if ($window -and (Get-SctUiLabel $window $nested) -and (Get-SctUiLabel $window $new)) { $window }
    }
    $property = [Windows.Automation.AutomationElement]::NameProperty
    $scope = [Windows.Automation.TreeScope]::Descendants
    foreach ($path in $nested,$new) {
        $hits = @($history.FindAll($scope, [Windows.Automation.PropertyCondition]::new($property, $path)))
        if ($hits.Count -ne 1) { throw "Expected exactly one history entry for $path." }
    }
    [IO.File]::WriteAllText($Evidence, 'PASS: low-load subscription shown for local folder; without manual refresh, two changes appeared exactly once. Actual SMB/network load is not measured.')
}

function Test-SctPauseResume($Process, $View, [string]$File, [string]$Evidence) {
    Invoke-SctUiButton $View '設定…'
    $settings = Wait-SctUi 'settings window' { Get-SctOwnedWindow $Process.Id 'かわったよ | 設定' }
    [void](Wait-SctUi 'pause button in preferences' { Get-SctUiLabel $settings '一時停止' })
    Invoke-SctUiButton $settings '一時停止'
    $view = Wait-SctUi 'monitor paused' {
        $main = Get-SctMonitorWindow $Process
        if ($main -and (Get-SctUiLabel $main '一時停止中')) { $main }
    }
    $contents = 'written while monitoring was paused'
    [IO.File]::WriteAllText($File, $contents)
    # Remain paused for longer than the fixture's 5-second poll interval.
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    do {
        $view = Get-SctMonitorWindow $Process
        if (!$view -or !(Get-SctUiLabel $view '一時停止中') -or !(Get-SctUiLabel $view '未読 0 件')) {
            throw 'The monitor ran or published an event while paused.'
        }
        if ($elapsed.ElapsedMilliseconds -ge 5500) { break }
        Start-Sleep -Milliseconds 250
    } while ($true)
    $elapsed.Stop()

    [void](Wait-SctUi 'resume button in preferences' { Get-SctUiLabel $settings '監視を再開' })
    Invoke-SctUiButton $settings '監視を再開'
    $view = Wait-SctUi 'resuming reports the update that occurred during pause' {
        $main = Get-SctMonitorWindow $Process
        if ($main -and (Get-SctUiLabel $main '最終巡回 ' -Prefix) -and (Get-SctUiLabel $main '未読 1 件') -and
            (Get-SctUiLabel $main 'lifecycle.txt を既読にする') -and (Get-SctUiLabel $main '更新')) { $main }
    }
    Invoke-SctUiButton $view '履歴'
    $history = Wait-SctUi 'history with the file changed while paused' {
        $window = Get-SctOwnedWindow $Process.Id 'かわったよ | 変更履歴'
        if ($window -and (Get-SctUiLabel $window $File)) { $window }
    }
    $property = [Windows.Automation.AutomationElement]::NameProperty
    $scope = [Windows.Automation.TreeScope]::Descendants
    $hits = @($history.FindAll($scope, [Windows.Automation.PropertyCondition]::new($property, $File)))
    if ($hits.Count -ne 1 -or [IO.File]::ReadAllText($File) -cne $contents) {
        throw 'Expected one history entry and the original file contents to remain intact.'
    }
    [IO.File]::WriteAllText($Evidence, "PASS: zero unread during $($elapsed.ElapsedMilliseconds) ms of pause; one update on resume, one history entry, source unchanged.")
}

function Test-SctFileLifecycle($Process, $View, [string]$File, [string]$Evidence) {
    [IO.File]::WriteAllText($File, 'a different size')
    $view = Wait-SctFileEvent $Process $View '更新'
    [IO.File]::Delete($File)
    $view = Wait-SctFileEvent $Process $view '消失'
    [IO.File]::WriteAllText($File, 'recreated')
    $view = Wait-SctFileEvent $Process $view '出現'

    # Verify the next complete poll happened; an immediate UI read would miss duplicate events.
    $prior = (Get-SctUiLabel $view '最終巡回 ' -Prefix).Current.Name
    Invoke-SctUiButton $view '↻ 更新'
    $view = Wait-SctUi 'another complete scan' {
        $main = Get-SctMonitorWindow $Process
        $status = if ($main) { Get-SctUiLabel $main '最終巡回 ' -Prefix }
        if ($status -and $status.Current.Name -ne $prior) { $main }
    }
    if (!(Get-SctUiLabel $view '未読 0 件')) { throw 'An unchanged file must not create a duplicate unread event.' }

    Invoke-SctUiButton $view '履歴'
    $history = Wait-SctUi 'history window' {
        Get-SctOwnedWindow -ProcessId $Process.Id -Title 'かわったよ | 変更履歴'
    }
    foreach ($eventName in '更新','消失','出現') {
        $property = [Windows.Automation.AutomationElement]::NameProperty
        $scope = [Windows.Automation.TreeScope]::Descendants
        $hits = @($history.FindAll($scope, [Windows.Automation.PropertyCondition]::new($property, $eventName)))
        if ($hits.Count -ne 1) { throw "Expected one history event of kind ${eventName}, got $($hits.Count)." }
    }
    [IO.File]::WriteAllText($Evidence, 'PASS: one update, one deletion, one reappearance; unchanged scan did not add unread.')
}

function Wait-SctFileEvent($Process, $View, [string]$Kind) {
    Invoke-SctUiButton $View '↻ 更新'
    $updated = Wait-SctUi "unread file event: $Kind" {
        $main = Get-SctMonitorWindow $Process
        if ($main -and (Get-SctUiLabel $main '未読 1 件') -and (Get-SctUiLabel $main $Kind) -and
            (Get-SctUiLabel $main 'lifecycle.txt を既読にする')) { $main }
    }
    Invoke-SctUiButton $updated 'lifecycle.txt を既読にする'
    Wait-SctUi "file event acknowledged: $Kind" {
        $main = Get-SctMonitorWindow $Process
        if ($main -and (Get-SctUiLabel $main '未読 0 件')) { $main }
    }
}

function Test-SctLocalFolderOffline($Process, $View, [string]$Root, [string]$File, [string]$Evidence) {
    [IO.Directory]::Move($Root, $Root + '.offline')
    Invoke-SctUiButton $View '↻ 更新'
    $view = Wait-SctUi 'local folder reports failure without invented deletion' {
        $main = Get-SctMonitorWindow $Process
        if ($main -and (Get-SctUiLabel $main '監視失敗 1件' -Prefix) -and (Get-SctUiLabel $main '未読 0 件')) { $main }
    }
    [IO.Directory]::Move($Root + '.offline', $Root)
    [IO.File]::WriteAllText($File, 'recovered and changed')
    Invoke-SctUiButton $view '↻ 更新'
    $view = Wait-SctUi 'recovery has one unread and no scan failure' {
        $main = Get-SctMonitorWindow $Process
        if ($main -and (Get-SctUiLabel $main '未読 1 件') -and !(Get-SctUiLabel $main '監視失敗 1件' -Prefix)) { $main }
    }
    Invoke-SctUiButton $view 'すべて展開'
    [void](Wait-SctUi 'recovery shows the changed file as an update' {
        $main = Get-SctMonitorWindow $Process
        if ($main -and (Get-SctUiLabel $main 'lifecycle.txt を既読にする') -and (Get-SctUiLabel $main '更新')) { $true }
    })
    [IO.File]::WriteAllText($Evidence, 'PASS: locally unavailable folder produced no deletion; restored folder showed one real update.')
}

# Owned windows may not be listed as direct children of the desktop's UIA tree.
function Get-SctOwnedWindow([int]$ProcessId,[string]$Title,[switch]$Prefix) {
    if (!('SctOwnedNative' -as [type])) {
        Add-Type -TypeDefinition @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class SctOwnedNative
{
    private delegate bool Callback(IntPtr window, IntPtr ignored);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Callback callback, IntPtr ignored);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder name, int size);

    public static IntPtr Find(int pid, string title, bool prefix)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr window, IntPtr unused) {
            int id;
            GetWindowThreadProcessId(window, out id);
            if (id != pid || !IsWindowVisible(window)) return true;
            var name = new StringBuilder(512);
            GetWindowText(window, name, name.Capacity);
            var text = name.ToString();
            if (!(prefix ? text.StartsWith(title, StringComparison.Ordinal) : string.Equals(text, title, StringComparison.Ordinal))) return true;
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
"@
    }
    $handle = [SctOwnedNative]::Find($ProcessId,$Title,$Prefix.IsPresent)
    if ($handle -ne [IntPtr]::Zero) { [Windows.Automation.AutomationElement]::FromHandle($handle) }
}

function Test-SctFolderExclusions($Process, $View, [string]$Root, [string]$Evidence) {
    $files = @('~$Draft.docx','scratch.TMP','reported.txt')
    foreach ($file in $files) { [IO.File]::WriteAllText((Join-Path $Root $file), 'test input') }
    Invoke-SctUiButton $View '↻ 更新'
    $view = Wait-SctUi 'one unread update under the watched folder' {
        $main = Get-SctMonitorWindow $Process
        if ($main -and (Get-SctUiLabel $main '未読 1 件')) { $main }
    }
    Invoke-SctUiButton $view 'すべて展開'
    $view = Wait-SctUi 'reported file in expanded unread tree' {
        $main = Get-SctMonitorWindow $Process
        if ($main -and (Get-SctUiLabel $main 'reported.txt を既読にする')) { $main }
    }
    foreach ($file in $files | Select-Object -First 2) {
        if ((Get-SctUiLabel $view $file) -or (Get-SctUiLabel $view "$file を既読にする")) {
            throw "Excluded file appeared as unread: $file."
        }
        if (![IO.File]::Exists((Join-Path $Root $file))) { throw "Excluded file was modified: $file." }
    }
    Invoke-SctUiButton $view '履歴'
    $history = Wait-SctUi 'history shows the non-excluded report' {
        $window = Get-SctOwnedWindow -ProcessId $Process.Id -Title 'かわったよ | 変更履歴'
        if ($window -and (Get-SctUiLabel $window (Join-Path $Root 'reported.txt'))) { $window }
    }
    foreach ($file in $files | Select-Object -First 2) {
        if (Get-SctUiLabel $history (Join-Path $Root $file)) { throw "Excluded file appeared in history: $file." }
    }
    [IO.File]::WriteAllText($Evidence, 'PASS: the ordinary file appears in unread and history; Office and mixed-case TMP files appear in neither and remain on disk.')
}

function Invoke-SctExistingInstance([string]$Package,[string]$Work) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    [IO.Compression.ZipFile]::ExtractToDirectory($Package, $Work)
    $exe = Join-Path $Work 'かわったよ.exe'
    # The main collector now owns the temporary comparison, not an editable checkpoint draft.
    $source = Join-Path $Work 'activation-source'
    [void][IO.Directory]::CreateDirectory($source)
    $file = Join-Path $source 'report.txt'
    [IO.File]::WriteAllText($file, 'baseline')
    & (Join-Path $Work 'Kawattayo-cli.exe') checkpoint create --name 'SCT-activation' --root $source | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not create the activation checkpoint ($LASTEXITCODE)." }
    [IO.File]::WriteAllText($file, 'updated content')
    $p = Start-Process -FilePath $exe -ArgumentList '--show-collector' -WorkingDirectory $Work -WindowStyle Hidden -PassThru
    try {
        $collectorTitle = 'かわったよ · 差分収集'
        $collector = Wait-SctCollector $p 1
        $collectorHandle = $collector.Current.NativeWindowHandle
        Select-SctCollectorPreview $collector
        $previewSummary = '差分・確認不能：1件（確認不能 0件）'
        $request = Start-Process -FilePath $exe -ArgumentList '--show-monitor' -WorkingDirectory $Work -WindowStyle Hidden -PassThru
        try {
            if (!$request.WaitForExit(7000) -or $request.ExitCode -ne 0) { throw 'Secondary launcher did not route and exit.' }
        } finally {
            if (!$request.HasExited) { $request.Kill(); [void]$request.WaitForExit(3000) }
            $request.Dispose()
        }
        $monitor = Wait-SctUi 'monitor in original process' { Get-SctOwnedWindow $p.Id 'かわったよ v' -Prefix }
        $after = Get-SctOwnedWindow $p.Id $collectorTitle
        if (!$after -or $after.Current.NativeWindowHandle -ne $collectorHandle -or
            $after.Current.IsOffscreen -or $monitor.Current.ProcessId -ne $p.Id -or
            !(Get-SctUiLabel $after $previewSummary)) { throw 'The request changed or hid the original collector or its preview.' }
        [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'),
            'PASS: the second launcher exited; original process has both windows; collector handle and preview are unchanged.')
    } finally {
        if (!$p.HasExited) { $p.Kill(); [void]$p.WaitForExit(5000) } # Only the isolated fixture instance.
        $p.Dispose()
    }
}
