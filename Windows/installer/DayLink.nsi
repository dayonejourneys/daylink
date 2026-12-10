; DayLink for Windows - NSIS installer script (fallback build)
;
; Mirrors installer\DayLink-Setup.iss (the Inno Setup script of record):
; same install layout, same per-user scope, same uninstall scope.
; This script exists because Inno Setup's compiler could not be run in the
; Linux build VM (no working 32-bit Wine stack for Inno 6, and Inno 7's
; installer also requires it), so the production wizard was compiled with
; NSIS (makensis) instead. The installed product is identical.
;
; Everything installs per-user into %LOCALAPPDATA%\DayLink. Nothing is
; downloaded at install time: the app, the .NET runtime (self-contained),
; and every engine tool (toolya, adb, ffmpeg, splash video, and the
; goggles bridge dist) are all inside this one file.
;
; Uninstall scope (Brock, Dec 4 2026): the uninstaller removes ONLY what
; DayLink itself installed or wrote inside its own folder - setup's
; files, the Logs folder and settings file DayLink creates there, its
; shortcuts, and its own Add/Remove Programs entry. Nothing outside the
; DayLink folder is touched, and the goggles are never contacted.

Unicode True

!include "MUI2.nsh"
!include "x64.nsh"
!include "LogicLib.nsh"
!include "StrFunc.nsh"
${StrStr}

Name "DayLink"
OutFile "output\DayLink-0.9-Windows.exe"
InstallDir "$LOCALAPPDATA\DayLink"
RequestExecutionLevel user
BrandingText "DayOneJourneys"

SetCompressor /SOLID lzma
SetCompressorDictSize 8

VIProductVersion "0.9.0.0"
VIAddVersionKey "ProductName" "DayLink"
VIAddVersionKey "CompanyName" "DayOneJourneys"
VIAddVersionKey "FileDescription" "DayLink Setup"
VIAddVersionKey "FileVersion" "0.9.0.0"

; ---------------------------------------------------------------------------
; Pages
; ---------------------------------------------------------------------------

!define MUI_ICON "..\assets\DayLink.ico"
!define MUI_UNICON "..\assets\DayLink.ico"
!define MUI_ABORTWARNING

!define MUI_WELCOMEPAGE_TITLE "Welcome to DayLink Setup"
!define MUI_WELCOMEPAGE_TEXT "DayLink streams your PC screen or a game window to your DJI Goggles 3 over USB.$\r$\n$\r$\nEverything DayLink needs is included in this installer. Nothing is downloaded during setup.$\r$\n$\r$\nThis is the 0.9 Preview edition."

!define MUI_FINISHPAGE_RUN "$INSTDIR\DayLink.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch DayLink"
!define MUI_FINISHPAGE_SHOWREADME "$INSTDIR\README.txt"
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Show the README"

!define MUI_UNWELCOMEPAGE_TITLE "Remove DayLink"
!define MUI_UNWELCOMEPAGE_TEXT "This removes DayLink and everything it installed: the app, its engine files, its shortcuts, and the logs and settings inside the DayLink folder. Nothing outside the DayLink folder is touched.$\r$\n$\r$\nYour goggles are not changed by uninstalling. Anything DayLink placed on them is temporary and clears on their next reboot."

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_WELCOME
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

; ---------------------------------------------------------------------------
; Helpers
; ---------------------------------------------------------------------------

; Close a running DayLink gracefully first (taskkill without /F sends the
; app a close request, the equivalent of clicking its X, so it can stop
; its stream cleanly). Only if it is still running afterwards do we force
; it - the install/uninstall must never fail on a locked exe.
Function CloseDayLink
  ${DisableX64FSRedirection}
  nsExec::ExecToLog '"$WINDIR\System32\taskkill.exe" /IM DayLink.exe /T'
  Pop $0
  Sleep 1200
  nsExec::ExecToStack '"$WINDIR\System32\tasklist.exe" /FI "IMAGENAME eq DayLink.exe" /NH'
  Pop $0
  Pop $1
  ${StrStr} $2 $1 "DayLink.exe"
  ${If} $2 != ""
    nsExec::ExecToLog '"$WINDIR\System32\taskkill.exe" /IM DayLink.exe /T /F'
    Pop $0
    Sleep 800
  ${EndIf}
  ${EnableX64FSRedirection}
