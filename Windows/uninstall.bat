@echo off
REM DayLink for Windows - double-click uninstaller (script install only).
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1"
echo.
pause
