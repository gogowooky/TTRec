@echo off
setlocal
cd /d "%~dp0"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -File ".\Main.ps1" %*
set "EXIT_CODE=%ERRORLEVEL%"
if not "%EXIT_CODE%"=="0" (
    echo.
    echo [TTRec] Failed to start ^(ExitCode: %EXIT_CODE%^).
    echo If blocked by ExecutionPolicy on a downloaded ZIP, check file unblock or run with -ExecutionPolicy Bypass.
    echo.
    pause
)
exit /b %EXIT_CODE%
