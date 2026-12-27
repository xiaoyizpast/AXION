@echo off
setlocal
title AXION Hardware Probe Launcher

if not exist "%~dp0AXION-Hardware-Probe.ps1" (
    echo [ERROR] AXION-Hardware-Probe.ps1 not found in this folder.
    echo Please extract the entire ZIP archive before running this launcher.
    pause
    exit /b 1
)

net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Requesting Administrator privileges for read-only BIOS WMI / ACPI / MSR probe...
    set "AXION_PROBE_BAT=%~f0"
    powershell -NoProfile -Command "Start-Process -FilePath $env:AXION_PROBE_BAT -Verb RunAs"
    exit /b %errorlevel%
)

cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0AXION-Hardware-Probe.ps1" -OpenOutputFolder
set "PROBE_RC=%errorlevel%"
if %PROBE_RC% neq 0 (
    echo.
    echo [ERROR] Probe exited with code %PROBE_RC%.
)
echo.
pause
exit /b %PROBE_RC%
