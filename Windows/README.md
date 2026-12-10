# DayLink for Windows — build spec

Goal: the same app as DayLink for Mac, on Windows 10/11 x64. Same promise:
one tap Connect, stream the desktop or one app window (for example
Uncrashed) to DJI Goggles 3 over a USB data cable at 1080p, about 100 fps.

## What carries over unchanged

- Goggles side: identical. toolya (Windows build) enables adb, natartos
  installs the same mods, the Eyepiece bridge listens on the goggles.
  Nothing about the goggles steps changes: never write to /system, mods
  live on /vendor and /data, reboot returns the goggles to stock.
- The Connect flow: find the goggles serial in adb (e3t_zv902), enable adb
  with toolya if absent (with the unplug/replug prompt), start natartos if
  the loader is not running, then start the stream. Stop kills only the
  sender. Disconnect & Reboot sends adb reboot while adb is still up.
- Branding and layout: same screens as the Mac app — header with the
  DayOneJourneys logo, status card, Full Screen / App Window source cards,
  Connect / Stop / Disconnect & Reboot, four stat tiles, session log.
  Navy #00345C, accent blue #2C5FA3, logo icon.

## What is different on Windows

- Capture and encode: ffmpeg instead of ScreenCaptureKit/VideoToolbox.
  Desktop or window capture (gdigrab/ddagrab), hardware H.264 encode —
  NVENC (NVIDIA), AMF (AMD), QuickSync (Intel), libx264 software fallback.
  Target: 1920x1080, 100 fps, 40 Mbit/s, newest frame only.
- Sender plumbing: ffmpeg output feeds the Eyepiece bridge over the same
  adb forward (tcp:42420) the Mac eyepiece.py runner manages today. The
  Windows runner replaces that Python script; the bridge protocol on the
  goggles side is unchanged.
- App shell: C# on .NET 8, published as a single Windows x64 .exe, no
  installer needed for a first version. It drives toolya.exe, adb.exe, and
  ffmpeg.exe as bundled or located tools, the same way the Mac app drives
  its engine folder.

## Installer package

