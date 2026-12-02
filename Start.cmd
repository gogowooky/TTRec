@echo off
setlocal
cd /d "%~dp0"

"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -File "%~dp0Main.ps1"
set "EXIT_CODE=%ERRORLEVEL%"

if not "%EXIT_CODE%"=="0" (
    echo.
    echo [TTRec] 起動に失敗しました ^(終了コード: %EXIT_CODE%^)。
    echo 配布ZIPのブロックや実行ポリシーにより起動できない場合は、信頼性を確認の上、
    echo 一時的なプロセス指定 ^(-ExecutionPolicy Bypass^) またはファイルのブロック解除をご確認ください。
    echo.
    pause
)

exit /b %EXIT_CODE%
