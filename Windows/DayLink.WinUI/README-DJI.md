# DayLink for Windows — the alternate build (-DJI)

Brock's two-build-line decision (Dec 14, 2026):

- **Mainline** — the shared WinUI shell + the Goggles 3 path
  only. Ships as `DayLink-0.9-Windows.exe`. This is the public
  build and it is unchanged by anything in this document.
- **Alternate** — the same shell + the Goggles 3 path + the
  Goggles 2 / Integra Virtual Flight path. Ships as
  `DayLink-0.9-Windows-DJI.exe`. The `-DJI` suffix is a file
  name notation only: the installed app, its folder, shortcuts
  and Add/Remove Programs entry all read just "DayLink", and
  the two builds are alternatives for the same install slot,
  not side-by-side installs.

The N3 path is not in this build yet — its host core is still
being built on the Mac side (see
`~/workspace/daylink-1.1/n3-altbuild/DESIGN.md`).

## How the flavor is compiled

The Virtual Flight path lives in `Vf/` (namespace
`DayLink.WinUI.Vf`) and is fenced by the `DayLinkDji` project
property in `DayLink.WinUI.csproj`:

- Default (`DayLinkDji` false): a `Compile Remove` takes the
  whole `Vf` folder out and `DAYLINK_DJI` is never defined, so
  the mainline build contains none of the VF path — not merely
  dormant code. Every `MainWindow` hook for the VF path sits
  inside `#if DAYLINK_DJI`.
- `-p:DayLinkDji=true`: defines `DAYLINK_DJI` and compiles the
  `Vf` folder in.

CI: `.github/workflows/winui-dji.yml` (branch `winui-dji`) is
the Round 6 pipeline plus the flavor property, and its verify
step fails the build if the compiled `DayLink.dll` does not
contain the VF session types — a publish that lost the flavor
cannot ship under the alternate name.

Installer: `installer/DayLink-WinUI-DJI.nsi` — the Round 6
script with the default output name changed; no welcome page,
installed name just "DayLink", same driver-payload requirement.

## What the VF path does (the port)

`Vf/` is a C# port of the tested Python reference in
`~/workspace/daylink-1.1/goggles2-mode/` (`vf_protocol.py`,
`vf_sender.py`, `vf_libusb_transport.py`), which carries 46
passing tests on the Mac side:

- `VfProtocol.cs` — the DUML V1 packet layer (CRC-8/16, packet
  build/parse/split, the reply sequence allocator), the
  heartbeat / identity / simulator-mode requests, identity
  parsing, and the video packetizer (978-byte chunks behind a
  32-byte metadata header; the hard 56 KB rule — an oversize
  frame is dropped whole and a fresh keyframe forced).
- `VfSender.cs` — the session state machine: heartbeat contact,
  identity, simulator mode, 500 ms heartbeats, the
  Virtual-Flight-not-open waiting state (a refusal or silence
  is retried, never an error), heartbeat-loss detection, and
  the H.264 access-unit hygiene (AUD and filler NALs stripped;
  everything else byte-for-byte).
- `WinUsbVfTransport.cs` — the WinUSB transport and the probe.
  The probe claims a device **only** when the identity answer
  names ZV900 (Goggles 2) or ZV901 (Integra); a Goggles 3
  answers the same request with its own model string and is
  released unclaimed, so this path can never take a Goggles 3.
- `VfSession.cs` — the app-layer session: the engine library's
  ffmpeg capture (the same encoder self-proof as the Goggles 3
  path), the AU pump with the oversize → fresh-keyframe
  relaunch, and the user-facing words. Readiness is send-side
  only — the VF protocol has no frame-shown acknowledgement —
  and the wording says so; the window's Goggles 3 stat tiles
  (Shown/Unique/RTT/Decode/Queue, which are bridge-ack
  concepts) are never fed from this path. VF sessions do not
  auto-reconnect (recorded design decision).

