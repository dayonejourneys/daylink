@echo off
REM DayLink for Windows - double-click installer.
REM Runs install.ps1 with a one-time execution-policy bypass that applies
REM to this run only; nothing about the PC's settings is changed.
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"
echo.
pause
