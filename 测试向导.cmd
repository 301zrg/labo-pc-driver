@echo off
cd /d "%~dp0"
if not exist "%~dp0artifacts\Desktop\LaboPc.Desktop.exe" (
    echo Published test wizard is missing. Run build.ps1 -Test -Publish first.
    pause
    exit /b 1
)
start "" "%~dp0artifacts\Desktop\LaboPc.Desktop.exe" --test-wizard
