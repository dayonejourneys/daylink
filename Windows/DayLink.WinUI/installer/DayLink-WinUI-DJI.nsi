; DayLink WinUI alternate build (-DJI) - NSIS installer script
;
; The alternate build (Brock's two-build-line decision,
; Dec 14, 2026): the shared WinUI shell and the Goggles 3 path,
; plus the Goggles 2 / Integra Virtual Flight path (compiled in
; with -p:DayLinkDji=true; see DayLink.WinUI.csproj and
; README-DJI.md). Everything user-visible is identical to the
; mainline installer - the install folder
; (%LOCALAPPDATA%\DayLink), the shortcuts and the Add/Remove
; Programs name all read just "DayLink" - and the ONLY
; difference is the artifact's file name, which carries the
; -DJI notation Brock specified for the alternate build line.
; The two builds are alternatives for the same machine slot,
; not side-by-side installs.
;
; Adapted from DayLink-WinUI-Round6.nsi unchanged except the
; header and the default OUTFILE, including the driver-payload
; wiring from driver-payload.nsh: makensis REFUSES to build
; this installer when the payload lacks any of the three
; driver files, so the build can never silently ship without
; its driver package. The driver package is also what the
; Virtual Flight path's one-time setup installs - the VF
; interface rides the same WinUSB binding on MI_04 (see
; README-DJI.md for the driver analysis).
;
; The payload is the win-x64 publish folder from the
; winui-dji workflow artifact, which already carries
; engine\driver\ (the signed DayLinkGoggles.inf + catalog +
; DayLinkDriverCert.cer, built and folded in on the CI runner),
; with the engine tools merged in at packaging time.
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
;              (default: DayLink-0.9-Windows-DJI.exe beside this script)

Unicode True

!include "MUI2.nsh"
!include "driver-payload.nsh"

!ifndef PAYLOAD
  !define PAYLOAD "payload"
!endif
!ifndef OUTFILE
  !define OUTFILE "DayLink-0.9-Windows-DJI.exe"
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

; No welcome page (Brock, Dec 12, 2026): the installer opens straight into
; the install and ends on the finish page with Launch DayLink.

!define MUI_FINISHPAGE_RUN "$INSTDIR\DayLink.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch DayLink"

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