FunctionEnd

; Stop the adb server a previous install left running. adb forks a daemon
; that keeps adb.exe, AdbWinApi.dll and AdbWinUsbApi.dll locked for as
; long as it lives, so an upgrade over an existing install fails with
; "Error opening file for writing" on exactly those files. Ask the
; previous install's own adb to shut its server down, then taskkill any
; adb.exe still holding the DLLs (graceful first, force only if it
; survives). Best-effort throughout: a failure here must never abort the
; install, so every result is popped and ignored.
Function StopEngineAdb
  ${DisableX64FSRedirection}
  IfFileExists "$INSTDIR\engine\adb.exe" 0 +3
    nsExec::Exec '"$INSTDIR\engine\adb.exe" kill-server'
    Pop $0
    Sleep 600
  nsExec::ExecToLog '"$WINDIR\System32\taskkill.exe" /IM adb.exe /T'
  Pop $0
  Sleep 800
  nsExec::ExecToStack '"$WINDIR\System32\tasklist.exe" /FI "IMAGENAME eq adb.exe" /NH'
  Pop $0
  Pop $1
  ${StrStr} $2 $1 "adb.exe"
  ${If} $2 != ""
    nsExec::ExecToLog '"$WINDIR\System32\taskkill.exe" /IM adb.exe /T /F'
    Pop $0
    Sleep 800
  ${EndIf}
  ${EnableX64FSRedirection}
FunctionEnd

; Uninstaller variant: StrFunc macros cannot be Called from uninstall
; functions, so this one skips the still-running check - graceful close,
; a longer wait, then a force close (a no-op if DayLink is not running).
Function un.CloseDayLink
  ${DisableX64FSRedirection}
  nsExec::Exec '"$WINDIR\System32\taskkill.exe" /IM DayLink.exe /T'
  Pop $0
  Sleep 2500
  nsExec::Exec '"$WINDIR\System32\taskkill.exe" /IM DayLink.exe /T /F'
  Pop $0
  Sleep 800
  ${EnableX64FSRedirection}
FunctionEnd

; Uninstaller variant of StopEngineAdb: ask the install's own adb to shut
; its server down, then taskkill any adb.exe still alive (graceful, a
; wait, then force). The adb daemon is a separate process that outlives
; the app and holds the engine files locked, which would otherwise
; defeat the folder removal at the end of the uninstall section.
Function un.StopEngineAdb
  ${DisableX64FSRedirection}
  IfFileExists "$INSTDIR\engine\adb.exe" 0 +3
    nsExec::Exec '"$INSTDIR\engine\adb.exe" kill-server'
    Pop $0
    Sleep 600
  nsExec::Exec '"$WINDIR\System32\taskkill.exe" /IM adb.exe /T'
  Pop $0
  Sleep 800
  nsExec::Exec '"$WINDIR\System32\taskkill.exe" /IM adb.exe /T /F'
  Pop $0
  Sleep 800
  ${EnableX64FSRedirection}
FunctionEnd

; ---------------------------------------------------------------------------
; Install sections
; ---------------------------------------------------------------------------

