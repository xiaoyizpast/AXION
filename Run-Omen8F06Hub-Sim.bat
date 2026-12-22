@echo off
setlocal
set "OMEN_EXE=%~dp0Omen8F06Hub.exe"
if not exist "%OMEN_EXE%" (
    echo [ERROR] Omen8F06Hub.exe not found. Please run build.ps1 first.
    pause
    exit /b 1
)
start "" "%OMEN_EXE%" --sim
exit /b 0
