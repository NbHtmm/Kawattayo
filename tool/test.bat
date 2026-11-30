@echo off
setlocal
if not "%~2"=="" goto :usage
if "%~1"=="" goto :start
if /i "%~1"=="unit" goto :start
if /i "%~1"=="integration" goto :start
goto :usage

:start
pushd "%~dp0.." || exit /b 1
if /i "%~1"=="integration" goto :integration
call test\run_ut.bat
if errorlevel 1 goto :failed
if /i "%~1"=="unit" goto :success

:integration
dotnet build avalonia/Kawattayo.Avalonia.csproj -c Release -p:KawattayoLocalRestore=true -p:KawattayoSmoke=true -p:UseSharedCompilation=false -m:1 -o build/smoke-bin
if errorlevel 1 goto :failed
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File tool\run-desktop-smoke.ps1 -Executable "build\smoke-bin\Kawattayo.Avalonia.exe"
if errorlevel 1 goto :failed

:success
popd
exit /b 0

:failed
popd
exit /b 1

:usage
echo Usage: %~nx0 [unit^|integration] 1>&2
exit /b 2
