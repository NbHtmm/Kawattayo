# Check embedded notices without relying on a license file beside the application.
function Invoke-SctHelpLicenses([string]$Package, [string]$Work, [switch]$SingleExe) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $app = Join-Path $Work 'app'
    [void][IO.Directory]::CreateDirectory($Work)
    if ($SingleExe) {
        [void][IO.Directory]::CreateDirectory($app)
        Copy-Item -LiteralPath $Package -Destination (Join-Path $app 'かわったよ.exe')
    } else {
        [IO.Compression.ZipFile]::ExtractToDirectory($Package, $app)
        $dockLicense = Join-Path $app 'licenses/Dock-LICENSE.txt'
        if (!(Test-Path -LiteralPath $dockLicense -PathType Leaf) -or
            !([IO.File]::ReadAllText($dockLicense)).Contains('Wiesław Šoltés')) {
            throw 'The distribution ZIP is missing the Dock.Avalonia license.'
        }
    }
    $nativeNotice = Join-Path $app 'licenses/dotnet-AOT-NOTICES.txt'
    $runtimeNotice = if (Test-Path -LiteralPath $nativeNotice -PathType Leaf) { '.NET Native AOT — 第三者通知' }
        else { '.NET ランタイム — 第三者通知' }
    [IO.File]::WriteAllText((Join-Path $app 'settings.json'), '{"Version":1,"KeepInTray":false,"Items":[]}')
    $process = Start-SctUnreadApp (Join-Path $app 'かわったよ.exe')
    try {
        $monitor = Wait-SctUi 'monitor title includes Help' {
            $window = Get-SctMonitorWindow $process
            if ($window -and (Get-SctUiLabel $window 'ヘルプ…')) { $window }
        }
        Invoke-SctUiButton $monitor 'ヘルプ…'
        $help = Wait-SctUi 'help window' { Get-SctOwnedWindow $process.Id 'かわったよ | ヘルプ' }
        Wait-SctLicenseText $help 'Kawattayo contributors'
        $names = @('ANGLE — BSD-3-Clause', 'MicroCom.Runtime — MIT', 'Dock.Avalonia — MIT', $runtimeNotice)
        $phrases = @('The ANGLE Project Authors', 'Nikita Tsukanov', 'Wiesław Šoltés', 'THIRD-PARTY')
        for ($i = 0; $i -lt $names.Count; $i++) {
            Select-SctLicense $help $names[$i]
            Wait-SctLicenseText $help $phrases[$i]
        }
        Invoke-SctUiButton $help 'すべてテキストで保存…'
        $picker = Wait-SctUi 'native save-file picker' { Get-SctOwnedWindow $process.Id 'ライセンスと第三者通知を保存' }
        $destination = Join-Path $Work 'exported.txt'
        $scope = [Windows.Automation.TreeScope]::Descendants
        $id = [Windows.Automation.AutomationElement]::AutomationIdProperty
        $class = [Windows.Automation.AutomationElement]::ClassNameProperty
        $name = $picker.FindFirst($scope, [Windows.Automation.AndCondition]::new(
            [Windows.Automation.PropertyCondition]::new($id, '1001'),
            [Windows.Automation.PropertyCondition]::new($class, 'Edit')))
        $submit = $picker.FindFirst($scope, [Windows.Automation.AndCondition]::new(
            [Windows.Automation.PropertyCondition]::new($id, '1'),
            [Windows.Automation.PropertyCondition]::new($class, 'Button')))
        if (!$name -or !$submit -or $name.Current.ProcessId -ne $process.Id -or
            $submit.Current.ProcessId -ne $process.Id) { throw 'The expected fixture save dialog was not found.' }
        Submit-SctLicenseSave $process.Id $name $submit $destination
        [void](Wait-SctUi 'license text was exported' {
            if ((Test-Path -LiteralPath $destination) -and
                ([IO.File]::ReadAllText($destination)).Contains($runtimeNotice)) { $true }
        })
        $saved = [IO.File]::ReadAllText($destination)
        foreach ($part in @('Kawattayo contributors','The ANGLE Project Authors','Nikita Tsukanov','Wiesław Šoltés','HarfBuzzSharp — 第三者通知')) {
            if (!$saved.Contains($part)) { throw "Missing text in export: $part" }
        }
        [IO.File]::WriteAllText((Join-Path $Work 'observations.txt'), 'PASS: app, third-party and native runtime notices are visible and exported by the packaged EXE.')
    } finally {
        try {
            if (!$process.HasExited -and !($process.CloseMainWindow() -and $process.WaitForExit(3000))) {
                # This process was launched above from the isolated test directory.
                $process.Kill()
                [void]$process.WaitForExit(5000)
            }
        } finally { $process.Dispose() }
    }
}

function Wait-SctLicenseText($Help, [string]$Phrase) {
    [void](Wait-SctUi "embedded license text contains $Phrase" {
        foreach ($element in $Help.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)) {
            $value = $null
            if ($element.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern, [ref]$value) -and
                $value.Current.Value.Contains($Phrase, [StringComparison]::OrdinalIgnoreCase)) { return $true }
        }
    })
}

function Select-SctLicense($Help, [string]$Label) {
    $type = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ComboBox)
    $selector = $Help.FindFirst([Windows.Automation.TreeScope]::Descendants, $type)
    $dropdown = $selector.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $dropdown.Expand()
    $row = Wait-SctUi "license choice $Label" {
        Get-SctUiLabel $Help $Label
    }
    $selected = $null
    while ($row -and !$row.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$selected)) {
        $row = [Windows.Automation.TreeWalker]::RawViewWalker.GetParent($row)
    }
    if (!$selected) { throw "Could not select $Label" }
    $selected.Select()
    $dropdown.Collapse()
}

function Submit-SctLicenseSave([int]$ProcessId,$Edit,$Submit,[string]$Destination) {
    if (!('SctLicenseSaveNative' -as [type])) {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class SctLicenseSaveNative
{
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(
        IntPtr window, uint message, IntPtr wParam, string value, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    public static string Save(int process, IntPtr edit, IntPtr submit, string destination)
    {
        int editProcess, submitProcess;
        if (GetWindowThreadProcessId(edit, out editProcess) == 0 || editProcess != process ||
            GetWindowThreadProcessId(submit, out submitProcess) == 0 || submitProcess != process) return "Invalid fixture control owner";
        IntPtr result;
        if (SendMessageTimeout(edit, 0x000C, IntPtr.Zero, destination, 2, 3000, out result) == IntPtr.Zero)
            return "File-name edit did not respond";
        return PostMessage(submit, 0x00F5, IntPtr.Zero, IntPtr.Zero) ? null : "Save button did not respond";
    }
}
"@
    }
    # Native file dialogs do not always expose writable UIA controls.
    if ($Edit.Current.ClassName -ne 'Edit' -or $Submit.Current.ClassName -ne 'Button') {
        throw "Unexpected fixture controls: edit=$($Edit.Current.ClassName), submit=$($Submit.Current.ClassName)."
    }
    $errorText = [SctLicenseSaveNative]::Save($ProcessId,[IntPtr]$Edit.Current.NativeWindowHandle,
        [IntPtr]$Submit.Current.NativeWindowHandle,$Destination)
    if ($errorText) { throw $errorText }
}
