@echo off
setlocal
start "" /min /d "%TEMP%" "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0remove-agrmes.ps1"
