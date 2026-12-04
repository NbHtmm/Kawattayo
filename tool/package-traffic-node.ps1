# Windows x64 の単独アセットを作る。公開は行わない。
param([string]$OutputPath)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$OutputPath) { $OutputPath = Join-Path $root 'build/TrafficNode_Windows_x64.zip' }
$OutputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$publish = Join-Path $root ('build/traffic-node-publish-' + [Guid]::NewGuid().ToString('N'))
& (Join-Path $PSScriptRoot 'publish-traffic-node.ps1') -OutputDirectory $publish
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$entries = [ordered]@{
    'TrafficNode.exe' = Join-Path $publish 'TrafficNode.exe'
    '使い方.md' = Join-Path $root 'docs/traffic-node-standalone.md'
    'LICENSE.txt' = Join-Path $root 'LICENSE'
}
foreach ($name in 'SharpSnmpLib-MIT.txt','dotnet-runtime-LICENSE.txt','dotnet-runtime-NOTICES.txt','dotnet-windowsdesktop-LICENSE.txt') {
    $entries["licenses/$name"] = Join-Path $root "src/TrafficLab/licenses/$name"
}
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($OutputPath))
$temp = $OutputPath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
try {
    $zip = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entry in $entries.GetEnumerator()) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $entry.Value, $entry.Key)
        }
    } finally { $zip.Dispose() }
    if ([IO.File]::Exists($OutputPath)) { [IO.File]::Replace($temp, $OutputPath, [NullString]::Value) }
    else { [IO.File]::Move($temp, $OutputPath) }
    Get-Item -LiteralPath $OutputPath
} finally {
    if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
}
