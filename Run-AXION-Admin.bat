@echo off
setlocal
set "AXION_EXE=%~dp0AXION.exe"
if not exist "%AXION_EXE%" (
    echo [ERROR] AXION.exe not found. Please run build.ps1 first.
    pause
    exit /b 1
)
start "" "%AXION_EXE%" --wait-single-instance --unlock-live
exit /b 0
