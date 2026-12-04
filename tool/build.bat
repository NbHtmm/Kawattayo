@echo off
setlocal
if /I "%~1"=="native" goto :native
if not "%~1"=="" exit /b 2
pushd "%~dp0.." || exit /b 1
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "tool\publish-embedded.ps1" -OutputDirectory "build\avalonia-publish-embedded" -CopyToBin
set "BUILD_EXIT=%ERRORLEVEL%"
popd
exit /b %BUILD_EXIT%
:native
pushd "%~dp0.." || exit /b 1
dotnet publish "avalonia\Kawattayo.Avalonia.csproj" -c Release -r win-x64 -p:PublishAot=true -p:OptimizationPreference=Size -p:DebugType=None -p:DebugSymbols=false -p:KawattayoLocalRestore=true -p:KawattayoCopyToBin=true --source https://api.nuget.org/v3/index.json -o "build\avalonia-publish"
set "BUILD_EXIT=%ERRORLEVEL%"
popd
exit /b %BUILD_EXIT%
