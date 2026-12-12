; DayLink WinUI Round 4 - NSIS installer script
;
; Round 4: the parity fix round (PARITY-REVIEW-2026-12-12.md) on
; top of the driver-setup build - the window pick reaches the
; capture and switches a live session, the Connect setup card,
; the splash ahead of the encoder probes, the matte black icon -
; and the one-time goggles-connection driver setup rides along
; unchanged (it is still unproven in the field; this build is its
; next vehicle). Adapted from DayLink-WinUI-DriverTest.nsi, with
; the driver-payload wiring from driver-payload.nsh applied (the
; include below, and DayLinkRequireDriverPayload as the first line
; of SecMain): makensis REFUSES to build this installer when the
; payload lacks any of the three driver files, so the build can
; never silently ship without its driver package.
;
; Naming is Brock's override (Dec 12, 2026), superseding the
; parity review's item-4 recommendation: everything user-visible
; is just "DayLink" - the install folder (%LOCALAPPDATA%\DayLink,
; the shipping layout), the desktop and Start Menu shortcuts, and
; the Add/Remove Programs display name. The known cost, accepted:
; the desktop holds exactly one DayLink.lnk per user, so this
; build and the shipping app cannot sit side by side as separate
; icons - the later install's shortcut wins, and either
; uninstaller removes it. Test rounds are uninstalled before the
; next lands, so the collision never bites in the test routine.
; Internals are unchanged: the app's single-instance mutex and
; the driver modes keep their existing names.
;
; The payload is the win-x64 publish folder from the
; winui-round4 workflow artifact, which already carries
; engine\driver\ (the signed DayLinkGoggles.inf + catalog +
; DayLinkDriverCert.cer, built and folded in on the CI runner),
; with the engine tools merged in at packaging time.
;
; The OUTPUT NAME is the release name, per Brock's standing rule
; (Dec 12, 2026, strengthened the same day): every Windows
; installer delivered to him, test builds included, is named
; DayLink-<version>-Windows.exe - the same pattern as the Mac's
; DayLink-<version>-Mac.pkg, and the name the website's download
; links point at.
;
; Deliberately NO taskkill close step: the exe is named
; DayLink.exe, and taskkill by image name would also kill any
; other DayLink window. Close the DayLink window before
; reinstalling or uninstalling.
;
; Defines (override on the makensis command line):
;   PAYLOAD  - folder containing the win-x64 publish output
;              (default: payload\ beside this script)
;   OUTFILE  - installer path to write
;              (default: DayLink-0.9-Windows.exe beside this script)

Unicode True

!include "MUI2.nsh"
!include "driver-payload.nsh"

!ifndef PAYLOAD
  !define PAYLOAD "payload"
!endif
!ifndef OUTFILE
  !define OUTFILE "DayLink-0.9-Windows.exe"
!endif

Name "DayLink"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\DayLink"
RequestExecutionLevel user
BrandingText "DayOneJourneys"

SetCompressor lzma
SetCompressorDictSize 8
; CRCCheck off (parity review item 5): NSIS's default startup CRC
; reads and checks the whole ~122 MB file before the first page
; can paint - the remaining frozen look at launch. The delivered
; asset's SHA-256 is verified against GitHub's digest at upload
; time, so integrity is covered without a per-launch full-file
; pass. Cost: zero bytes; the compressor stays non-solid lzma.
CRCCheck off

VIProductVersion "0.9.0.0"
VIAddVersionKey "ProductName" "DayLink"
VIAddVersionKey "CompanyName" "DayOneJourneys"
VIAddVersionKey "FileDescription" "DayLink Setup"
VIAddVersionKey "FileVersion" "0.9.0.0"

; ---------------------------------------------------------------------------
; Pages
; ---------------------------------------------------------------------------

!define MUI_ICON "..\..\assets\DayLink.ico"
!define MUI_UNICON "..\..\assets\DayLink.ico"
!define MUI_ABORTWARNING

!define MUI_WELCOMEPAGE_TITLE "Welcome to DayLink Setup"
!define MUI_WELCOMEPAGE_TEXT "This installs DayLink: the Round 4 app - the window chooser now switches a live stream, the setup card shows setup as it happens, and at the first Connect, DayLink offers to set up Windows' permission to talk to the goggles itself, with one explained Windows prompt, instead of the manual Zadig step.$\r$\n$\r$\nClose the DayLink window before reinstalling or uninstalling."

!define MUI_FINISHPAGE_RUN "$INSTDIR\DayLink.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch DayLink"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

; ---------------------------------------------------------------------------
; Install
; ---------------------------------------------------------------------------

Section "DayLink" SecMain
  !insertmacro DayLinkRequireDriverPayload
  SectionIn RO

  SetOutPath "$INSTDIR"
  File /r "${PAYLOAD}\*.*"

  CreateDirectory "$SMPROGRAMS\DayLink"
  CreateShortcut "$SMPROGRAMS\DayLink\DayLink.lnk" "$INSTDIR\DayLink.exe"
  CreateShortcut "$SMPROGRAMS\DayLink\Uninstall DayLink.lnk" "$INSTDIR\Uninstall.exe"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "DisplayName" "DayLink"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "DisplayVersion" "0.9"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "Publisher" "DayOneJourneys"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "DisplayIcon" "$INSTDIR\DayLink.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "NoRepair" 1
SectionEnd

Section "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\DayLink.lnk" "$INSTDIR\DayLink.exe"
SectionEnd

; ---------------------------------------------------------------------------
; Uninstall
; ---------------------------------------------------------------------------

Section "Uninstall"
  Delete "$DESKTOP\DayLink.lnk"
  Delete "$SMPROGRAMS\DayLink\DayLink.lnk"
  Delete "$SMPROGRAMS\DayLink\Uninstall DayLink.lnk"
  RMDir "$SMPROGRAMS\DayLink"

  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink"

  ; The entire DayLink folder tree goes, exactly as the shipping
  ; uninstaller does it: the folder is the app's whole footprint -
  ; the app files, and the settings and session logs the app keeps
  ; in the same folder. Nothing outside it is touched. /REBOOTOK
  ; covers a still-running exe. The goggles-connection driver
  ; package, if setup installed it, is NOT removed here - it lives
  ; in Windows' driver store, is inert without the goggles, and
  ; its removal is the app's own --driver-remove mode (see
  ; driver\README.md).
  RMDir /r /REBOOTOK "$INSTDIR"
SectionEnd
