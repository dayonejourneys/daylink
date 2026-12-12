<#
.SYNOPSIS
  Builds DayLink's goggles-connection driver package: catalog + signature
  + the public certificate the app's setup mode installs.

.DESCRIPTION
  Run this on the Windows build machine (or the Windows CI runner) from
  any folder. It produces, in -OutputDir:

    DayLinkGoggles.inf    (copied from beside this script)
    DayLinkGoggles.cat    (built by Inf2Cat, signed here)
    DayLinkDriverCert.cer (the public half of the signing certificate)

  Those three files are the whole driver payload: packaging places
  them in engine\driver\ inside the installer payload (see README.md
  in this folder). There is no separate setup program - the app
  binary itself installs the package (its --driver-setup mode).

  The certificate procedure is deterministic:
    * The script looks for an existing code-signing certificate with
      the subject "CN=DayLink Driver Signing" in Cert:\CurrentUser\My.
    * If there is none, it creates one (self-signed, SHA-256, 10-year
      validity - long on purpose: an unsigned-timestamp catalog is
      judged against the certificate's lifetime, and this package is
      rebuilt rarely; the date is written in the build summary).
    * The catalog is signed with that certificate, and the SAME run
      exports its public half as DayLinkDriverCert.cer, so the shipped
      trio (INF + catalog + certificate) is always self-consistent.

  A fresh certificate per build machine is therefore acceptable: the
  certificate's only job is to let the customer's machine trust this
  one catalog at setup time. The app's --driver-setup mode installs
  the shipped .cer into the machine's Trusted Root and Trusted
  Publishers stores before installing the package. No identity is
  promised across machines or releases - this is the interim
  self-signed route Brock
  chose on Dec 12, 2026; when attestation signing arrives, only the
  catalog's signature changes, and this script's certificate step is
  retired. No Certum or EV material is involved here.

  Runner note (GitHub windows-latest): the hosted image carries the
  Windows SDK and the WDK, so Find-SdkTool locates signtool.exe and
  Inf2Cat.exe under "Windows Kits\10\bin" with no extra install
  step. If a future image drops either tool, Find-SdkTool throws
  and the CI step fails loudly rather than shipping an unsigned or
  catalog-less package.

  Tools required (Windows SDK): Inf2Cat.exe and signtool.exe. The
  script finds them under the newest "Windows Kits\10\bin" folder
  unless -SdkBinDir points at one directly.

.EXAMPLE
  .\build-driver-package.ps1
  .\build-driver-package.ps1 -OutputDir C:\payload\engine\driver
#>
[CmdletBinding()]
param(
    [string]$InfPath = (Join-Path $PSScriptRoot 'DayLinkGoggles.inf'),
    [string]$OutputDir = (Join-Path $PSScriptRoot 'package'),
    [string]$SdkBinDir = ''
)

$ErrorActionPreference = 'Stop'

$CertSubject = 'CN=DayLink Driver Signing'
$CertFriendlyName = 'DayLink Driver Signing'

function Find-SdkTool([string]$Name) {
    if ($SdkBinDir -and (Test-Path (Join-Path $SdkBinDir $Name))) {
        return (Join-Path $SdkBinDir $Name)
    }
    $kitsRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (Test-Path $kitsRoot) {
        $candidate = Get-ChildItem $kitsRoot -Directory |
            Sort-Object Name -Descending |
            ForEach-Object { Join-Path $_.FullName "x64\$Name" } |
            Where-Object { Test-Path $_ } |
            Select-Object -First 1
        if ($candidate) { return $candidate }
    }
    $onPath = Get-Command $Name -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    throw "Could not find $Name. Install the Windows SDK or pass -SdkBinDir."
}

# --- 1. The signing certificate (create once per build machine) -----------

$cert = Get-ChildItem Cert:\CurrentUser\My |
    Where-Object { $_.Subject -eq $CertSubject -and $_.HasPrivateKey } |
    Sort-Object NotAfter -Descending |
    Select-Object -First 1

