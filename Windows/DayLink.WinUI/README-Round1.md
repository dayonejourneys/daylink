# DayLink.WinUI — Round 1 static shell

The full DayLink window in WinUI 3 / Fluent, built on the pipeline
Round 0 proved: GitHub Actions (windows-latest) restore → Release
build → self-contained unpackaged folder publish (win-x64 and
win-arm64) → NSIS installer → screenshot verdict on Brock's Latitude.

Per `~/workspace/daylink-1.1/windows-parity/FLUENT-EVALUATION.md`:

- **Unpackaged, self-contained, folder publish.** Not MSIX (unsigned
  MSIX will not install; the Certum cert is still pending), not
  single-file (self-extraction is a startup-reliability hazard).
- **Pins:** Microsoft.WindowsAppSDK **2.7.2** (current serviced 2.7
  line, verified on NuGet Dec 11, 2026), Microsoft.Windows.SDK.BuildTools
  10.0.26100.4654, WindowsSdkPackageVersion 10.0.22621.38, .NET 8.

## What Round 1 is

The static shell: Mica window, stock caption buttons, header (logo,
wordmark, PREVIEW badge, subtitle, status pill, About button), the
status card with the checklist as an `Expander` (five startup check
rows, all passing, under the one-line Ready summary), the source card
("What to send" — Full Screen / App Window tiles as card-templated
`RadioButton`s, flat brand-blue Connect, the frame-rate choice as
three stock `RadioButton`s), the five stat tiles, the console card (a
`ListView` in the #0B1526 well showing the standard startup lines as
sample items), and the footer line. Layout order is the shipped
order; the root `Grid` carries `Padding="16"` at every window size
and the console row is the only flexing row. Default size ~880×760,
minimum 560×640 (enforced by a resize clamp — WinUI has no
minimum-size property).

**Controls are inert** except window behaviors: resize, the Expander,
tile selection, frame-rate selection. No engine, no settings writes.
Wiring is Round 2; the picker and About dialogs are Round 3.

**Theme (Brock, Dec 11, 2026): pin Dark always.** `App.xaml` sets
`RequestedTheme="Dark"` — the window, the stock frame, and (from
Round 3) the dialogs render dark regardless of the Windows theme.
There is no theme setting.

**Brand inside Fluent:** the system accent is never overridden.
Named app-scoped brushes in `App.xaml` (gold #E8A33D, navy #00345C,
action blue #2C5FA3, status green/red, console well #0B1526) are
applied explicitly to named controls; cards are stock Fluent card
brushes over Mica; corners are Fluent tokens (4/8), not the Mac
radii. No code-drawn surfaces anywhere — the dropped WinForms
flourishes (glow halo, whisper, sheen, lit edge, Connect gradient)
stay dropped.

## Startup armor (Program.cs) — carried from Round 0, unchanged in behavior

Hand-written `Main` (`DISABLE_XAML_GENERATED_MAIN`), in order:
single-instance Mutex → SessionLog created and CrashLog registered
**before** `Application.Start` → AppDomain + UnobservedTaskException
handlers → `Application.Start`. `Application.UnhandledException`
(subscribed in the App constructor) logs synchronously and lets the
process die during startup. If `OnLaunched` fails, a code-built
fallback window (no XAML) names the log folder. Session logs land in
`%LOCALAPPDATA%\DayLink\Logs\`, exactly like the shipping app.

Shell deviation, deliberate: the mutex is named
`DayLink.WinUIRound1.SingleInstance` (not the shipping app's
`DayLink.SingleInstance`) so the shell can run beside the shipping
app and the Round 0 spike during field tests. The production port
restores the verbatim name at Round 5.

## Layout audit

On load and on resize-settle (450 ms after the last size change),
`MainWindow` writes a layout audit to the session log: window size in
pixels, root size in DIP, the rasterization scale, the four padding
measurements against the 16 px invariant, per-element bounds for the
header, cards, stats row, console, footer, Connect button and tiles,
and a clipped/overflow verdict. It exists because Dec 5's field
failure was "exists in code, never painted" — the audit is how a
field run proves the layout instead of asserting it.

## Failure trigger (the gate test)

The armor gate re-runs on this shell. Arm it either way, then launch:

- pass `--break-startup` on the command line, or
- create an empty file named `BREAK-STARTUP.txt` beside `DayLink.exe`
  (in the install folder, `%LOCALAPPDATA%\DayLink-WinUI-Round1`), and
  delete it when done.

When armed, startup logs a WARNING that the trigger is armed, then
`App.OnLaunched` deliberately runs a `XamlReader.Load` of markup
naming a nonexistent type — a real `XamlParseException`, the same
exception family as a startup XAML parse failure. Expected result:
the session log gains a `FATAL: startup failure in App.OnLaunched`
line with the exception, and the fallback window appears naming the
log folder. No silent death.

## Build

CI: `.github/workflows/winui-round1.yml` in dayonejourneys/daylink,
branch `winui-round1` — restore, Release publish for both RIDs, a
verify step that fails the run unless the publish folder contains
`DayLink.pri`, `App.xbf` and `MainWindow.xbf` (the Round 0 field
failure, now a CI gate), publish folders uploaded as artifacts
(`daylink-winui-round1-win-x64`, `daylink-winui-round1-win-arm64`).

Installer: `installer/DayLink-WinUI-Round1.nsi` — installs per-user
to `%LOCALAPPDATA%\DayLink-WinUI-Round1` (its own folder, Start Menu
group and Add/Remove Programs entry; it never touches the shipping
app or the Round 0 spike). It deliberately has no taskkill step: the
shell exe is named `DayLink.exe`, and killing by image name would
also kill the shipping app. Close the Round 1 window before
reinstalling or uninstalling.

## Divergence from the evaluation, on record

- **Frame-rate control (evaluation section 2, P7/P8):** the
  evaluation prescribed the stock `Segmented` control. There is no
  such type in the Windows App SDK: `Segmented` is a Windows
  Community Toolkit control (`CommunityToolkit.WinUI.Controls`,
  separate NuGet package), and `Microsoft.UI.Xaml.Controls` in the
  pinned 2.7.2 does not contain it — CI run 48837195567 failed with
  CS0234 in the generated `MainWindow.g.i.cs`. Rather than add a
  Toolkit dependency for one three-way choice, the shell uses three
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

## Deferred from the evaluation's Round 1 scope, with reasons

- **`ExtendsContentIntoTitleBar`** (evaluation section 2's window
  row): Round 1 keeps the spike-proven standard title bar — stock
  frame, stock caption buttons, zero overlap machinery. Extending
  content into the title bar adds a drag region plus caption-inset
  handling against the header's pill and About button; it is a
  one-property change that can ride a later round on its own if the
  look is wanted, and the title bar was the highest-risk surface in
  the whole WinForms line.
- **Adaptive breakpoints** (stats wrap 3+2 at 640–899 px, tiles stack
  below 640 px): restructuring grid columns needs either code-behind
  layout switching or a wrap layout that gives up the even stretch at
  the design size. At the 560×640 minimum everything stays visible —
  the audit flags any clip — and the Round 1 verdict is the
  design-size window. Reflow is its own later item.
- **The InfoBar row**: all four banners are state-driven and no
  banner state exists in a static shell; the row lands with the
  banners in Round 2.
- **Detected-sim chips** in the source card: populated by the
  running-app scan; lands with the wiring in Round 2.