`installer\` holds the professional packaging: `DayLink-Setup.iss`
(Inno Setup 6) compiles to a single `DayLink-Setup-1.0.0.exe` with a
setup wizard, the user README shown at the end, shortcuts, a proper
uninstaller, and a post-install step that runs `engine-setup.ps1` to
fetch the engine tools. `build-installer.bat` builds it.
`engine-setup.ps1` is shared by the Inno package and the script
installer (install.bat / install.ps1). A combined Windows + Mac
package (with the Mac installer and full Mac source) was placed on
Brock's Desktop as `DayLink-Installer-Package` on Nov 29 2026.

Efficiency pass (Nov 29 2026): the bridge client was rewritten around
a head-offset byte queue and pooled single-write frames (the first
draft copied bytes one by one and memmoved the buffer for every
access unit); stats samples are capped per reporting window, the pts
table is pruned by age, and ffmpeg stderr is forwarded line by line
instead of accumulating until exit. The pipeline stays newest frame
only, TCP NoDelay, hardware zero-latency encoder presets, GOP of two
seconds, bufsize a quarter of the bitrate, packet flushing on.

## Installing (on a Windows PC)

1. Build first if DayLink.exe does not exist yet: install the .NET 8 SDK
   and double-click `build.bat` (produces `dist\DayLink.exe`).
2. Double-click `install.bat`. It runs `install.ps1`, which installs
   DayLink into `%LOCALAPPDATA%\DayLink` (no admin needed), downloads the
   engine tools into the `engine` folder beside the app (adb from
   Google's platform-tools, ffmpeg essentials, the Windows toolya build
   from grom-labs/toolya releases), downloads and extracts the natartos
   mod files into `engine\dist`, and creates Desktop and Start Menu
   shortcuts. Anything already present is skipped, so re-running is safe.
3. The installer offers the one-time goggles setup at the end (toolya adb
   + natartos install, same as the Mac install.sh). It can be skipped and
   run later by re-running the installer.
4. First launch may show SmartScreen ("Windows protected your PC"):
   choose "More info", then "Run anyway". One time only.

## What testing needs

- A Windows 10/11 x64 PC with the Goggles 3 on a USB data cable.
- The GPU in that PC decides which encoder path gets tested first.
- There is no way to verify the stream from the Mac or from this workspace:
  the first real test happens on the Windows machine itself.

## Status

Skeleton built Nov 29 2026, at Brock's word ("skeleton now, test later").
Full WinForms app mirroring the Mac interface, the complete Connect /
Stop / Disconnect & Reboot engine, a faithful C# port of the eyepiece.py
bridge protocol, and the ffmpeg sender with NVENC / AMF / QuickSync /
libx264 auto-pick. NOT compiled and NOT tested yet: there is no Windows
machine or .NET SDK in the current setup. First steps on a Windows PC:
install the .NET 8 SDK, run build.bat, place toolya.exe, adb.exe (with
its two DLLs), and ffmpeg.exe in dist\engine\, connect the goggles, run.

Parity update Nov 29 2026: the Mac app's three easy wins were ported the
same day — the "Your goggles" card with firmware detection and a
tested/not-tested verdict plus the setup guide lines, the 60/100/120 fps
selector with bitrate matched automatically (40 Mbit/s at 100 fps,
software encoder half), and sim auto-detection (running apps scanned on
demand; known sims become one-tap chips that fill in the window title;
the session log is capped at 400 lines like the Mac). Default app window
is now Uncrashed. Still NOT compiled and NOT tested.

Bug round parity Nov 30 2026: the Mac bug fixes were ported the same
day — a "Before you connect" checklist card (engine tools present via
ToolRunner.Present, goggles visible to adb, main display rate; Windows
has no screen-capture permission, so one row fewer), and display
refresh-rate awareness via EnumDisplaySettings (the picker starts at a
rate the display can feed, a warning shows when the pick exceeds the
display, and 120 fps is labeled as beyond the goggles' 100 Hz panel).
Gatekeeper/SmartScreen signing deferred on both platforms at Brock's
word. Still NOT compiled and NOT tested.

Session log to file Nov 30 2026 (Brock's feature request, both
platforms): every log line is also written to a per-session file —
%LOCALAPPDATA%\DayLink\Logs here, ~/Library/Logs/DayLink on the Mac —
timestamped, AutoFlush so a crash loses nothing, with a context header
(app, OS, runtime) and the folder pruned to the newest 20 sessions.
The log card shows where the file lives and has an Open log folder
button. Engine/SessionLog.cs on this side, SessionLogFile in the Mac
app's Swift. Still NOT compiled and NOT tested.

Five small features Nov 30 2026 (Brock picked all five from a
suggestion list; built on the Mac and ported here the same day):
settings remembered between launches (settings.txt beside the logs;
a saved frame rate outranks the display-rate default), display and
system sleep held off while streaming (SetThreadExecutionState,
released on any non-streaming state), a Copy diagnostics button beside
Open log folder, the version in the footer, and a spoken-up hint when
App Window mode names a sim that is not running. Still NOT compiled
and NOT tested.

Update check Nov 30 2026 (Brock picked it from the research adopt
list; built on the Mac and ported here the same day): one quiet check
per launch against https://daylink.brockbrown.org/version.json
({"version", "url"}). A newer version shows one link line under the
header ("DayLink X is available — get the update", opens the note's
url, default the buy page); up to date or unreachable is one line in
the session log and nothing on screen. Dotted numeric version compare
in both apps; the diagnostics summary carries the result. Still NOT
compiled and NOT tested.

Audit fixes Nov 30 2026 (from a ChatGPT readiness audit of the Mac
app, verified claim by claim and ported where they apply): the update
destination is now allowlisted in CheckForUpdateAsync (https only;
daylink.brockbrown.org or payhip.com), ConnectAsync refuses to start
when toolya, adb or ffmpeg is missing instead of failing later, and
DisconnectAndRebootAsync reports success only when the goggles
actually leave adb (same verified-reboot change as the Mac). Checked
and already correct here, so unchanged: the frame-rate picker can
only hold 60/100/120 (the sub-100 Hz default picks 60), the reboot
button stays enabled after Stop (no Mac-style state trap), and
OnFormClosing already stops the stream on quit. Still NOT compiled
and NOT tested.

About dialog Nov 30 2026 (Brock's ask, following the licensing
write-up he brought from ChatGPT): AboutForm.cs mirrors the Mac
app's new About sheet — opened from a small About button at the top
right of the header, beside the status pill. It carries the product
line, the tagline, and the Open Source Acknowledgments (toolya with
its required attribution line "toolya — https://toolya.dev" as the
link text, natartos, and suhocki's DJI Goggles 3 PC Display), plus
the line that DayLink is independent and not affiliated with or
endorsed by DJI. Still NOT compiled and NOT tested.

Known test-phase items:
- gdigrab window-title matching for the sims; evaluate ddagrab GPU capture.
- First-time natartos install path on Windows (toolya natartos install
  with the dist files) — the engine currently detects "not installed"
  and says so instead of failing silently.
- Verify the 2 ms quiet-pipe AU flush behaves at 100 fps under load.
