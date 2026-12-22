@echo off
setlocal
set "OMEN_DIR=%~dp0"
set "OMEN_EXE=%~dp0Omen8F06Hub.exe"
if not exist "%OMEN_EXE%" (
    echo [ERROR] Omen8F06Hub.exe not found. Please run build.ps1 first.
    pause
    exit /b 1
)
net session >nul 2>&1
if %errorlevel% neq 0 (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath $env:OMEN_EXE -ArgumentList '--wait-single-instance','--unlock-live' -WorkingDirectory $env:OMEN_DIR -Verb RunAs"
    exit /b 0
)
start "" "%OMEN_EXE%" --wait-single-instance --unlock-live
exit /b 0