Section "DayLink" SecMain
  SectionIn RO

  ; Pre-install close step, before any file is written: close a running
  ; DayLink first (so it cannot relaunch adb mid-install), then stop the
  ; previous install's adb server so it releases its lock on the engine
  ; files this section is about to overwrite.
  Call CloseDayLink
  Call StopEngineAdb

  SetOutPath "$INSTDIR"
  File "..\dist\DayLink.exe"
  File "..\installer\README.txt"
  File "..\installer\THIRD-PARTY-NOTICES.txt"

  SetOutPath "$INSTDIR\engine"
  File "..\dist\engine\toolya.exe"
  File "..\dist\engine\adb.exe"
  File "..\dist\engine\AdbWinApi.dll"
  File "..\dist\engine\AdbWinUsbApi.dll"
  File "..\dist\engine\ffmpeg.exe"
  File "..\dist\engine\splash.h264"

  SetOutPath "$INSTDIR\engine\dist"
  File "..\dist\engine\dist\natartos-dist.tar.gz"

  ; Unpack the goggles bridge dist with the tar.exe built into Windows,
  ; the same step the Inno script runs. The files land in engine\dist,
  ; beside the app's engine, where the app expects them.
  ${DisableX64FSRedirection}
  DetailPrint "Unpacking the goggles bridge files..."
  nsExec::ExecToLog '"$WINDIR\System32\tar.exe" -xzf "$INSTDIR\engine\dist\natartos-dist.tar.gz" -C "$INSTDIR\engine\dist"'
  Pop $0
  ${EnableX64FSRedirection}

  ; Start Menu shortcuts
  CreateDirectory "$SMPROGRAMS\DayLink"
  CreateShortcut "$SMPROGRAMS\DayLink\DayLink.lnk" "$INSTDIR\DayLink.exe"
  CreateShortcut "$SMPROGRAMS\DayLink\Read Me.lnk" "$INSTDIR\README.txt"
  CreateShortcut "$SMPROGRAMS\DayLink\Uninstall DayLink.lnk" "$INSTDIR\Uninstall.exe"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; Add/Remove Programs entry (per-user, like the Inno build)
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "DisplayName" "DayLink 0.9 Preview"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "DisplayVersion" "0.9"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "Publisher" "DayOneJourneys"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "DisplayIcon" "$INSTDIR\DayLink.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "NoRepair" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink" "EstimatedSize" 368640
SectionEnd

Section "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\DayLink.lnk" "$INSTDIR\DayLink.exe"
SectionEnd

LangString DESC_SecMain ${LANG_ENGLISH} "The DayLink app and everything it needs. Nothing is downloaded."
LangString DESC_SecDesktop ${LANG_ENGLISH} "Add a DayLink shortcut to the desktop."
!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} $(DESC_SecMain)
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} $(DESC_SecDesktop)
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; ---------------------------------------------------------------------------
; Uninstaller
; ---------------------------------------------------------------------------

Section "Uninstall"
  ; If DayLink is running, close it gracefully first so no file is locked.
  Call un.CloseDayLink
  ; Stop the adb server too: it is a separate process and keeps the
  ; engine files locked after the app itself has closed.
  Call un.StopEngineAdb

  ; Shortcuts setup created
  Delete "$DESKTOP\DayLink.lnk"
  Delete "$SMPROGRAMS\DayLink\DayLink.lnk"
  Delete "$SMPROGRAMS\DayLink\Read Me.lnk"
  Delete "$SMPROGRAMS\DayLink\Uninstall DayLink.lnk"
  RMDir "$SMPROGRAMS\DayLink"

  ; DayLink's own Add/Remove Programs entry
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DayLink"

  ; Finally, remove the ENTIRE install folder tree. The piecemeal list
  ; this replaces (the engine tree, Logs, and named files) left the
  ; DayLink folder behind in the field (Dec 5, 2026): files created
  ; after install - the unpacked bridge dist contents, runtime files -
  ; were never in the list, so the closing RMDir failed on a non-empty
  ; directory. Everything under $INSTDIR is DayLink's own footprint
  ; (Brock's scope rule); nothing outside the tree is touched.
  ; /REBOOTOK is the backstop for anything still locked: it is deleted
  ; on the next reboot instead of being left behind.
  RMDir /r /REBOOTOK "$INSTDIR"
SectionEnd
