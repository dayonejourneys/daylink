# DayLink for Windows - engine setup
#
# Downloads the tools DayLink drives into the engine folder:
#   adb.exe (+ its two DLLs)  from Google's platform-tools
#   ffmpeg.exe                from the gyan.dev essentials build
#   toolya.exe                from the latest grom-labs/toolya release
# and the natartos mod files into engine\dist, then offers the one-time
# goggles setup (toolya adb + natartos install, the same steps as the
# Mac install.sh; mods go to /vendor only, never /system).
#
# Anything already present is skipped, so re-running is safe.
# Called by install.ps1 and by the Inno Setup package after install;
# can also be run by hand:  powershell -ExecutionPolicy Bypass -File engine-setup.ps1

param(
    [string]$EngineDir = (Join-Path $PSScriptRoot 'engine'),
    [switch]$SkipGogglesSetup
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$DistDir = Join-Path $EngineDir 'dist'
$Tmp     = Join-Path $env:TEMP 'daylink-engine-setup'

function Step($text) { Write-Host ""; Write-Host "== $text" -ForegroundColor Cyan }
function Ok($text)   { Write-Host "   $text" -ForegroundColor Green }
function Warn($text) { Write-Host "   $text" -ForegroundColor Yellow }

function Get-File($url, $out) {
    Write-Host "   Downloading $url"
    Invoke-WebRequest -Uri $url -OutFile $out -UseBasicParsing
}

function Get-GitHubAsset($repo, $namePattern) {
    $api = "https://api.github.com/repos/$repo/releases/latest"
    $rel = Invoke-RestMethod -Uri $api -Headers @{ 'User-Agent' = 'DayLink-Installer' }
    $asset = $rel.assets | Where-Object { $_.name -match $namePattern } | Select-Object -First 1
    if ($asset) { return $asset.browser_download_url }
    return $null
}

New-Item -ItemType Directory -Force -Path $EngineDir | Out-Null
New-Item -ItemType Directory -Force -Path $Tmp | Out-Null

Step "Engine tools (adb, ffmpeg, toolya)"

if (Test-Path (Join-Path $EngineDir 'adb.exe')) {
    Ok "adb already present, skipped."
} else {
    $zip = Join-Path $Tmp 'platform-tools.zip'
    Get-File 'https://dl.google.com/android/repository/platform-tools-latest-windows.zip' $zip
    Expand-Archive $zip (Join-Path $Tmp 'platform-tools') -Force
    $pt = Join-Path $Tmp 'platform-tools\platform-tools'
    Copy-Item (Join-Path $pt 'adb.exe') $EngineDir
    Copy-Item (Join-Path $pt 'AdbWinApi.dll') $EngineDir
    Copy-Item (Join-Path $pt 'AdbWinUsbApi.dll') $EngineDir
    Ok "adb installed."
}

if (Test-Path (Join-Path $EngineDir 'ffmpeg.exe')) {
    Ok "ffmpeg already present, skipped."
} else {
    $zip = Join-Path $Tmp 'ffmpeg.zip'
    Get-File 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip' $zip
    Expand-Archive $zip (Join-Path $Tmp 'ffmpeg') -Force
    $ff = Get-ChildItem (Join-Path $Tmp 'ffmpeg') -Recurse -Filter 'ffmpeg.exe' | Select-Object -First 1
    if (-not $ff) { throw "ffmpeg.exe was not inside the downloaded archive." }
    Copy-Item $ff.FullName $EngineDir
    Ok "ffmpeg installed."
}

if (Test-Path (Join-Path $EngineDir 'toolya.exe')) {
    Ok "toolya already present, skipped."
} else {
    $url = Get-GitHubAsset 'grom-labs/toolya' 'windows'
    if (-not $url) {
        Warn "Could not find a Windows toolya build in the latest release."
        Warn "Download toolya.exe by hand from https://github.com/grom-labs/toolya/releases and put it in $EngineDir."
    } elseif ($url -match '\.zip$') {
        $zip = Join-Path $Tmp 'toolya.zip'
        Get-File $url $zip
        Expand-Archive $zip (Join-Path $Tmp 'toolya') -Force
        $t = Get-ChildItem (Join-Path $Tmp 'toolya') -Recurse -Filter 'toolya.exe' | Select-Object -First 1
        if ($t) { Copy-Item $t.FullName $EngineDir; Ok "toolya installed." }
        else { Warn "toolya.exe was not inside the downloaded archive: $url" }
    } else {
        Get-File $url (Join-Path $EngineDir 'toolya.exe')
        Ok "toolya installed."
    }
}

Step "natartos mod files (for the one-time goggles setup)"
if (Test-Path $DistDir) {
    Ok "Mod files already present, skipped."
} else {
    $url = Get-GitHubAsset 'suhocki/dji-goggles3-pc-display' 'natartos-eyepiece-dist\.tar\.gz$'
    if (-not $url) {
        Warn "Could not find the natartos dist in the latest release."
        Warn "Download natartos-eyepiece-dist.tar.gz from https://github.com/suhocki/dji-goggles3-pc-display/releases and extract it into $DistDir by hand."
    } else {
        $tgz = Join-Path $Tmp 'natartos.tar.gz'
        Get-File $url $tgz
        New-Item -ItemType Directory -Force -Path $DistDir | Out-Null
        tar.exe -xzf $tgz -C $DistDir
        if ($LASTEXITCODE -eq 0) { Ok "Mod files ready in engine\dist." }
        else { Warn "Extracting the mod files failed; extract $tgz into $DistDir by hand." }
    }
}

if (-not $SkipGogglesSetup) {
    Step "Goggles setup"
    $toolya = Join-Path $EngineDir 'toolya.exe'
    if ((Test-Path $toolya) -and (Test-Path $DistDir)) {
        $answer = Read-Host "Set up a pair of Goggles 3 now? Plug them in by USB data cable and power them on first (y/n)"
        if ($answer -match '^(y|yes)$') {
            Write-Host "   Enabling adb on the goggles (the root step)..."
            & $toolya adb --yes --no-telemetry
            Write-Host "   Installing the natartos mods..."
            & $toolya natartos install --local $DistDir --mods overlay,popen,menu,stream,zuim_eyepiece --yes
            Ok "Goggles setup finished. Future Connects in DayLink just work."
        } else {
            Warn "Skipped. Re-run this script any time to do it later."
        }
    } else {
        Warn "toolya or the mod files are missing, so the goggles setup is skipped. Fix the warnings above and re-run."
    }
}

Remove-Item $Tmp -Recurse -Force -ErrorAction SilentlyContinue
