# Windows x64 配布 ZIP。標準は通信模擬を内蔵。軽量な Native AOT は明示指定。
param(
    [string]$PublishDirectory,
    [string]$CliPublishDirectory,
    [string]$AssetsFile,
    [string]$OutputPath,
    [switch]$IncludeTrafficLab,
    [switch]$NativeAot,
    [switch]$CopyToBin
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ($NativeAot -and $IncludeTrafficLab) { throw '通信模擬を含む版は Native AOT ではビルドできません。' }
if ($PublishDirectory -and !$NativeAot) { throw 'ビルド済みの配布元を渡す場合は -NativeAot も指定してください。' }
# 呼び出し元で指定された相対パスは、作業ディレクトリを変える前に解決する。
$paths = $ExecutionContext.SessionState.Path
if ($PublishDirectory) { $PublishDirectory = $paths.GetUnresolvedProviderPathFromPSPath($PublishDirectory) }
if ($CliPublishDirectory) { $CliPublishDirectory = $paths.GetUnresolvedProviderPathFromPSPath($CliPublishDirectory) }
if ($AssetsFile) { $AssetsFile = $paths.GetUnresolvedProviderPathFromPSPath($AssetsFile) }
if ($OutputPath) { $OutputPath = $paths.GetUnresolvedProviderPathFromPSPath($OutputPath) }
Push-Location $root
try {
    $project = Join-Path $root "avalonia/Kawattayo.Avalonia.csproj"
    $version = ([xml](Get-Content -LiteralPath $project -Raw)).SelectSingleNode("/Project/PropertyGroup/Version").InnerText
    if (!$PublishDirectory) {
        $PublishDirectory = Join-Path $root ('build/avalonia-publish-' + [Guid]::NewGuid().ToString('N'))
        if ($NativeAot) {
            dotnet publish avalonia/Kawattayo.Avalonia.csproj -c Release -r win-x64 -p:PublishAot=true -p:OptimizationPreference=Size -p:DebugType=None -p:DebugSymbols=false -p:KawattayoLocalRestore=true --source https://api.nuget.org/v3/index.json -o $PublishDirectory
            if ($LASTEXITCODE) { throw 'Native AOT publish failed.' }
        } else {
            & (Join-Path $PSScriptRoot 'publish-embedded.ps1') -OutputDirectory $PublishDirectory
        }
    }
    # ZipFile resolves paths against the process directory, not PowerShell location.
    $PublishDirectory = (Resolve-Path -LiteralPath $PublishDirectory).ProviderPath
    if (!$AssetsFile) { $AssetsFile = 'avalonia/obj/project.assets.json' }
    $assets = Get-Content -LiteralPath $AssetsFile -Raw -Encoding UTF8 | ConvertFrom-Json
    function Find-PackageFile([string]$id, [string]$name, [string]$version = '') {
        if (!$version) {
            $keys = @($assets.libraries.PSObject.Properties.Name | Where-Object { ($_ -split '/')[0] -eq $id })
            if ($keys.Count -ne 1) { throw "Could not identify resolved package: $id" }
            $version = ($keys[0] -split '/')[1]
        }
        foreach ($cache in $assets.packageFolders.PSObject.Properties.Name) {
            $path = Join-Path $cache ($id.ToLowerInvariant() + '/' + $version + '/' + $name)
            if (Test-Path -LiteralPath $path -PathType Leaf) { return $path }
        }
        throw "Package document not found: $id/$version/$name"
    }
    if (!$CliPublishDirectory) {
        $CliPublishDirectory = Join-Path $root ('build/cli-publish-' + [Guid]::NewGuid().ToString('N'))
        dotnet publish cli/Kawattayo.Cli.csproj -c Release -r win-x64 -p:KawattayoLocalRestore=true -p:PublishAot=true -p:OptimizationPreference=Size -p:DebugType=None --source https://api.nuget.org/v3/index.json -o $CliPublishDirectory
        if ($LASTEXITCODE) { throw 'CLI Native AOT publish failed.' }
    }
    # 既にビルドした実行ファイルを渡せるようにし、不足があればZIPを作る前に止める。
    $CliPublishDirectory = (Resolve-Path -LiteralPath $CliPublishDirectory).ProviderPath;
    $netLicense = Join-Path $root 'avalonia/DotNet-LICENSE.txt'
    # リポジトリ用の相対リンクと、配布 ZIP 内の配置を分ける。
    $docs = Join-Path $root ('build/package-docs-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($docs)
    function Write-PackageGuide([string]$name) {
        $source = Join-Path $root "docs/$name"
        $target = Join-Path $docs $name
        $text = ([IO.File]::ReadAllText($source)).Replace('../tool/support-capture/README.md', 'support-capture/README.md')
        if ($NativeAot -and $name -eq 'QUICKSTART.md') {
            $text = $text.Replace('通信模擬を使う場合は `TrafficNode.exe` も同じフォルダに置いてください。[模擬ノードを別 PC で実行する手順](traffic-node.md)も参照してください。', '')
        }
        [IO.File]::WriteAllText($target, $text)
        return $target
    }
    $entries = [ordered]@{
        'かわったよ.exe' = Join-Path $PublishDirectory 'Kawattayo.Avalonia.exe'
        'Kawattayo-cli.exe' = Join-Path $CliPublishDirectory 'Kawattayo-cli.exe'
        'ランチャー連携.md' = Join-Path $root 'avalonia/Launcher.md'
        'icons/collector.ico' = Join-Path $root 'src/Assets/collector.ico'
        '使い方.md' = Write-PackageGuide 'QUICKSTART.md'
        'communication-map.md' = Write-PackageGuide 'communication-map.md'
        'images/monitor.png' = Join-Path $root 'docs/images/monitor.png'
        'images/settings.png' = Join-Path $root 'docs/images/settings.png'
        'support-capture/README.md' = Join-Path $root 'tool/support-capture/README.md'
        'support-capture/capture-pktmon.bat' = Join-Path $root 'tool/support-capture/capture-pktmon.bat'
        'support-capture/capture-netsh-trace.bat' = Join-Path $root 'tool/support-capture/capture-netsh-trace.bat'
        'support-capture/capture-logman.bat' = Join-Path $root 'tool/support-capture/capture-logman.bat'
        'support-capture/capture-support.ps1' = Join-Path $root 'tool/support-capture/capture-support.ps1'
        'support-capture/capture-support.bat' = Join-Path $root 'tool/support-capture/capture-support.bat'
        'support-capture/process-providers.txt' = Join-Path $root 'tool/support-capture/process-providers.txt'
        'LICENSE.txt' = Join-Path $root 'LICENSE'
        'licenses/Avalonia-LICENSE.txt' = Join-Path $root 'avalonia/Avalonia-LICENSE.txt'
        'licenses/MicroCom-LICENSE.txt' = Join-Path $root 'avalonia/MicroCom-LICENSE.txt'
        'licenses/Dock-LICENSE.txt' = Join-Path $root 'avalonia/Dock-LICENSE.txt'
        'licenses/dotnet-LICENSE.txt' = $netLicense
        'licenses/ANGLE-LICENSE.txt' = Find-PackageFile 'Avalonia.Angle.Windows.Natives' 'LICENSE'
        'licenses/SkiaSharp-LICENSE.txt' = Find-PackageFile 'SkiaSharp' 'LICENSE.txt'
        'licenses/SkiaSharp-NOTICES.txt' = Find-PackageFile 'SkiaSharp.NativeAssets.Win32' 'THIRD-PARTY-NOTICES.txt'
        'licenses/HarfBuzzSharp-LICENSE.txt' = Find-PackageFile 'HarfBuzzSharp' 'LICENSE.txt'
        'licenses/HarfBuzzSharp-NOTICES.txt' = Find-PackageFile 'HarfBuzzSharp.NativeAssets.Win32' 'THIRD-PARTY-NOTICES.txt'
    }
    if ($NativeAot) {
        foreach ($name in 'av_libglesv2.dll','libHarfBuzzSharp.dll','libSkiaSharp.dll') {
            $entries[$name] = Join-Path $PublishDirectory $name
        }
        $entries['licenses/dotnet-AOT-NOTICES.txt'] = Find-PackageFile 'runtime.win-x64.Microsoft.DotNet.ILCompiler' 'THIRD-PARTY-NOTICES.TXT'
    } else {
        foreach ($name in 'dotnet-runtime-NOTICES.txt','dotnet-windowsdesktop-LICENSE.txt','dotnet-nativeaot-NOTICES.txt','SharpSnmpLib-MIT.txt') {
            $entries["licenses/$name"] = Join-Path $root "src/TrafficLab/licenses/$name"
        }
        $entries['TrafficNode.exe'] = Join-Path $PublishDirectory 'TrafficNode.exe'
        $entries['traffic-node.md'] = Join-Path $root 'docs/traffic-node.md'
        $entries['通信模擬-プロトコル仕様.md'] = Join-Path $root 'src/TrafficLab/PROTOCOL-JSON.md'
    }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $output = Join-Path $root "build/Kawattayo_v${version}_Avalonia_Windows_x64.zip"
    if ($NativeAot) { $output = [IO.Path]::ChangeExtension($output, 'NativeAOT.zip') }
    if ($OutputPath) { $output = $OutputPath }
    foreach ($entry in $entries.GetEnumerator()) {
        if (!(Test-Path -LiteralPath $entry.Value -PathType Leaf)) {
            throw "Package entry $($entry.Key) is missing: $($entry.Value)"
        }
    }
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output))
    $temporary = $output + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $archive = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($entry in $entries.GetEnumerator()) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $entry.Value, $entry.Key,
                    [IO.Compression.CompressionLevel]::Optimal)
            }
        } finally { $archive.Dispose() }
        if ([IO.File]::Exists($output)) { [IO.File]::Replace($temporary, $output, [NullString]::Value) }
        else { [IO.File]::Move($temporary, $output) }
        if ($CopyToBin) {
            # ビルド成果物だけを更新し、既存の設定・キャッシュには触れない。
            $bin = Join-Path $root "bin"
            [void][IO.Directory]::CreateDirectory($bin)
            foreach ($name in $entries.Keys) {
                if ($name -like "tools/TrafficLab/*" -or $name -like "*.dll" -or $name -like "*.exe") {
                    $destination = Join-Path $bin $name
                    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
                    Copy-Item -LiteralPath $entries[$name] -Destination $destination -Force
                }
            }
            Write-Output ("Executable: " + (Join-Path $bin "かわったよ.exe"))
        }
        Get-Item -LiteralPath $output
    } finally {
        if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
    }
} finally { Pop-Location }
