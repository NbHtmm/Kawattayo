# Publish Kawattayo with its simulator editor, without the separately distributed TrafficNode.
param([Parameter(Mandatory=$true)][string]$OutputDirectory, [switch]$CopyToBin)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$main = Join-Path $root 'avalonia/Kawattayo.Avalonia.csproj'
dotnet publish $main -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:PublishAot=false `
    -p:DebugType=None -p:DebugSymbols=false -p:KawattayoLocalRestore=true `
    -p:KawattayoTrafficLab=true "-p:KawattayoCopyEmbeddedToBin=$([bool]$CopyToBin)" -o $OutputDirectory | Out-Host
if ($LASTEXITCODE) { throw 'Kawattayo build with embedded TrafficLab editor failed.' }
