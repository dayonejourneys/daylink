; DayLink WinUI Driver Test - NSIS installer script
;
; The driver-setup branch's test installer: the Round 3 app plus
; the one-time goggles-connection driver setup (Brock's option 1,
; Dec 12, 2026). Adapted from DayLink-WinUI-Round3.nsi with the
; driver-payload wiring from driver-payload.nsh applied (the
; include below, and DayLinkRequireDriverPayload as the first line
; of SecMain): makensis REFUSES to build this installer when the
; payload lacks any of the three driver files, so a driver test
; build can never silently ship without its driver package.
;
; Its OWN install folder (%LOCALAPPDATA%\DayLink-DriverTest), its
; own shortcuts and its own Add/Remove Programs entry, so it
; installs beside the Round 3 build and the shipping app on the
; test machine and never touches either. The payload is the
; win-x64 publish folder from the winui-driver-setup workflow
; artifact, which already carries engine\driver\ (the signed
; DayLinkGoggles.inf + catalog + DayLinkDriverCert.cer, built and
; folded in on the CI runner).
;
; The OUTPUT NAME is the release name, per Brock's standing rule
; (Dec 12, 2026, strengthened the same day): every Windows
; installer delivered to him, test builds included, is named
; DayLink-<version>-Windows.exe — the same pattern as the Mac's
; DayLink-<version>-Mac.pkg, and the name the website's download
; links point at. No more RoundN asset names.
;
; Deliberately NO taskkill close step: the exe is named DayLink.exe,
; and taskkill by image name would also kill the shipping app. Close
; the DayLink Driver Test window before reinstalling or
; uninstalling.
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

Name "DayLink Driver Test"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\DayLink-DriverTest"
RequestExecutionLevel user
BrandingText "DayOneJourneys"

SetCompressor lzma
SetCompressorDictSize 8

VIProductVersion "0.9.0.0"
VIAddVersionKey "ProductName" "DayLink Driver Test"
VIAddVersionKey "CompanyName" "DayOneJourneys"
VIAddVersionKey "FileDescription" "DayLink Driver Test Setup"
VIAddVersionKey "FileVersion" "0.9.0.0"

; ---------------------------------------------------------------------------
; Pages
; ---------------------------------------------------------------------------

!define MUI_ICON "..\..\assets\DayLink.ico"
!define MUI_UNICON "..\..\assets\DayLink.ico"
!define MUI_ABORTWARNING

!define MUI_WELCOMEPAGE_TITLE "Welcome to DayLink Driver Test Setup"
!define MUI_WELCOMEPAGE_TEXT "This installs the DayLink driver test build: the Round 3 app (chooser, Full Screen at every launch), plus the one-time goggles-connection setup — at the first Connect, DayLink offers to set up Windows' permission to talk to the goggles itself, with one explained Windows prompt, instead of the manual Zadig step. It installs beside DayLink, in its own folder, and never touches the shipping app.$\r$\n$\r$\nClose the DayLink Driver Test window before reinstalling or uninstalling."

!define MUI_FINISHPAGE_RUN "$INSTDIR\DayLink.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch DayLink Driver Test"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

; ---------------------------------------------------------------------------
; Install
; ---------------------------------------------------------------------------

Section "DayLink Driver Test" SecMain
  !insertmacro DayLinkRequireDriverPayload
  SectionIn RO

  SetOutPath "$INSTDIR"
  File /r "${PAYLOAD}\*.*"

  CreateDirectory "$SMPROGRAMS\DayLink Driver Test"
  CreateShortcut "$SMPROGRAMS\DayLink Driver Test\DayLink Driver Test.lnk" "$INSTDIR\DayLink.exe"
  CreateShortcut "$SMPROGRAMS\DayLink Driver Test\Uninstall Driver Test.lnk" "$INSTDIR\Uninstall.exe"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkDriverTest" "DisplayName" "DayLink Driver Test"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkDriverTest" "DisplayVersion" "0.9"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkDriverTest" "Publisher" "DayOneJourneys"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkDriverTest" "DisplayIcon" "$INSTDIR\DayLink.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkDriverTest" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkDriverTest" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkDriverTest" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkDriverTest" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkDriverTest" "NoRepair" 1
SectionEnd

Section "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\DayLink Driver Test.lnk" "$INSTDIR\DayLink.exe"
SectionEnd

; ---------------------------------------------------------------------------
; Uninstall
; ---------------------------------------------------------------------------

Section "Uninstall"
  Delete "$DESKTOP\DayLink Driver Test.lnk"
  Delete "$SMPROGRAMS\DayLink Driver Test\DayLink Driver Test.lnk"
  Delete "$SMPROGRAMS\DayLink Driver Test\Uninstall Driver Test.lnk"
  RMDir "$SMPROGRAMS\DayLink Driver Test"

  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkDriverTest"

  ; The entire Driver Test folder tree is this build's own
  ; footprint; nothing outside it is touched. /REBOOTOK covers a
  ; still-running exe. The goggles-connection driver package, if
  ; setup installed it, is NOT removed here - it lives in
  ; Windows' driver store, is inert without the goggles, and its
  ; removal is the app's own --driver-remove mode (see
  ; driver\README.md).
  RMDir /r /REBOOTOK "$INSTDIR"
SectionEnd
