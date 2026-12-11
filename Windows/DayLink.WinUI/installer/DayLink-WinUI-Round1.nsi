; DayLink WinUI Round 1 Shell - NSIS installer script
;
; Shell-round installer, adapted from DayLink-WinUI-Spike.nsi: same
; per-user shape, but its OWN install folder
; (%LOCALAPPDATA%\DayLink-WinUI-Round1), its own shortcuts and its own
; Add/Remove Programs entry, so it never touches the shipping app or
; the Round 0 spike. The payload is the self-contained unpackaged
; publish FOLDER from the GitHub Actions artifact (no single-file, no
; engine files).
;
; Deliberately NO taskkill close step: the shell exe is named
; DayLink.exe, and taskkill by image name would also kill the shipping
; app. Close the DayLink WinUI Round 1 window before reinstalling or
; uninstalling.
;
; Defines (override on the makensis command line):
;   PAYLOAD  - folder containing the win-x64 publish output
;              (default: payload\ beside this script)
;   OUTFILE  - installer path to write
;              (default: DayLink-WinUI-Round1.exe beside this script)

Unicode True

!include "MUI2.nsh"

!ifndef PAYLOAD
  !define PAYLOAD "payload"
!endif
!ifndef OUTFILE
  !define OUTFILE "DayLink-WinUI-Round1.exe"
!endif

Name "DayLink WinUI Round 1"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\DayLink-WinUI-Round1"
RequestExecutionLevel user
BrandingText "DayOneJourneys"

SetCompressor /SOLID lzma
SetCompressorDictSize 8

VIProductVersion "0.9.0.0"
VIAddVersionKey "ProductName" "DayLink WinUI Round 1"
VIAddVersionKey "CompanyName" "DayOneJourneys"
VIAddVersionKey "FileDescription" "DayLink WinUI Round 1 Shell Setup"
VIAddVersionKey "FileVersion" "0.9.0.0"

; ---------------------------------------------------------------------------
; Pages
; ---------------------------------------------------------------------------

!define MUI_ICON "..\..\assets\DayLink.ico"
!define MUI_UNICON "..\..\assets\DayLink.ico"
!define MUI_ABORTWARNING

!define MUI_WELCOMEPAGE_TITLE "Welcome to DayLink WinUI Round 1 Setup"
!define MUI_WELCOMEPAGE_TEXT "This installs the DayLink WinUI 3 Round 1 shell: the full Fluent window for visual review. The controls are not wired to the streaming engine yet. It installs beside DayLink, in its own folder, and never touches the shipping app.$\r$\n$\r$\nClose the DayLink WinUI Round 1 window before reinstalling or uninstalling."

!define MUI_FINISHPAGE_RUN "$INSTDIR\DayLink.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch DayLink WinUI Round 1"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

; ---------------------------------------------------------------------------
; Install
; ---------------------------------------------------------------------------

Section "DayLink WinUI Round 1" SecMain
  SectionIn RO

  SetOutPath "$INSTDIR"
  File /r "${PAYLOAD}\*.*"

  CreateDirectory "$SMPROGRAMS\DayLink WinUI Round 1"
  CreateShortcut "$SMPROGRAMS\DayLink WinUI Round 1\DayLink WinUI Round 1.lnk" "$INSTDIR\DayLink.exe"
  CreateShortcut "$SMPROGRAMS\DayLink WinUI Round 1\Uninstall Round 1.lnk" "$INSTDIR\Uninstall.exe"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound1" "DisplayName" "DayLink WinUI Round 1"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound1" "DisplayVersion" "0.9"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound1" "Publisher" "DayOneJourneys"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound1" "DisplayIcon" "$INSTDIR\DayLink.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound1" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound1" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound1" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound1" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound1" "NoRepair" 1
SectionEnd

Section "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\DayLink WinUI Round 1.lnk" "$INSTDIR\DayLink.exe"
SectionEnd

; ---------------------------------------------------------------------------
; Uninstall
; ---------------------------------------------------------------------------

Section "Uninstall"
  Delete "$DESKTOP\DayLink WinUI Round 1.lnk"
  Delete "$SMPROGRAMS\DayLink WinUI Round 1\DayLink WinUI Round 1.lnk"
  Delete "$SMPROGRAMS\DayLink WinUI Round 1\Uninstall Round 1.lnk"
  RMDir "$SMPROGRAMS\DayLink WinUI Round 1"

  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUIRound1"

  ; The entire Round 1 folder tree is this build's own footprint;
  ; nothing outside it is touched. /REBOOTOK covers a still-running
  ; shell exe.
  RMDir /r /REBOOTOK "$INSTDIR"
SectionEnd
