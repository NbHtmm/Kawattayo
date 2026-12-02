@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0capture-support.ps1" -Mode Logman
set "CAPTURE_EXIT=%errorlevel%"
echo.
pause
exit /b %CAPTURE_EXIT%
