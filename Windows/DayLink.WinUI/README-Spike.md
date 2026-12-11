# DayLink.WinUI — Round 0 pipeline spike

A minimal WinUI 3 app whose only job is to prove the whole pipeline end
to end before any real UI work: GitHub Actions (windows-latest) restore
→ Release build → self-contained unpackaged folder publish (win-x64 and
win-arm64) → NSIS installer → cold starts on Brock's Latitude.

Per `~/workspace/daylink-1.1/windows-parity/FLUENT-EVALUATION.md`:

- **Unpackaged, self-contained, folder publish.** Not MSIX (unsigned
  MSIX will not install; the Certum cert is still pending), not
  single-file (self-extraction is a startup-reliability hazard).
- **Pins:** Microsoft.WindowsAppSDK **2.7.2** (current serviced 2.7
  line, verified on NuGet Dec 11, 2026), Microsoft.Windows.SDK.BuildTools
  10.0.26100.1742, WindowsSdkPackageVersion 10.0.22621.38, .NET 8.
- **One window:** Mica backdrop, title "DayLink", stock caption
  buttons, one identifying line. No engine wiring — the spike
  references nothing from `Engine/`.

## Startup armor (Program.cs)

Hand-written `Main` (`DISABLE_XAML_GENERATED_MAIN`), in order:
single-instance Mutex → SessionLog created and CrashLog registered
**before** `Application.Start` → AppDomain + UnobservedTaskException
handlers → `Application.Start`. `Application.UnhandledException`
(subscribed in the App constructor) logs synchronously and lets the
process die during startup. If `OnLaunched` fails, a code-built
fallback window (no XAML) names the log folder. Session logs land in
`%LOCALAPPDATA%\DayLink\Logs\`, exactly like the shipping app.

Spike deviation, deliberate: the mutex is named
`DayLink.WinUISpike.SingleInstance` (not the shipping app's
`DayLink.SingleInstance`) so the spike can run beside the shipping app
during field tests. The production port restores the verbatim name.

## Failure trigger (the gate test)

Arm it either way, then launch the app:

- pass `--break-startup` on the command line, or
- create an empty file named `BREAK-STARTUP.txt` beside `DayLink.exe`
  (in the install folder, `%LOCALAPPDATA%\DayLink-WinUI-Spike`), and
  delete it when done.

When armed, startup logs a WARNING that the trigger is armed, then
`App.OnLaunched` deliberately runs a `XamlReader.Load` of markup naming
a nonexistent type — a real `XamlParseException`, the same exception
family as a startup XAML parse failure. Expected result: the session
log gains a `FATAL: startup failure in App.OnLaunched` line with the
exception, and the fallback window appears naming the log folder. No
silent death.

## Build

CI: `.github/workflows/winui-round0.yml` in dayonejourneys/daylink,
branch `winui-round0` — restore, Release publish for both RIDs,
publish folders uploaded as artifacts
(`daylink-winui-spike-win-x64`, `daylink-winui-spike-win-arm64`).

Installer: `installer/DayLink-WinUI-Spike.nsi` — installs per-user to
`%LOCALAPPDATA%\DayLink-WinUI-Spike` (its own folder and Add/Remove
Programs entry; it never touches the shipping app). It deliberately
has no taskkill step: the spike exe is named `DayLink.exe`, and killing
by image name would also kill the shipping app. Close the spike window
before reinstalling or uninstalling.
