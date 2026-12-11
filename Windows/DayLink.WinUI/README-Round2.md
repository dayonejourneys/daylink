# DayLink.WinUI — Round 2: the shell, wired

Round 1's static Fluent shell (Brock's verdict: "perfect", Dec 11,
2026) with the streaming engine wired in. The window is now the
working app: real startup checks, Connect/Stop driving the goggles
pipeline, live stats, a live console — on the same pipeline Round 0
proved: GitHub Actions (windows-latest) restore → Release build →
self-contained unpackaged folder publish (win-x64 and win-arm64) →
NSIS installer → field verdict on Brock's Latitude.

Per `~/workspace/daylink-1.1/windows-parity/FLUENT-EVALUATION.md`:

- **Unpackaged, self-contained, folder publish.** Not MSIX (unsigned
  MSIX will not install; the Certum cert is still pending), not
  single-file (self-extraction is a startup-reliability hazard).
- **Pins:** Microsoft.WindowsAppSDK **2.7.2** (current serviced 2.7
  line, verified on NuGet Dec 11, 2026), Microsoft.Windows.SDK.BuildTools
  10.0.26100.4654, WindowsSdkPackageVersion 10.0.22621.38, .NET 8.

## The engine as a class library

`Windows/DayLink.Engine/` is a new plain-net8.0 library project
holding the five `Engine/*.cs` files and `GaSecret.cs`, copied
**byte-identical** from the WinForms project (SHA-256 verified at
the move; grep re-verified zero UI references after it). The WinUI
app references the library; the WinForms project keeps its own
copies and remains the shipping fallback line — its csproj gained
`DayLink.Engine\**` glob exclusions so the sibling library sources
are never compiled into it twice. Byte-identity is the contract:
any future engine change goes into both copies or the lines
diverge silently.

Consequences of the library move, handled:

- `ToolRunner.EngineDir` and the `SessionLog` header read the
  executing assembly — now the library — so the library carries
  the product version (0.9.0 / "0.9"), its header reads "DayLink
  for Windows 0.9 Preview — session log" exactly like the shipping
  app, and `DayLink.Engine.dll` lands beside the exe where the
  tools resolution expects to run from.
- `GaSecret` stays internal with its committed empty stub (release
  builds fill it from the private secret file, never committed);
  the library grants `InternalsVisibleTo("DayLink")` so the app
  reads it for the analytics ping, exactly as the WinForms app
  reads its own copy.
- There is now ONE session log: the engine's `SessionLog`, created
  in `Program.Main` before `Application.Start` (the armor order is
  unchanged) and handed to the engine. The shell-local
  `DayLink.WinUI/SessionLog.cs` is deleted — its own header comment
  prescribed exactly this swap. `CrashLog` retargets to the engine
  type and now carries the `LogsFolderPath` computation the
  shell-local class used to provide.

## What Round 2 wires

Behavior is a port of the WinForms `MainForm` — the SPEC — with the
rules re-derived from its source (they are listed in full in the
`MainWindow` class comment):

- **Startup checks, live.** The engine's real `SetupCheck` runs at
  launch and on Recheck. The five Expander rows show the results as
  found (toolya / adb / ffmpeg pass-or-fail, the streaming core —
  built in, the WinForms presence test — and the main display
  rate), and the header line is the WinForms Ready line verbatim:
  "Ready — streaming tools installed, streaming core built in", or
  the not-ready line naming the missing tools. The four
  startup-check detail lines go to the session FILE only, as in
  WinForms. The Expander starts **collapsed regardless of results**
  (Brock's standing direction); a failed check surfaces in the
  headline and pill, never by auto-expanding.
- **The pill, with the S2 fix.** The engine's eight states map to
  the Mac's seven `LinkStatus` words, derived from the Mac's own
  `setStatus` call sites: EnablingAdb → "Connecting" (the Mac sets
  .connecting at "Checking whether the goggles are in adb mode"),
  WaitingReplug → "Replug USB", StartingMods → "Connecting" (the
  Mac stays .connecting through the mods phase), Connecting →
  "Starting stream" (the Mac sets .starting when the stream
  launches), Streaming → "Streaming", Rebooting → "Rebooting",
  Failed → "Needs attention", Disconnected → "Disconnected". Dot
  colors are the Mac's scheme (good streaming, gold in-progress,
  bad error, faint idle) — the same scheme the WinForms pill used.
