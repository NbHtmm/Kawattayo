@echo off
setlocal
rem Resolve paths from this script, regardless of the caller's folder.
pushd "%~dp0.." || exit /b 1

set "PROJECT=avalonia\Kawattayo.Avalonia.csproj"
set "STAGE=build\single-exe-publish"
set "OUTPUT=bin-single\Kawattayo.Avalonia.exe"
if not exist "%PROJECT%" (
    echo Missing project: %CD%\%PROJECT% 1>&2
    popd
    exit /b 1
)

rem Publish the main EXE and the separate, optional TrafficNode.exe companion.
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "tool\publish-embedded.ps1" -OutputDirectory "%STAGE%"
if errorlevel 1 goto :failed

if not exist bin-single mkdir bin-single || goto :failed
copy /Y /B "%STAGE%\TrafficNode.exe" "bin-single\TrafficNode.exe" >nul || goto :failed
copy /Y /B "%STAGE%\Kawattayo.Avalonia.exe" "%OUTPUT%" >nul || goto :failed
echo Executable: %CD%\%OUTPUT%
popd
exit /b 0

:failed
echo Single-file build failed. 1>&2
popd
exit /b 1
