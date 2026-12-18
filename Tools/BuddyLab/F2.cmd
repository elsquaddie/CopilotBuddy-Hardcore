@echo off
setlocal
"%ProgramFiles%\PowerShell\7\pwsh.exe" -NoProfile -File "%~dp0server\f2-session.ps1"
if errorlevel 1 pause
