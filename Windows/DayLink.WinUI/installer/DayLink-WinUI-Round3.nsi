; DayLink WinUI Round 3 - NSIS installer script
;
; Round installer, adapted from DayLink-WinUI-Round2.nsi: same
; per-user shape, but its OWN install folder
; (%LOCALAPPDATA%\DayLink-WinUI-Round3), its own shortcuts and its
; own Add/Remove Programs entry, so it never touches the shipping
; app or the earlier rounds. The payload is the self-contained
; unpackaged publish FOLDER from the GitHub Actions artifact (no
; single-file; the engine ships inside it as DayLink.Engine.dll).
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
; the DayLink WinUI Round 3 window before reinstalling or
; uninstalling.
;
; Defines (override on the makensis command line):
;   PAYLOAD  - folder containing the win-x64 publish output
;              (default: payload\ beside this script)
;   OUTFILE  - installer path to write
;              (default: DayLink-0.9-Windows.exe beside this script)

Unicode True

!include "MUI2.nsh"

!ifndef PAYLOAD
  !define PAYLOAD "payload"
!endif
!ifndef OUTFILE
  !define OUTFILE "DayLink-0.9-Windows.exe"
!endif

Name "DayLink WinUI Round 3"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\DayLink-WinUI-Round3"
RequestExecutionLevel user
BrandingText "DayOneJourneys"

SetCompressor /SOLID lzma
SetCompressorDictSize 8

VIProductVersion "0.9.0.0"
VIAddVersionKey "ProductName" "DayLink WinUI Round 3"
VIAddVersionKey "CompanyName" "DayOneJourneys"
VIAddVersionKey "FileDescription" "DayLink WinUI Round 3 Setup"
VIAddVersionKey "FileVersion" "0.9.0.0"

; ---------------------------------------------------------------------------
; Pages
; ---------------------------------------------------------------------------

!define MUI_ICON "..\..\assets\DayLink.ico"
!define MUI_UNICON "..\..\assets\DayLink.ico"
!define MUI_ABORTWARNING

!define MUI_WELCOMEPAGE_TITLE "Welcome to DayLink WinUI Round 3 Setup"
!define MUI_WELCOMEPAGE_TEXT "This installs the DayLink WinUI 3 Round 3 build: the wired Fluent window from Round 2, plus the app chooser — tapping App Window now opens the window picker, like the Mac version — and Full Screen selected at every launch. It installs beside DayLink, in its own folder, and never touches the shipping app.$\r$\n$\r$\nClose the DayLink WinUI Round 3 window before reinstalling or uninstalling."

!define MUI_FINISHPAGE_RUN "$INSTDIR\DayLink.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch DayLink WinUI Round 3"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

; ---------------------------------------------------------------------------
; Install
; ---------------------------------------------------------------------------

Section "DayLink WinUI Round 3" SecMain
  SectionIn RO

  SetOutPath "$INSTDIR"
  File /r "${PAYLOAD}\*.*"

  CreateDirectory "$SMPROGRAMS\DayLink WinUI Round 3"
  CreateShortcut "$SMPROGRAMS\DayLink WinUI Round 3\DayLink WinUI Round 3.lnk" "$INSTDIR\DayLink.exe"
  CreateShortcut "$SMPROGRAMS\DayLink WinUI Round 3\Uninstall Round 3.lnk" "$INSTDIR\Uninstall.exe"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound3" "DisplayName" "DayLink WinUI Round 3"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound3" "DisplayVersion" "0.9"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound3" "Publisher" "DayOneJourneys"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound3" "DisplayIcon" "$INSTDIR\DayLink.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound3" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound3" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound3" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound3" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound3" "NoRepair" 1
SectionEnd

Section "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\DayLink WinUI Round 3.lnk" "$INSTDIR\DayLink.exe"
SectionEnd

; ---------------------------------------------------------------------------
; Uninstall
; ---------------------------------------------------------------------------

Section "Uninstall"
  Delete "$DESKTOP\DayLink WinUI Round 3.lnk"
  Delete "$SMPROGRAMS\DayLink WinUI Round 3\DayLink WinUI Round 3.lnk"
  Delete "$SMPROGRAMS\DayLink WinUI Round 3\Uninstall Round 3.lnk"
  RMDir "$SMPROGRAMS\DayLink WinUI Round 3"

  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound3"

  ; The entire Round 3 folder tree is this build's own footprint;
  ; nothing outside it is touched. /REBOOTOK covers a still-running
  ; exe.
  RMDir /r /REBOOTOK "$INSTDIR"
SectionEnd
