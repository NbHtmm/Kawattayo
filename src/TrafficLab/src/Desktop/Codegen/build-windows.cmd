@echo off
rem Build protocol_codec.lib (/MT) from a Visual Studio Developer Command Prompt.
setlocal
cd /d "%~dp0"
where cl >nul 2>nul || (echo Run this from a Visual Studio Developer Command Prompt. & exit /b 1)
cl /nologo /c /O2 /MT /W4 /TC protocol_codec.c || exit /b 1
lib /nologo /OUT:protocol_codec.lib protocol_codec.obj || exit /b 1
echo Built protocol_codec.lib
