@echo off
REM Build the professional DayLink installer (DayLink-Setup-1.0.0.exe)
REM with Inno Setup 6. Run on a Windows PC.
cd /d "%~dp0"

if not exist "..\dist\DayLink.exe" (
  echo DayLink.exe has not been built yet.
  echo Run ..\build.bat first, then run this again.
  pause
  exit /b 1
)

set ISCC=
where ISCC.exe >nul 2>nul && set ISCC=ISCC.exe
if not defined ISCC if exist "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" set ISCC="C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
if not defined ISCC if exist "C:\Program Files\Inno Setup 6\ISCC.exe" set ISCC="C:\Program Files\Inno Setup 6\ISCC.exe"
if not defined ISCC (
  echo Inno Setup 6 was not found on this PC.
  echo It is free - download it from https://jrsoftware.org/isdl.php
  echo Install it, then run this file again.
  pause
  exit /b 1
)

echo Building the installer with Inno Setup...
%ISCC% DayLink-Setup.iss
if errorlevel 1 (
  echo.
  echo Installer build failed. Leave this window open and note what it says.
  pause
  exit /b 1
)
echo.
echo Built: output\DayLink-Setup-1.0.0.exe
echo That single file is the professional installer: setup wizard, readme,
echo shortcuts, uninstaller, and the engine download step at the end.
pause
