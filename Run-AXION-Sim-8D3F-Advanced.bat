@echo off
setlocal
set "EXE=%~dp0AXION.exe"
if not exist "%EXE%" set "EXE=C:\Users\?\Documents\Codex\2026-12-23\https-github-com-xiaoyizpast-omen8f06hub-https-2\work\Omen8F06Hub\AXION.exe"
start "" "%EXE%" --sim --sim-board 8D3F --sim-advanced %*
