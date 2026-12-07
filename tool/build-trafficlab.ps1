# Publish the communication simulator without changing settings or captures.
param([string]$OutputDirectory = "")
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'src/TrafficLab'
$build = Join-Path $root ('build/trafficlab-' + [Guid]::NewGuid().ToString('N'))
$desktop = Join-Path $build 'desktop'
$worker = Join-Path $build 'worker'
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root 'bin/tools/TrafficLab' }
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)

# dotnet prints localized messages as UTF-8. Decode the piped output as UTF-8 so a non-UTF-8 console does not
# show garbled text, then give the caller its code page back.
$callerEncoding = [Console]::OutputEncoding
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
try {
    dotnet publish (Join-Path $source 'src/Desktop/TrafficLab.csproj') -c Release -r win-x64 --self-contained true -p:DebugType=None -o $desktop | Out-Host
} finally { [Console]::OutputEncoding = $callerEncoding }
if ($LASTEXITCODE) { throw 'TrafficLab launcher publish failed.' }
& (Join-Path $PSScriptRoot 'publish-traffic-node.ps1') -OutputDirectory $worker
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$licenses = Join-Path $OutputDirectory 'licenses'
[void][IO.Directory]::CreateDirectory($licenses)
Get-ChildItem -LiteralPath $desktop -File | Where-Object Extension -ne '.pdb' |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $OutputDirectory -Force }
Copy-Item -LiteralPath (Join-Path $worker 'TrafficNode.exe') -Destination $OutputDirectory -Force
Get-ChildItem -LiteralPath (Join-Path $source 'licenses') -File |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $licenses -Force }
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $licenses 'Kawattayo-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $source 'PROTOCOL-JSON.md') -Destination $OutputDirectory -Force
Write-Output $OutputDirectory