Detection order at Connect (DESIGN.md section 2): VF probe
first, Goggles 3 flow for everything else, unchanged. The
firmware posture on this path is a soft gate by design — the
Python reference's probe reads no firmware on the VF path and
nothing blocks; the tested-firmware bands live in the design
doc, and hardware bring-up is where a warning would be wired
if it ever earns one.

## The driver question

Prior senders on Windows (the goggles-bridge lineage) ran over
DJI's own USB driver, installed by DJI Assistant 2. DayLink's
Goggles 3 path instead binds the same physical interface —
USB VID 0x2CA3 / PID 0x0020, interface MI_04 (vendor-specific
FF/43/01, bulk OUT 0x04 / IN 0x85) — to the inbox WinUSB driver
through DayLink's own driver package, installed by the app's
one-time setup.

Desk conclusion: **the VF bulk endpoints run over DayLink's
existing WinUSB binding, through direct WinUSB calls — no DJI
driver needed.** The evidence, in order of strength:

1. The interface is the same one. DayLink's INF matches the
   per-interface device node `USB\VID_2CA3&PID_0020&MI_04`, so
   a WinUSB handle opened on that node IS interface MI_04; its
   two bulk pipes are exactly the VF endpoints.
2. The pipe is field-proven under this binding: DayLink's own
   Dec 12, 2026 field run opened the WinUSB device, selected
   interface 4 and completed toolya's DUML handshake over
   pipes 0x04/0x85 — the same protocol family and the same
   pipes the VF session uses, through the driver package this
   app installs.
3. The earlier senders' DJI-driver requirement is a property
   of their USB library (libusb's Windows backends need a
   libusb-compatible binding), not of the hardware or the
   protocol.

Honest limits: the VF *session* over this stack is unverified
until a Goggles 2 or Integra exists to run it against — bulk
transfers and a proven DUML handshake are strong evidence, not
a field run. And if MI_04 is not WinUSB-bound on a given
machine, no interface path opens: the probe reports that shape
distinctly and Connect offers the same one-time setup the
Goggles 3 path offers (it installs exactly this binding), with
the same approved wording. Nothing fails silently.

## Verification level

Desk only — Brock owns no Goggles 2 or Integra, so VF function
on Windows is **unverified** until a unit exists:

- The C# port was checked against the Python reference by a
  harness (`~/workspace/winui-dji-harness/`): byte-for-byte
  equality on generated wire vectors (CRC known answers,
  request packets, packetizer output for small and fragmented
  frames, strip vectors) plus the Python suites' behavior
  scenarios against a C# mirror of `fake_goggles.py` — 84/84
  checks pass.
- All four `Vf` files compile clean against the real engine
  library on `net8.0-windows` in the same harness.
- The flavor gate was verified at the MSBuild level: the
  default build's Compile set contains zero Vf files; the
  DJI flavor's contains all four, with `DAYLINK_DJI` defined.
- The WinUI app's own compile is CI's verdict, as in every
  round (the XAML compiler is Windows-only).

## Divergences from the Python reference

Recorded here and in BUILD-LOG.md; each is a Windows-stack
consequence, none changes wire behavior:

1. Capture GOP: the engine's `FfmpegSender` uses a fixed 2 s
   GOP (fps×2); the Mac sender ramps 0.5 s → 3 s. Keyframe
   recovery on an oversize drop relaunches ffmpeg (fresh IDR),
   rate-limited to 1/second — the Python pump's policy.
2. Bitrate follows `FfmpegSender`'s fps×400 kbit/s rule:
   24 Mbit/s at 60 fps (matches the design doc's Windows
   profile) but 40 Mbit/s at 100 fps where the design
   documents 32. The 56 KB guard is the protection either way.
3. Frame rates above 100 are clamped to 100 for VF sessions
   (the design's Windows table tops out at 100); the clamp is
   logged, never silent.
4. No Copy-diagnostics serial on the VF path — the identity
   answer names the model, not a serial; the goggles line in
   the window shows the model and the session's own numbers.
5. `VfProtocol.SequenceAllocator` is internally locked; the
   Python original relies on the GIL. Allocation order is
   unchanged.
