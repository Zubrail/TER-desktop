@echo off
setlocal
set "TER_PREFLIGHT_TEST_ROOT=%~dp0"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "& ([scriptblock]::Create([IO.File]::ReadAllText((Join-Path $env:TER_PREFLIGHT_TEST_ROOT 'check-ps51-preflight.ps1'))))" > "%~dp0native-result.txt" 2>&1
set "TER_CHECK_EXIT=%ERRORLEVEL%"
type "%~dp0native-result.txt"
echo Exit=%TER_CHECK_EXIT%
pause
exit /b %TER_CHECK_EXIT%
