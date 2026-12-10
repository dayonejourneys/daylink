@echo off
REM Build DayLink for Windows as a single .exe (run on a Windows PC with the .NET 8 SDK installed).
cd /d "%~dp0"
echo Building DayLink (Release, win-x64, single file)...
dotnet publish DayLink.Windows.csproj -c Release -r win-x64 --self-contained true -o dist
if errorlevel 1 (
  echo.
  echo Build failed. Leave this window open and tell Theresa what it says.
  pause
  exit /b 1
)
echo.
echo Built dist\DayLink.exe
echo Next: double-click install.bat - it installs DayLink, downloads the
echo engine tools (toolya, adb, ffmpeg) and the natartos mod files for you,
echo and creates shortcuts.
echo.
pause
