@echo off
cd /d "%~dp0"
if exist "%~dp0artifacts\Desktop\LaboPc.Desktop.exe" (
    start "" "%~dp0artifacts\Desktop\LaboPc.Desktop.exe"
) else (
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0start.ps1"
)
