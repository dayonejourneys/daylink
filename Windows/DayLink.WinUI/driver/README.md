# The goggles-connection driver package

DayLink's one-time Windows setup for talking to the DJI Goggles 3
(Brock's decision, Dec 12, 2026 — the interim self-signed route from
`DRIVER-INSTALL-RESEARCH.md` §4.1; the research lives in
`~/workspace/daylink-1.1/windows-parity/` until this repo carries it).

## What's here

| File | What it is |
|---|---|
| `DayLinkGoggles.inf` | The driver package definition. Binds the WinUSB driver already inside Windows to exactly one interface — the goggles' pre-setup bulk interface, `USB\VID_2CA3&PID_0020&MI_04` — and nothing else. No driver files are copied; the INF references the inbox `winusb.inf`. |
| `build-driver-package.ps1` | Build-time script (Windows build machine or CI runner). Creates/reuses DayLink's self-signed code-signing certificate, builds the catalog with Inf2Cat, signs it, and exports the public certificate. Outputs land in `package\` (git-ignored). |
| `package\` (built, not committed) | `DayLinkGoggles.inf` + `DayLinkGoggles.cat` + `DayLinkDriverCert.cer` — the trio the installer ships. |

There is no separate setup program. The app binary itself does
the setup: started with `--driver-setup`, DayLink performs the
check/install before any window opens and exits with a status
code (see `..\DriverSetupMode.cs`). A standalone helper existed
for one build and was retired on Brock's challenge the same day
(Dec 12, 2026): the setup is only ever launched by the app, after
the app detected the missing binding itself, so a second binary's
independence bought nothing — and if the app is broken,
reinstalling the app is the repair.

## How it reaches the user

Packaging places the three files in the publish tree at
`engine\driver\` before makensis runs; the installer's recursive
copy carries them to `$INSTDIR\engine\driver\`. The NSIS include
`..\installer\driver-payload.nsh` makes a driver build fail loudly
if any of the three is missing (its header carries the two wiring
lines for the shipping NSI).

At runtime, when a Connect fails in the driver-shaped way and the
goggles are plugged in unbound, the app offers the setup and
relaunches itself elevated with `--driver-setup` — one Windows
prompt, explained beforehand in plain words (the exact copy lives
in `..\DriverSetup.cs`). The elevated run checks first, installs
only if needed, and verifies afterwards, leaving its report as
`DayLinkDriverSetup-result.txt` in the Logs folder for the app to
fold into the session log. The install itself stays per-user and
admin-free, as the release notes promise.

## Scope notes

- **MI_04 only.** The post-setup (adb) interface needs no binding:
  since Dec 12, 2026 the post-setup steps ride the adb connection
  (the `natartos start` env pin), proven by the first full Windows
  stream that day. MI_00 (network), MI_01 (data) and MI_02
  (storage) are never bound — DJI Assistant keeps working.
- **The certificate is per build machine, on purpose.** The shipped
  `.cer` always comes from the same script run that signed the
  shipped catalog, so the trio is self-consistent; the app's
  elevated setup run installs that certificate into the machine's
  Trusted Root and Trusted Publishers stores at setup time. When
  attestation signing (Partner Center, EV certificate) replaces
  the interim route, only the catalog's signature changes — this
  INF and the app flow stay as they are.
- **Removal** is `DayLink.exe --driver-remove`, run elevated (the
  mode reports through its exit code and the result file in the
  Logs folder — the app binary has no console). It removes the
  driver-store entry plus the certificate. The uninstaller does
  not remove the package on its own in this round; the package is
  inert without the goggles.
