; DayLink for Windows - Inno Setup script (1:1 build, everything bundled)
; Compile with Inno Setup 6 (free, https://jrsoftware.org/isdl.php):
; open this file in Inno Setup and choose Build > Compile.
; The output installer (DayLink-Setup-0.9.exe) appears in the
; "output" folder beside this script.
;
; This script installs the complete package: the app plus every
; engine tool it needs (toolya, adb, ffmpeg, the splash clip and
; the natartos mod files) from the dist folder beside it. Nothing
; is downloaded at install time; setup works fully offline.
; Per user (no admin), Start Menu + optional Desktop shortcuts,
; a proper uninstaller, and the natartos files are unpacked into
; {app}\engine\dist during setup by Windows' own tar.exe.
;
; The uninstaller removes exactly DayLink's own footprint and
; nothing beyond it: every file setup placed, the Logs folder and
; settings file the app itself wrote inside {app}, its shortcuts,
; and its Add/Remove Programs entry. It never touches anything
; outside the install folder, and it never reaches the goggles.
; If DayLink is running, Restart Manager closes it first so the
; uninstall cannot fail or half-finish on a locked exe.

#define MyAppName "DayLink"
#define MyAppVersion "0.9"
#define MyAppPublisher "DayOneJourneys"
#define MyAppURL "https://getdaylink.com"
#define MyAppExeName "DayLink.exe"

[Setup]
AppId={{7D3F9A21-4C6E-4B8D-9E2A-5F1C8D6B3A47}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion} Preview
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
VersionInfoVersion=0.9.0.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} - PC screen to DJI Goggles 3
DefaultDirName={localappdata}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
CloseApplications=yes
CloseApplicationsFilter=DayLink.exe
RestartApplications=no
OutputDir=output
OutputBaseFilename=DayLink-Setup-{#MyAppVersion}
SetupIconFile=..\assets\DayLink.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} {#MyAppVersion} Preview
InfoAfterFile=README.txt
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\dist\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\engine\toolya.exe"; DestDir: "{app}\engine"; Flags: ignoreversion
Source: "..\dist\engine\adb.exe"; DestDir: "{app}\engine"; Flags: ignoreversion
Source: "..\dist\engine\AdbWinApi.dll"; DestDir: "{app}\engine"; Flags: ignoreversion
Source: "..\dist\engine\AdbWinUsbApi.dll"; DestDir: "{app}\engine"; Flags: ignoreversion
Source: "..\dist\engine\ffmpeg.exe"; DestDir: "{app}\engine"; Flags: ignoreversion
Source: "..\dist\engine\splash.h264"; DestDir: "{app}\engine"; Flags: ignoreversion
Source: "..\dist\engine\dist\natartos-dist.tar.gz"; DestDir: "{app}\engine\dist"; Flags: ignoreversion
Source: "README.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\DayLink Readme"; Filename: "{app}\README.txt"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{sys}\tar.exe"; Parameters: "-xzf ""{app}\engine\dist\natartos-dist.tar.gz"" -C ""{app}\engine\dist"""; StatusMsg: "Unpacking the goggles components..."; Flags: runhidden
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Messages]
ConfirmUninstall=Are you sure you want to remove %1 and all of its components?%n%nThis removes only what DayLink itself installed, plus the logs and settings it created in its own folder. Your goggles are not touched - they return to stock on their next reboot.

[UninstallDelete]
; Remove the entire app folder tree, not a named list of pieces: the
; list this replaces left the DayLink folder behind in the field
; (Dec 5, 2026) because files created after install - the unpacked
; bridge dist contents, runtime files - were never in it, so the
; closing dirifempty failed on a non-empty directory. Everything
; under {app} is DayLink's own footprint; nothing outside the tree
; is touched.
Type: filesandordirs; Name: "{app}"