- **Headline (S3/S4).** The engine's `Detail`, verbatim; the style
  swaps on the Mac's own test (`detail.count > 60 ||
  detail.contains(". ")` → body style, else subtitle style). The
  goggles facts line (serial · 1920×1080 · fps · Mbit/s) appears
  under it once the engine knows a serial.
- **Connect / Stop.** Full Screen connects end to end through the
  engine. Stop ends the stream only. Enable rules are RefreshUi's:
  Connect = (Disconnected | Failed) AND (full screen OR a pick);
  Stop = Streaming OR busy. The bridge-warning InfoBar shows
  exactly while the engine's `BridgeWarning` is set. The sleep
  hold (system + display) is held only while Streaming.
- **App Window without a pick (derived, not invented).** In the
  WinForms app, choosing App Window opens the picker; cancelling
  it with no prior pick leaves no pick — the sim hint asks for a
  window ("Choose a window to send, then tap Connect.") and the
  Connect enable rule (a pick must exist) keeps Connect disabled.
  Round 2 reproduces exactly that state: the tile selects app
  mode, the hint shows, Connect stays disabled. The picker itself
  is Round 3. A pick saved from an earlier session is restored
  while its window is open (the WinForms candidate rule) and then
  connects directly. The running-app scan runs on entering app
  mode, as in WinForms; a pick whose window closed is cleared by
  the scan, and the hint's not-running wording is ported verbatim.
- **Frame rate.** The radios set the engine's rate as the WinForms
  app does (read at Connect). **P7 wiring fix:** the group disables
  while Connecting or Streaming (the WinForms app never disables
  it). **P8:** the frame-rate warning line under the Connect row —
  the Mac's `frameRateWarning` verbatim (the 120 fps experiment
  note; the display-ceiling note when the pick outruns the main
  display).
- **Live stats.** The five tiles take the engine's `StreamStats`
  at the engine's own cadence (the bridge's ~2 Hz stats events —
  the same source and rate the WinForms tiles read), formatted as
  WinForms formats them; em dash until the first stats arrive, and
  never reset afterward.
- **Live console.** Engine log lines and window-originated lines
  stream into the ListView with the WinForms invariants: the
  timestamp is captured at event time, the file is written first,
  then the row posts (even a UI crash keeps the log). Rows render
  as Round 1 shaped them — time run faint, body run primary,
  WARNING tag gold, ERROR tag bad red with the 2 px tick. The
  400-line cap drops the oldest rows (the file is never trimmed),
  each line auto-scrolls into view, Clear empties the view only
  (and logs that it did), the header Copy copies the visible lines
  with their time prefixes, Copy diagnostics is the WinForms text
  line for line — including its "Session log: <path>" line, which
  stays by standing decision — and Open log folder opens the real
  Logs folder. The Saved-as footer names the real current log
  file and folder.
- **Carried behaviors.** Settings persistence in the same
  `%LOCALAPPDATA%\DayLink\settings.txt` (fps, appMode, appName,
  analyticsId), **including the P5 divergence: the source mode is
  restored across launches on Windows**. Analytics pings
  (app_launch, stream_start on the transition into Streaming;
  anonymous per-install ID; inert while the GA secret is the empty
  stub — exactly the WinForms handling). The update-check console
  line (Preview builds log "Update check skipped — Preview build."
  and nothing else; the full check rides along for non-Preview).
  Beta expiry: at/after Jan 1, 2027 local the app logs the ended
  line, shows the ended banner, replaces the headline and disables
  Connect; a stream already running finishes (nothing in the expiry
  path stops the engine). Window close runs the engine's
  `ShutdownAsync` — an in-flight Connect is cancelled, tool
  processes are killed (the ToolRunner job object is the force-quit
  backstop), the adb server is stopped — so the window never
  orphans engine processes; the polished cancelable quit flow is
  Round 4.

## Round 1 invariants, kept

Pinned Dark always (`App.xaml` `RequestedTheme="Dark"` — window,
dialogs, everything; no theme setting). Nunito bundled (SIL OFL
1.1, © 2014 The Nunito Project Authors; Regular/SemiBold/Bold in
`Assets\Fonts\` with `OFL.txt`; the publish target fails if the
TTFs are missing). The Chrome frame: standard title bar colored
#202124 through `AppWindow.TitleBar`, `DWMWCP_ROUND` requested,
`ExtendsContentIntoTitleBar` still off (deferral below). The
startup armor and the `BREAK-STARTUP.txt` / `--break-startup`
trigger, unchanged. The layout audit, extended: the banner row is
measured with the other elements, and a closing line records the
engine state, sessionLive, and the live minimum-height floor
(base 908 + the banner row's measured height — an open banner
raises the window's minimum, the WinForms rule, so a banner never
squeezes the console below its 196 floor). 16 px padding at every
size; the checks Expander starts collapsed.

Shell deviation, deliberate: the mutex is named
`DayLink.WinUIRound2.SingleInstance` (not the shipping app's
`DayLink.SingleInstance`) so Round 2 can run beside the shipping
app and the earlier rounds during field tests. The production port
restores the verbatim name at Round 5.

## Build

CI: `.github/workflows/winui-round2.yml` in dayonejourneys/daylink,
branch `winui-round2` — restore, Release publish for both RIDs, a
verify step that fails the run unless the publish folder contains
`DayLink.pri`, `App.xbf`, `MainWindow.xbf` (the Round 0 field
failure, now a CI gate) **and the three Nunito TTFs** (the publish
target guards them too; the workflow checks the artifact itself),
publish folders uploaded as artifacts
(`daylink-winui-round2-win-x64`, `daylink-winui-round2-win-arm64`).

Installer: `installer/DayLink-WinUI-Round2.nsi` — installs per-user
to `%LOCALAPPDATA%\DayLink-WinUI-Round2` (its own folder, Start Menu
group "DayLink WinUI Round 2" and Add/Remove Programs entry; it
never touches the shipping app or the earlier rounds). It
deliberately has no taskkill step: the exe is named `DayLink.exe`,
and killing by image name would also kill the shipping app. Close
the DayLink WinUI Round 2 window before reinstalling or
uninstalling.

## Divergence from the evaluation, on record

- **Frame-rate control (evaluation section 2, P7/P8):** the
  evaluation prescribed the stock `Segmented` control. There is no
  such type in the Windows App SDK: `Segmented` is a Windows
  Community Toolkit control (`CommunityToolkit.WinUI.Controls`,
  separate NuGet package), and `Microsoft.UI.Xaml.Controls` in the
  pinned 2.7.2 does not contain it — CI run 48837195567 failed with
  CS0234 in the generated `MainWindow.g.i.cs`. Rather than add a
  Toolkit dependency for one three-way choice, the app uses three
  stock `RadioButton`s in one group with the same selection
  semantics (single choice, 60 fps selected by default), styled by
  the stock template and theme resources only. If the real
  `Segmented` look is wanted later, it arrives as a deliberate
  dependency decision, not a drive-by. Full record in BUILD-LOG
  (Round 1 fix 2).
- **App.xaml minimalism (evaluation section 5):** the evaluation's
  "no merged dictionaries" minimalism does not survive the field.
  The WinUI controls library's theme resources (the `TextFillColor*`
  and `Card*FillColor*` brushes, the built-in text styles, the stock
  controls' default styles) live in `XamlControlsResources`, and
  without merging it every `{ThemeResource}` lookup of those keys
  fails at window load — the shell's first field run died in
  `MainWindow`'s constructor on exactly that (Dec 11, 2026, log
  `DayLink-2026-12-11-131425.log`), with every reference already in
  the correct `{ThemeResource}` form. `App.xaml` now merges
  `XamlControlsResources` in the standard template shape; the rest
  of the minimalism (declarative resources only, no control
  instances) stands. Full record in BUILD-LOG (Round 1 fix 3).

## Deferred from the evaluation's Round 2 scope, with reasons

- **S17's log trigger (PARITY-CHECKLIST S17):** the Mac logs
  "framebuffer unavailable" where the Windows engine logs a
  decoder=none line; the banner itself (the engine's
  `BridgeWarning`) is wired in this round, but changing the
  engine's trigger means editing `GogglesEngine.cs` — which this
  round moves byte-identical into the library, in both trees, as
  its founding contract. The trigger fix is an engine change and
  belongs to a round that owns one (it must land in both copies at
  once when it comes).
- **Detected-sim chips (P2):** the chips are the picker's
  affordance rendered in the card; with the picker itself in
  Round 3, chips land with it. The scan they would render from
  already runs in this round (it drives the pick's survival and
  the sim hint).
- **The setup card (S8/C9)** stays out of the parity rounds, per
  the evaluation's own sequencing — its own round after Round 5
  if Brock wants it.

## Deferred from earlier rounds, still standing

- **`ExtendsContentIntoTitleBar`** (evaluation section 2's window
  row): the standard title bar is kept — stock frame, stock caption
  buttons, zero overlap machinery. Extending content into the title
  bar adds a drag region plus caption-inset handling against the
  header's pill and About button; it is a one-property change that
  can ride a later round on its own if the look is wanted, and the
  title bar was the highest-risk surface in the whole WinForms line.
  The Chrome-frame round colored the standard bar instead of
  extending into it — the low-risk half of the Chrome look, taken
  first on purpose.
- **Adaptive breakpoints** (stats wrap 3+2 at 640–899 px, tiles
  stack below 640 px): restructuring grid columns needs either
  code-behind layout switching or a wrap layout that gives up the
  even stretch at the design size. At the 560 px minimum everything
  stays visible — the audit flags any clip — and the verdict so far
  is the design-size window. Reflow is its own later item.
- **Title-bar uniform coloring:** the `AppWindow.TitleBar` API
  shades all three caption buttons uniformly, so there is no
  per-button red close hover; Chrome draws its own buttons, and a
  self-drawn frame is the deferred decision behind both this and
  the corner radius (the OS caps a standard window at ~8 px;
  `DWMWCP_ROUND` requests the roundest state on offer and the call
  is logged with its answer).
