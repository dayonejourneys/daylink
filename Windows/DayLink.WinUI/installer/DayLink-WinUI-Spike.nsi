; DayLink WinUI Round 0 Spike - NSIS installer script
;
; Spike-only installer, adapted minimally from installer\DayLink.nsi:
; same per-user shape, but its OWN install folder
; (%LOCALAPPDATA%\DayLink-WinUI-Spike), its own shortcuts and its own
; Add/Remove Programs entry, so it never touches the shipping app.
; The payload is the self-contained unpackaged publish FOLDER from the
; GitHub Actions artifact (no single-file, no engine files).
;
; Deliberately NO taskkill close step: the spike exe is named
; DayLink.exe, and taskkill by image name would also kill the shipping
; app. Close the spike window before reinstalling or uninstalling.
;
; Defines (override on the makensis command line):
;   PAYLOAD  - folder containing the win-x64 publish output
;              (default: payload\ beside this script)
;   OUTFILE  - installer path to write
;              (default: DayLink-WinUI-Spike.exe beside this script)

Unicode True

!include "MUI2.nsh"

!ifndef PAYLOAD
  !define PAYLOAD "payload"
!endif
!ifndef OUTFILE
  !define OUTFILE "DayLink-WinUI-Spike.exe"
!endif

Name "DayLink WinUI Spike"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\DayLink-WinUI-Spike"
RequestExecutionLevel user
BrandingText "DayOneJourneys"

SetCompressor /SOLID lzma
SetCompressorDictSize 8

VIProductVersion "0.9.0.0"
VIAddVersionKey "ProductName" "DayLink WinUI Spike"
VIAddVersionKey "CompanyName" "DayOneJourneys"
VIAddVersionKey "FileDescription" "DayLink WinUI Round 0 Spike Setup"
VIAddVersionKey "FileVersion" "0.9.0.0"

; ---------------------------------------------------------------------------
; Pages
; ---------------------------------------------------------------------------

!define MUI_ICON "..\..\assets\DayLink.ico"
!define MUI_UNICON "..\..\assets\DayLink.ico"
!define MUI_ABORTWARNING

!define MUI_WELCOMEPAGE_TITLE "Welcome to DayLink WinUI Spike Setup"
!define MUI_WELCOMEPAGE_TEXT "This installs the DayLink WinUI 3 Round 0 pipeline spike: a minimal Fluent window that proves the build pipeline. It installs beside DayLink, in its own folder, and never touches the shipping app.$\r$\n$\r$\nClose the spike window before reinstalling or uninstalling."

!define MUI_FINISHPAGE_RUN "$INSTDIR\DayLink.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch DayLink WinUI Spike"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

; ---------------------------------------------------------------------------
; Install
; ---------------------------------------------------------------------------

Section "DayLink WinUI Spike" SecMain
  SectionIn RO

  SetOutPath "$INSTDIR"
  File /r "${PAYLOAD}\*.*"

  CreateDirectory "$SMPROGRAMS\DayLink WinUI Spike"
  CreateShortcut "$SMPROGRAMS\DayLink WinUI Spike\DayLink WinUI Spike.lnk" "$INSTDIR\DayLink.exe"
  CreateShortcut "$SMPROGRAMS\DayLink WinUI Spike\Uninstall Spike.lnk" "$INSTDIR\Uninstall.exe"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUISpike" "DisplayName" "DayLink WinUI Spike (Round 0)"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUISpike" "DisplayVersion" "0.9"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUISpike" "Publisher" "DayOneJourneys"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUISpike" "DisplayIcon" "$INSTDIR\DayLink.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUISpike" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUISpike" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUISpike" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUISpike" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUISpike" "NoRepair" 1
SectionEnd

Section "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\DayLink WinUI Spike.lnk" "$INSTDIR\DayLink.exe"
SectionEnd

; ---------------------------------------------------------------------------
; Uninstall
; ---------------------------------------------------------------------------

Section "Uninstall"
  Delete "$DESKTOP\DayLink WinUI Spike.lnk"
  Delete "$SMPROGRAMS\DayLink WinUI Spike\DayLink WinUI Spike.lnk"
  Delete "$SMPROGRAMS\DayLink WinUI Spike\Uninstall Spike.lnk"
  RMDir "$SMPROGRAMS\DayLink WinUI Spike"

  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLinkWinUISpike"

  ; The entire spike folder tree is the spike's own footprint; nothing
  ; outside it is touched. /REBOOTOK covers a still-running spike exe.
  RMDir /r /REBOOTOK "$INSTDIR"
SectionEnd
