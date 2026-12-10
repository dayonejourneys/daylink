# DayLink (macOS)

DayLink streams a Mac screen, or one app window (for example the
Uncrashed FPV simulator), to DJI Goggles 3 over a USB data cable.
A DayOneJourneys product.

## Architecture (1.1)

DayLink is a SwiftUI control surface. All capture, encoding, device
access and bridging live in **DayLink StreamCore**, the open-source
engine bundled inside the app at build time
(`Contents/Resources/engine`): toolya, sckcap, sckenc, eyepiece.py,
the natartos payload and adb, executed as separate processes.
DayLink contains no StreamCore code.

StreamCore components are pinned by `StreamCore/STREAMCORE-MANIFEST.json`
(exact upstream commits and SHA-256 hashes). Stage them with:

    cd StreamCore && zsh fetch-streamcore.sh

The fetch verifies every hash and refuses to stage anything that
does not match. `build-and-open.command` bundles only the verified
payload and fails the build when it is unavailable; setting
`DAYLINK_DEV_ENGINE=1` restores the old developer-folder fallback
for development builds only, loudly marked as unverified.

Corresponding source for StreamCore: see `SOURCE-AVAILABILITY.md`
and `THIRD-PARTY-NOTICES.txt`, both of which ship inside the app.

## What the buttons do

- **Connect** — checks prerequisites first (Screen Recording granted,
  StreamCore verified, firmware supported), enables adb with toolya
  if needed (this is the step that may ask for a USB replug), starts
  the natartos mods if they are not running, then starts the stream.
  The status reads **Starting stream** until the goggles confirm
  actual frames; only then does it read **Streaming**.
- **Stop** — stops the stream only (or cancels a connection attempt
  in flight). The goggles keep adb and the running mods.
- **Disconnect & Reboot** — stops the stream, sends `adb reboot`,
  and verifies that this specific device left adb. If verification
  is impossible, the app says so instead of claiming success.

## Firmware policy

Only DJI Goggles 3 firmware **01.00.1600** is supported. An
untested firmware version is blocked before the mods start; an
unidentifiable version is blocked before any device modification.
DayLink never upgrades or downgrades firmware. Full policy:
`../docs` in the readiness workspace (FIRMWARE-POLICY.md).

## Rules that do not bend

- Nothing is ever written to /system on the goggles. Mod files live
  in /vendor/natartos and /data/local/tmp only, and persist until
  the uninstaller removes them; a reboot turns adb, root and the
  running mods off.
- The session log (~/Library/Logs/DayLink, newest 20 kept) is the
  first place to look when anything misbehaves. Copy diagnostics
  redacts the goggles serial and the home path before export.

## Build and test

Build: double-click `build-and-open.command`.
Unit tests (pure logic — versions, update URL allowlist, frame-rate
rules, firmware policy, redaction): `swift test`.
CI: `.github/workflows/daylink-ci.yml` at the repo root builds the
app, runs the tests, and verifies the vendored StreamCore scripts
against the manifest on every push.

## Acknowledgments

DayLink's streaming solution comes from
[dji-goggles3-pc-display](https://github.com/suhocki/dji-goggles3-pc-display)
by **suhocki** — his Mac sender is the foundation DayLink builds
on directly — together with the goggles-side projects below.
We are grateful to their developers. The streaming core inside
DayLink (DayLink StreamCore) stands on:

- **dji-goggles3-pc-display** (sckcap, sckenc, eyepiece.py) — created by suhocki · MIT — https://github.com/suhocki/dji-goggles3-pc-display
- **natartos** — © grom-labs · AGPL-3.0 — https://github.com/grom-labs/natartos
- **Eyepiece bridge** — © zuim · AGPL-3.0 (ships inside natartos)
- **toolya** — © grom-labs · AGPL-3.0 — [toolya — https://toolya.dev](https://toolya.dev)
- **adb** (Android Debug Bridge) — © Google LLC · Android Open Source Project

Full license texts ship inside the app (THIRD-PARTY-NOTICES.txt);
the StreamCore source is available as described in
SOURCE-AVAILABILITY.md. DayLink is an independent product of
DayOneJourneys and is not affiliated with or endorsed by DJI.
