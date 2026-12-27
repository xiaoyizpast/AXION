@echo off
setlocal
set "EXE=%~dp0AXION.exe"
if not exist "%EXE%" set "EXE=%~dp0..\work\Omen8F06Hub\AXION.exe"
start "" "%EXE%" --sim --sim-board 8D41 --sim-advanced %*
