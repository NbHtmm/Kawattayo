# TrafficNode is installed separately from Kawattayo.
param([Parameter(Mandatory=$true)][string]$OutputDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$project = Join-Path $root 'src/TrafficLab/src/NodeDesktop/TrafficNode.Desktop.csproj'
dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:KawattayoLocalRestore=true -p:DebugType=None -o $OutputDirectory | Out-Host
if ($LASTEXITCODE) { throw 'TrafficNode publish failed.' }