if (-not $cert) {
    Write-Host "Creating the DayLink driver signing certificate ($CertSubject)..."
    $cert = New-SelfSignedCertificate `
        -Type CodeSigningCert `
        -Subject $CertSubject `
        -FriendlyName $CertFriendlyName `
        -CertStoreLocation Cert:\CurrentUser\My `
        -HashAlgorithm SHA256 `
        -KeyUsage DigitalSignature `
        -NotAfter (Get-Date).AddYears(10)
    Write-Host "Created. Thumbprint $($cert.Thumbprint), valid until $($cert.NotAfter.ToString('yyyy-MM-dd'))."
} else {
    Write-Host "Reusing the DayLink driver signing certificate. Thumbprint $($cert.Thumbprint), valid until $($cert.NotAfter.ToString('yyyy-MM-dd'))."
}

# --- 2. Stage the package -------------------------------------------------

if (-not (Test-Path $InfPath)) { throw "INF not found: $InfPath" }
New-Item -ItemType Directory -Force $OutputDir | Out-Null
Copy-Item $InfPath (Join-Path $OutputDir 'DayLinkGoggles.inf') -Force
# Stale outputs from an earlier run must never survive into a new
# one: the catalog would sign the wrong file set, and a stale .cer
# sitting in the folder would be swept into the new catalog by
# Inf2Cat (it catalogs every file in the driver folder) and then
# overwritten by this run's export - a mismatched trio.
Remove-Item (Join-Path $OutputDir 'DayLinkGoggles.cat') -ErrorAction SilentlyContinue
Remove-Item (Join-Path $OutputDir 'DayLinkDriverCert.cer') -ErrorAction SilentlyContinue

# --- 3. Build the catalog -------------------------------------------------

$inf2cat = Find-SdkTool 'Inf2Cat.exe'
Write-Host "Building the catalog with $inf2cat ..."
# Inf2Cat has no generic "10_ARM64" identifier - the plain Windows 10
# row of its /os table is x86/x64 only, and every ARM64 identifier is
# release-specific. 10_VB_ARM64 is the broadest one (Windows 10
# 2004/20H2/21H1/21H2/22H2 on ARM64); it pairs with the generic 10_X64.
& $inf2cat /driver:"$OutputDir" /os:10_X64,10_VB_ARM64
if ($LASTEXITCODE -ne 0) { throw "Inf2Cat failed with exit code $LASTEXITCODE." }
$catPath = Join-Path $OutputDir 'DayLinkGoggles.cat'
if (-not (Test-Path $catPath)) { throw "Inf2Cat reported success but $catPath is missing." }

# --- 4. Sign the catalog --------------------------------------------------

$signtool = Find-SdkTool 'signtool.exe'
Write-Host "Signing the catalog with $signtool ..."
# No timestamp server: a timestamp from a public TSA would be one more
# network dependency for every build, and the certificate's 10-year
# validity (above) is the interim route's answer to signature ageing.
& $signtool sign /s My /n 'DayLink Driver Signing' /fd SHA256 `
    /d 'DayLink Goggles Connection' "$catPath"
if ($LASTEXITCODE -ne 0) { throw "signtool failed with exit code $LASTEXITCODE." }

# --- 5. Export the public certificate (the app's setup mode installs it) --

$cerPath = Join-Path $OutputDir 'DayLinkDriverCert.cer'
Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null

Write-Host ''
Write-Host 'Driver package built:'
Write-Host "  $OutputDir\DayLinkGoggles.inf"
Write-Host "  $catPath"
Write-Host "  $cerPath"
Write-Host "Signing certificate thumbprint: $($cert.Thumbprint)"
Write-Host 'Next: place the three files above in engine\driver\ in the'
Write-Host 'installer payload (CI does this into the publish output).'
