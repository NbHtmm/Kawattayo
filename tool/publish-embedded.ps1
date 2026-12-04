# Publish the simulator editor in the main app and the worker as a separate executable.
param([Parameter(Mandatory=$true)][string]$OutputDirectory, [switch]$CopyToBin)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$worker = Join-Path $root ('build/embedded-node-' + [Guid]::NewGuid().ToString('N'))
$project = Join-Path $root 'src/TrafficLab/src/NodeDesktop/TrafficNode.Desktop.csproj'
dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:KawattayoLocalRestore=true -p:DebugType=None -o $worker | Out-Host
if ($LASTEXITCODE) { throw 'TrafficLab node build failed.' }
$resource = Join-Path $worker 'TrafficNode.exe'
$main = Join-Path $root 'avalonia/Kawattayo.Avalonia.csproj'
dotnet publish $main -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:PublishAot=false `
    -p:DebugType=None -p:DebugSymbols=false -p:KawattayoLocalRestore=true `
    "-p:KawattayoTrafficLabWorker=$resource" "-p:KawattayoCopyEmbeddedToBin=$([bool]$CopyToBin)" -o $OutputDirectory | Out-Host
if ($LASTEXITCODE) { throw 'Kawattayo build with embedded TrafficLab failed.' }
