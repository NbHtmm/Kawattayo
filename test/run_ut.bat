@echo off
setlocal
pushd "%~dp0.." || exit /b 1
set "UT_POWERSHELL=powershell.exe"
where pwsh.exe >nul 2>nul && set "UT_POWERSHELL=pwsh.exe"
"%UT_POWERSHELL%" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File test\UT\run.ps1 %*
set "status=%ERRORLEVEL%"
popd
exit /b %status%
