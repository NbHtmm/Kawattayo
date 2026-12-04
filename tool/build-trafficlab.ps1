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

dotnet publish (Join-Path $source 'src/Desktop/TrafficLab.csproj') -c Release -r win-x64 --self-contained true -p:DebugType=None -o $desktop | Out-Host
if ($LASTEXITCODE) { throw 'TrafficLab launcher publish failed.' }
dotnet publish (Join-Path $source 'src/NodeDesktop/TrafficNode.Desktop.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:KawattayoLocalRestore=true -p:DebugType=None -o $worker | Out-Host
if ($LASTEXITCODE) { throw 'TrafficNode publish failed.' }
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
