; DayLink WinUI Round 2 - NSIS installer script
;
; Round installer, adapted from DayLink-WinUI-Round1.nsi: same
; per-user shape, but its OWN install folder
; (%LOCALAPPDATA%\DayLink-WinUI-Round2), its own shortcuts and its
; own Add/Remove Programs entry, so it never touches the shipping
; app or the earlier rounds. The payload is the self-contained
; unpackaged publish FOLDER from the GitHub Actions artifact (no
; single-file; the engine ships inside it as DayLink.Engine.dll).
;
; Deliberately NO taskkill close step: the exe is named DayLink.exe,
; and taskkill by image name would also kill the shipping app. Close
; the DayLink WinUI Round 2 window before reinstalling or
; uninstalling.
;
; Defines (override on the makensis command line):
;   PAYLOAD  - folder containing the win-x64 publish output
;              (default: payload\ beside this script)
;   OUTFILE  - installer path to write
;              (default: DayLink-WinUI-Round2.exe beside this script)

Unicode True

!include "MUI2.nsh"

!ifndef PAYLOAD
  !define PAYLOAD "payload"
!endif
!ifndef OUTFILE
  !define OUTFILE "DayLink-WinUI-Round2.exe"
!endif

Name "DayLink WinUI Round 2"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\DayLink-WinUI-Round2"
RequestExecutionLevel user
BrandingText "DayOneJourneys"

SetCompressor /SOLID lzma
SetCompressorDictSize 8

VIProductVersion "0.9.0.0"
VIAddVersionKey "ProductName" "DayLink WinUI Round 2"
VIAddVersionKey "CompanyName" "DayOneJourneys"
VIAddVersionKey "FileDescription" "DayLink WinUI Round 2 Setup"
VIAddVersionKey "FileVersion" "0.9.0.0"

; ---------------------------------------------------------------------------
; Pages
; ---------------------------------------------------------------------------

!define MUI_ICON "..\..\assets\DayLink.ico"
!define MUI_UNICON "..\..\assets\DayLink.ico"
!define MUI_ABORTWARNING

!define MUI_WELCOMEPAGE_TITLE "Welcome to DayLink WinUI Round 2 Setup"
!define MUI_WELCOMEPAGE_TEXT "This installs the DayLink WinUI 3 Round 2 build: the Fluent window from Round 1, now wired to the real streaming engine — startup checks, Connect, live stats and the live session log all work. It installs beside DayLink, in its own folder, and never touches the shipping app.$\r$\n$\r$\nClose the DayLink WinUI Round 2 window before reinstalling or uninstalling."

!define MUI_FINISHPAGE_RUN "$INSTDIR\DayLink.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch DayLink WinUI Round 2"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

; ---------------------------------------------------------------------------
; Install
; ---------------------------------------------------------------------------

Section "DayLink WinUI Round 2" SecMain
  SectionIn RO

  SetOutPath "$INSTDIR"
  File /r "${PAYLOAD}\*.*"

  CreateDirectory "$SMPROGRAMS\DayLink WinUI Round 2"
  CreateShortcut "$SMPROGRAMS\DayLink WinUI Round 2\DayLink WinUI Round 2.lnk" "$INSTDIR\DayLink.exe"
  CreateShortcut "$SMPROGRAMS\DayLink WinUI Round 2\Uninstall Round 2.lnk" "$INSTDIR\Uninstall.exe"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound2" "DisplayName" "DayLink WinUI Round 2"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound2" "DisplayVersion" "0.9"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound2" "Publisher" "DayOneJourneys"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound2" "DisplayIcon" "$INSTDIR\DayLink.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound2" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound2" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound2" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound2" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound2" "NoRepair" 1
SectionEnd

Section "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\DayLink WinUI Round 2.lnk" "$INSTDIR\DayLink.exe"
SectionEnd

; ---------------------------------------------------------------------------
; Uninstall
; ---------------------------------------------------------------------------

Section "Uninstall"
  Delete "$DESKTOP\DayLink WinUI Round 2.lnk"
  Delete "$SMPROGRAMS\DayLink WinUI Round 2\DayLink WinUI Round 2.lnk"
  Delete "$SMPROGRAMS\DayLink WinUI Round 2\Uninstall Round 2.lnk"
  RMDir "$SMPROGRAMS\DayLink WinUI Round 2"

  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound2"

  ; The entire Round 2 folder tree is this build's own footprint;
  ; nothing outside it is touched. /REBOOTOK covers a still-running
  ; exe.
  RMDir /r /REBOOTOK "$INSTDIR"
SectionEnd
