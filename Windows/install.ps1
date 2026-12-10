# DayLink for Windows - script installer
#
# The no-frills companion to the Inno Setup package: same result, no
# installer builder needed. What it does:
#   1. Installs DayLink.exe into %LOCALAPPDATA%\DayLink (no admin needed).
#   2. Runs engine-setup.ps1 to fill the engine folder (adb, ffmpeg,
#      toolya, natartos mod files) and offer the one-time goggles setup.
#   3. Creates Desktop and Start Menu shortcuts.
# Re-running is safe: anything already present is skipped.
#
# Run it by double-clicking install.bat next to this file.

$ErrorActionPreference = 'Stop'

$Here   = Split-Path -Parent $MyInvocation.MyCommand.Path
$Dest   = Join-Path $env:LOCALAPPDATA 'DayLink'
$Engine = Join-Path $Dest 'engine'

function Step($text) { Write-Host ""; Write-Host "== $text" -ForegroundColor Cyan }
function Ok($text)   { Write-Host "   $text" -ForegroundColor Green }
function Fail($text) { Write-Host ""; Write-Host "INSTALL STOPPED: $text" -ForegroundColor Red; exit 1 }

Write-Host "DayLink for Windows - installer" -ForegroundColor White
Write-Host "Install folder: $Dest"

Step "DayLink app"
$srcExe = Join-Path $Here 'dist\DayLink.exe'
if (-not (Test-Path $srcExe)) { $srcExe = Join-Path $Here 'DayLink.exe' }
if (-not (Test-Path $srcExe)) {
    Fail "DayLink.exe not found. Build it first: install the .NET 8 SDK, then double-click build.bat in this folder, then run this installer again."
}
New-Item -ItemType Directory -Force -Path $Engine | Out-Null
Copy-Item $srcExe (Join-Path $Dest 'DayLink.exe') -Force
Ok "DayLink.exe installed."

Step "Engine"
& (Join-Path $Here 'engine-setup.ps1') -EngineDir $Engine

Step "Shortcuts"
$shell = New-Object -ComObject WScript.Shell
$exePath = Join-Path $Dest 'DayLink.exe'
foreach ($lnkPath in @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'DayLink.lnk'),
    (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\DayLink.lnk')
)) {
    $lnk = $shell.CreateShortcut($lnkPath)
    $lnk.TargetPath = $exePath
    $lnk.WorkingDirectory = $Dest
    $lnk.IconLocation = $exePath
    $lnk.Description = 'DayLink - PC screen to DJI Goggles 3'
    $lnk.Save()
}
Ok "Desktop and Start Menu shortcuts created."

Write-Host ""
Write-Host "Done. DayLink is installed at $Dest" -ForegroundColor White
Write-Host "Launch it from the Desktop shortcut, plug in the goggles, and tap Connect."
Write-Host "If Windows shows a blue SmartScreen box for DayLink.exe, choose 'More info' then 'Run anyway' - that is the one-time prompt for an unsigned app."
