# Publish Kawattayo with its simulator editor, without the separately distributed TrafficNode.
param([Parameter(Mandatory=$true)][string]$OutputDirectory, [switch]$CopyToBin)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$main = Join-Path $root 'avalonia/Kawattayo.Avalonia.csproj'
# dotnet prints localized messages as UTF-8. Decode the piped output as UTF-8 so a non-UTF-8 console does not
# show garbled text, then give the caller its code page back.
$callerEncoding = [Console]::OutputEncoding
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
try {
    dotnet publish $main -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:PublishAot=false `
        -p:DebugType=None -p:DebugSymbols=false -p:KawattayoLocalRestore=true `
        -p:KawattayoTrafficLab=true "-p:KawattayoCopyEmbeddedToBin=$([bool]$CopyToBin)" -o $OutputDirectory | Out-Host
} finally { [Console]::OutputEncoding = $callerEncoding }
if ($LASTEXITCODE) { throw 'Kawattayo build with embedded TrafficLab editor failed.' }
