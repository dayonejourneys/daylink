# DayLink for Windows - script uninstaller
#
# Clean removal for the script install (install.bat / install.ps1):
#   1. Offers to remove the natartos mod files from a pair of goggles
#      first, while toolya is still on disk to do it.
#   2. Removes the Desktop and Start Menu shortcuts.
#   3. Removes the whole install folder (%LOCALAPPDATA%\DayLink),
#      engine tools and mod files included.
#
# If DayLink was installed with the Inno Setup package, this script
# says so and stops: that install has its own uninstaller in
# Settings > Apps, which also removes the engine folder.
#
# Run it by double-clicking uninstall.bat next to this file.

$ErrorActionPreference = 'Stop'

$Dest    = Join-Path $env:LOCALAPPDATA 'DayLink'
$Engine  = Join-Path $Dest 'engine'
$toolya  = Join-Path $Engine 'toolya.exe'

function Step($text) { Write-Host ""; Write-Host "== $text" -ForegroundColor Cyan }
function Ok($text)   { Write-Host "   $text" -ForegroundColor Green }
function Warn($text) { Write-Host "   $text" -ForegroundColor Yellow }

Write-Host "DayLink for Windows - uninstaller" -ForegroundColor White

if (-not (Test-Path $Dest)) {
    Warn "No script install found at $Dest. Nothing to remove."
    Warn "If you installed with DayLink-Setup, use Settings > Apps > DayLink > Uninstall instead."
    exit 0
}
if (Test-Path (Join-Path $Dest 'unins000.exe')) {
    Warn "This copy of DayLink was installed with the Setup package."
    Warn "Please remove it with Settings > Apps > DayLink > Uninstall so its own uninstaller can clean up."
    exit 0
}

Step "Goggles"
if (Test-Path $toolya) {
    $answer = Read-Host "Also remove the DayLink mod files from a pair of Goggles 3? Plug them in by USB and power them on first (y/n)"
    if ($answer -match '^(y|yes)$') {
        & $toolya natartos uninstall
        Ok "Mod files removed. Reboot the goggles and they are fully stock."
    } else {
        Warn "Skipped. The goggles keep their mod files; they do nothing while the goggles run stock, and a reboot always returns stock behavior."
    }
} else {
    Warn "toolya is not in the engine folder, so the goggles cleanup is skipped."
}

Step "Shortcuts"
foreach ($lnkPath in @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'DayLink.lnk'),
    (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\DayLink.lnk')
)) {
    if (Test-Path $lnkPath) { Remove-Item $lnkPath -Force }
}
Ok "Shortcuts removed."

Step "Files"
Remove-Item $Dest -Recurse -Force
Ok "Removed $Dest"

Write-Host ""
Write-Host "DayLink is gone. Thank you for flying with us." -ForegroundColor White
