@echo off
setlocal
set "EXE=%~dp0AXION.exe"
if not exist "%EXE%" ( echo Missing AXION.exe & pause & exit /b 1 )
start "" "%EXE%" --sim --sim-board 8E35 --sim-advanced %*
