#!/usr/bin/env python3
"""Eyepiece client for macOS: Mac screen -> DJI Goggles 3 over USB.

Capture: bin/sckcap (ScreenCaptureKit, scaled to 1920x1080 on the GPU).
Encode: ffmpeg libx264 ultrafast/zerolatency, one slice per frame.
Send: natartos Eyepiece protocol over `adb forward tcp:42420` to eyepiece_bridge,
which decodes in hardware (VC8000D) and shows frames on the VIDEO0 plane.

Usage: eyepiece.py [--fps 100] [--mbit 20] [--start-bridge] [--bridge-opts=-b]
  --start-bridge  run eyepiece_bridge over adb (otherwise open More -> Eyepiece on the goggles)
  --headtrack     ask the goggles for head pose (not tested much)
Debug: --source testsrc (ffmpeg test pattern), --avf (old avfoundation capture), --vt (VideoToolbox).

DayLink reconstruction (Dec 6, 2026): rebuilt clean from pristine upstream
suhocki/dji-goggles3-pc-display (main @ e8afdfc, MIT), with the fork's
connection-experience behaviours re-implemented as separate, small
mechanisms. Every remaining difference from upstream is listed in
NOTES.md beside this file. Standing constraints, learned in the field
and not negotiable: the 1.5 s settle sleep after a bridge start is
never removed, and a reconnect never sends QUIT — QUIT is sent only
at final exit, and never to a bridge this process did not start.
"""
import argparse, os, select, socket, struct, subprocess, sys, threading, time

# DayLink bundles its own ffmpeg in ../bin (Dec 8, 2026): a
# customer Mac has no ffmpeg installed, so the bundled one wins
# when it exists; the PATH lookup remains for developer machines
# and the upstream layout, where ../bin holds no ffmpeg.
_BUNDLED_FFMPEG = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "bin", "ffmpeg")
FFMPEG = _BUNDLED_FFMPEG if os.path.exists(_BUNDLED_FFMPEG) else "ffmpeg"

ap = argparse.ArgumentParser()
ap.add_argument("--fps", type=int, default=100)
ap.add_argument("--mbit", type=float, default=0, help="bitrate, default 40 (hardware) or 20 (--x264)")
ap.add_argument("--secs", type=float, default=0)
ap.add_argument("--screen", default="0")
ap.add_argument("--record", default="", help="debug: also save the sent H.264 to this file (+ .csv with times)")
ap.add_argument("--app", default="", help="capture only this app's window (name substring), e.g. --app minecraft")
ap.add_argument("--crop", default="", help="DayLink: crop the sckcap frame to this rect in output pixels, 'x,y,w,h' (window mode on the --x264 path)")
ap.add_argument("--start-bridge", action="store_true")
ap.add_argument("--splash-only", action="store_true", help="DayLink: play the logo splash during setup; no encoder, and the bridge is left running on exit")
ap.add_argument("--switching", action="store_true", help="DayLink: this launch is a source switch — play the switching card (splash-switching.h264) while capture starts")
ap.add_argument("--loading", action="store_true", help="DayLink: with --splash-only, play the loading card (splash-loading.h264, 'Setting up…') instead of the logo splash")
ap.add_argument("--virtual", action="store_true", help="DayLink: talk to the Virtual Goggles bridge on this Mac (no adb, no device): skip the bridge start and the USB forward")
ap.add_argument("--headtrack", action="store_true")
ap.add_argument("--avf", action="store_true", help="capture with ffmpeg avfoundation (only ~20 fps); default is sckcap (ScreenCaptureKit)")
ap.add_argument("--source", default="", help="lavfi test source instead of the screen, e.g. testsrc")
ap.add_argument("--gop", type=int, default=0)
ap.add_argument("--vt", action="store_true", help="ffmpeg h264_videotoolbox (adds ~110 ms, debug only)")
ap.add_argument("--x264", action="store_true", help="old path: sckcap -> ffmpeg libx264 (CPU). Default is bin/sckenc (hardware, newest frame only)")
ap.add_argument("--disp-ts", default="", help="EYEPIECE_DISP_TS for --start-bridge: keep|zero|now")
ap.add_argument("--bridge-opts", default="", help="extra eyepiece_bridge options, e.g. '-O fb'")
args = ap.parse_args()


def _serial():
    if os.environ.get("EYEPIECE_SERIAL"):
        return os.environ["EYEPIECE_SERIAL"]
    out = subprocess.run(["adb", "devices", "-l"], capture_output=True, text=True).stdout
    for line in out.splitlines():
        if "e3t_zv902" in line:
            return line.split()[0]
    sys.exit("DJI Goggles 3 not found in adb mode (run goggles.command)")


# Virtual mode never touches adb, so it never needs a serial; resolving
# one anyway would make hardware-free runs fail on a missing device.
SERIAL = None if args.virtual else _serial()
PORT = 42420
BRIDGE = "/vendor/natartos/apps/eyepiece/eyepiece_bridge"
W, H = 1920, 1080

# DayLink splash: the logo holds a full five seconds before the live
# stream takes over (owner, Dec 4, 2026).
SPLASH_MIN_S = 5.0
# The stream sender's interstitial (logo / switching card) appears
# only when the wait for the first live keyframe passes this gate
# (owner's call, Dec 8, 2026; first set to 3 s, revised to 1 s the
# same evening): a warm switch hands over in ~0.25 s, where the
# card is just a blink. Splash-only mode (the setup card during
# install) is NOT gated — covering the install from the start is
# its whole job.
SPLASH_GATE_S = 1.0
# How long a pre-existing bridge gets to prove itself healthy (below).
PROBE_TIMEOUT_S = 2.0
# How long live frames wait after the handover for the bridge's first
# frame ack on the new connection before flowing anyway.
GATE_TIMEOUT_S = 3.0


def adb(*a, **kw):
    return subprocess.run(["adb", "-s", SERIAL, *a], **kw)


def msg(t, payload, flags=0):
    return struct.pack("<BBBBI", ord("E"), ord("P"), t, flags, len(payload)) + payload


def _hello(conn):
    conn.sendall(msg(0x04, struct.pack("<HHBBH", W, H, 0, args.fps, 0)))
    if args.headtrack:
        conn.sendall(msg(0x03, bytes([3, 1])))


# ---------------------------------------------------------------- bridge
bridge = None            # Popen handle; set only for a bridge THIS process started
bridge_borrowed = False  # a pre-existing bridge passed the health probe


def _start_bridge():
    """(Re)start the bridge on the goggles and own it."""
    global bridge
    adb("shell", f"pkill -f {BRIDGE}; true")
    opts = ("" if args.headtrack else "-H") + " " + args.bridge_opts
    bridge = subprocess.Popen(["adb", "-s", SERIAL, "shell", (f"EYEPIECE_DISP_TS={args.disp_ts} " if args.disp_ts else "") + f"EYEPIECE_METRICS=1 {BRIDGE} {opts} -M -l /data/local/tmp/eyepiece.log"])
    # Standing constraint (ledger A0): this settle is never removed.
    # The bridge needs ~1.2 s to reach "listening"; without the wait,
    # the first protocol bytes land in the adb forward's backlog
    # before the bridge is accepting, and the session dies as the
    # bridge comes up (the Dec 3-4, 2026 one-frame stall).
    time.sleep(1.5)


def _bridge_running():
    probe = adb("shell", f"pgrep -f {BRIDGE}", capture_output=True, text=True)
    return probe.returncode == 0 and bool(probe.stdout.strip())


def _splash_keyframe():
    """The first AU of the splash clip (AUD + parameter sets + IDR),
    or None when the clip is not staged beside the engine."""
    aud = b"\x00\x00\x00\x01\x09"
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "splash.h264")
    try:
        raw = open(path, "rb").read()
    except OSError:
        return None
    parts = [aud + p for p in raw.split(aud) if p]
    return parts[0] if parts else None


def _probe_bridge_health():
    """Prove a pre-existing bridge works before borrowing it, at
    both layers a session depends on:
    1. the bridge process answers a hello with a valid INFO, and
    2. the goggles decoder behind it can still show a frame: the
       splash keyframe goes out as a video AU and a frame ack
       (0x84) must come back.
    Layer 2 exists because of the Dec 8, 2026 field session
    (log 152930): a bridge left running by a stream the app had
    killed passed layer 1 while its decoder was wedged — every
    frame dropped with "hwdec: no free stream buffer" — and the
    session that borrowed it sat at sent 0 for twenty seconds.
    A LOG line carrying that stall signature fails the probe at
    once. When the splash clip is unavailable the probe is layer
    1 only, as before. The probe connection is closed plainly —
    no QUIT — whatever the outcome."""
    try:
        probe = socket.create_connection(("127.0.0.1", PORT), timeout=PROBE_TIMEOUT_S)
    except OSError:
        return False
    try:
        probe.settimeout(0.5)
        probe.sendall(msg(0x04, struct.pack("<HHBBH", W, H, 0, args.fps, 0)))
        buf = b""
        info_ok = False
        ack_ok = False
        keyframe = _splash_keyframe()
        deadline = time.monotonic() + PROBE_TIMEOUT_S * (2 if keyframe else 1)
        while time.monotonic() < deadline and not ack_ok:
            try:
                data = probe.recv(65536)
            except socket.timeout:
                continue
            if not data:
                return False
            buf += data
            while len(buf) >= 8:
                m0, m1, t, _, n = struct.unpack_from("<BBBBI", buf)
                if (m0, m1) != (ord("E"), ord("P")):
                    return False
                if len(buf) < 8 + n:
                    break
                payload, buf = buf[8:8 + n], buf[8 + n:]
                if t == 0x85 and not info_ok:  # INFO: must carry a full hello reply
                    if len(payload) < 12:
                        return False
                    info_ok = True
                    if keyframe is None:
                        return True
                    pts = int(time.monotonic() * 1e6)
                    probe.sendall(msg(0x01, struct.pack("<QB3x", pts, 0) + keyframe, 1))
                elif t == 0x83:  # LOG: the decoder-stall signature fails fast
                    if b"no free stream buffer" in payload:
                        return False
                elif t == 0x84:  # frame ack: the decoder showed the frame
                    ack_ok = True
                # Other messages are fine; keep waiting.
        return info_ok and (keyframe is None or ack_ok)
    except OSError:
        return False
    finally:
        probe.close()


def _setup_forward():
    """adb forward, hardened (ledger A1): drop any stale registration,
    then retry for ~15 s — right after the mods start, the goggles may
    still be re-enumerating on USB, and upstream's single attempt died
    instantly in that window."""
    adb("forward", "--remove", f"tcp:{PORT}", check=False)
    for attempt in range(30):
        try:
            adb("forward", f"tcp:{PORT}", f"tcp:{PORT}", check=True)
            return
        except subprocess.CalledProcessError:
            if attempt == 0:
                print("adb forward not ready yet (goggles still settling) — retrying...", flush=True)
            time.sleep(0.5)
    sys.exit("adb forward failed: the goggles did not settle on USB. Unplug, replug, and try again.")


if args.virtual:
    # The bridge is a program on this Mac listening on the same port;
    # there is no adb forward and no device-side bridge to manage.
    print("virtual mode: connecting to the Virtual Goggles bridge on this Mac (no goggles, no adb)", flush=True)
else:
    # Health-checked bridge reuse (replaces the fork's blind borrow):
    # a bridge left running by an earlier session is trusted only
    # after the two-layer probe — a valid INFO reply, and a frame
    # ack for the splash keyframe (see _probe_bridge_health). A
    # healthy bridge is borrowed and left running at exit; an
    # unhealthy one is killed and replaced with a fresh bridge
    # this process owns. With no --start-bridge, the bridge is not
    # ours to manage at all.
    candidate = args.start_bridge and _bridge_running()
    _setup_forward()
    if args.start_bridge:
        if candidate and _probe_bridge_health():
            bridge_borrowed = True
            print("bridge already running on the goggles and healthy — reusing it", flush=True)
        else:
            if candidate:
                print("bridge already running on the goggles but did not answer the health probe — restarting it", flush=True)
            _start_bridge()

sock = None
for _ in range(120):
    try:
        sock = socket.create_connection(("127.0.0.1", PORT), timeout=3)
        break
    except OSError:
        time.sleep(0.5)
if not sock:
    sys.exit("cannot connect to eyepiece_bridge")
sock.settimeout(None)
sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)

# "acks" is monotonic (never reset per stats interval): the startup
# gate compares it across the handover. "frames" resets, as upstream.
stats = {"frames": 0, "acks": 0, "lat": [], "dec": [], "gs": [], "drop": 0, "q": 0}
sent_at = {}


def reader(conn):
    buf = b""
    while True:
        try:
            d = conn.recv(65536)
        except OSError:
            return
        if not d:
            return
        buf += d
        while len(buf) >= 8:
            _, _, t, _, n = struct.unpack_from("<BBBBI", buf)
            if len(buf) < 8 + n:
                break
            p, buf = buf[8:8 + n], buf[8 + n:]
            if t == 0x85:
                ver, fw, fh, dec, ht, _ = struct.unpack_from("<IHHBBH", p)
                print(f"INFO: proto v{ver}, fb {fw}x{fh}, decoder={['none','software','hardware'][dec] if dec < 3 else dec}, headtrack={ht}", flush=True)
            elif t == 0x83:
                print("LOG:", p.decode(errors="replace").strip(), flush=True)
            elif t == 0x84:
                pts, trecv, tshown, dec_us, conv_us, q, drop = struct.unpack_from("<QQQIIII", p)
                stats["frames"] += 1
                stats["acks"] += 1
                stats["dec"].append(dec_us)
                stats["gs"].append((tshown - trecv) / 1000)  # goggles: received -> shown, ms
                stats["drop"], stats["q"] = drop, q
                t0 = sent_at.pop(pts, None)
                if t0:  # PC send -> goggles "shown" ack received back (round trip incl. return)
                    stats["lat"].append((time.monotonic() - t0) * 1000)
            elif t == 0x81 and args.headtrack:
                _, yaw, pitch, roll, _, _, _ = struct.unpack_from("<QfffBBH", p)
                stats["pose"] = (yaw, pitch, roll)


reader_thread = threading.Thread(target=reader, args=(sock,), daemon=True)
reader_thread.start()

_hello(sock)

# Startup gate state (armed by reconnect_client): after the handover,
# live frames wait until the bridge acks a frame on the new connection
# or GATE_TIMEOUT_S pass — the ungated start flooded a still-
# initializing decoder (field log 150910, Dec 4, 2026).
gate_deadline = 0.0
gate_acks = 0


def reconnect_client():
    """Splash handover: the splash and the encoder emit different
    H.264 parameter sets, and the bridge drops a connection where live
    frames follow splash frames on it (field, Dec 2, 2026). So the
    live stream starts on a fresh connection — new hello, new reader
    thread — and the splash connection is closed PLAINLY. Standing
    constraint: no QUIT here, ever; the bridge treats QUIT as
    end-of-session and shuts down, which took the fresh connection
    down with it about a second after every handover (Dec 4, 2026)."""
    global sock, reader_thread, gate_deadline, gate_acks
    try:
        sock.shutdown(socket.SHUT_RDWR)
    except OSError:
        pass
    sock.close()
    reader_thread.join(timeout=1.0)
    new_sock = None
    for _ in range(120):
        try:
            new_sock = socket.create_connection(("127.0.0.1", PORT), timeout=3)
            break
        except OSError:
            time.sleep(0.5)
    if not new_sock:
        sys.exit("cannot reconnect to eyepiece_bridge for the live stream")
    new_sock.settimeout(None)
    new_sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
    sock = new_sock
    reader_thread = threading.Thread(target=reader, args=(sock,), daemon=True)
    reader_thread.start()
    _hello(sock)
    # The handover keyframe itself goes out at once (it is what earns
    # the first ack); the live frames behind it are gated in the loop.
    gate_acks = stats["acks"]
    gate_deadline = time.monotonic() + GATE_TIMEOUT_S
    print("splash: live stream taking over on a fresh connection", flush=True)


SCKENC = not (args.x264 or args.vt or args.avf or args.source)
kbit = int((args.mbit or (40 if SCKENC else 20)) * 1000)
SCKCAP = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "bin", "sckcap")
SCKENC_BIN = SCKCAP.replace("sckcap", "sckenc")
SCKWIN = SCKCAP.replace("sckcap", "sckwin")
if SCKENC and not args.splash_only:
    src = os.path.join(os.path.dirname(SCKCAP), "..", "scripts", "sckenc", "main.swift")
    # DayLink (UPD-03 / ledger A9 — the one fork trait carried over
    # verbatim in spirit): upstream also rebuilt whenever the source
    # file's mtime was newer than the binary's. In a copied app bundle
    # that comparison is meaningless (copy order decides timestamps)
    # and it repeatedly fired a ~20 s compile at stream start. DayLink
    # ships a verified prebuilt sckenc, so rebuild only when the
    # binary is missing, or when DAYLINK_REBUILD_SCKENC is set.
    # Splash-only mode runs no encoder, so it never builds either.
    if not os.path.exists(SCKENC_BIN) or os.environ.get("DAYLINK_REBUILD_SCKENC"):
        print("building bin/sckenc...", flush=True)
        subprocess.run(["swiftc", "-O", "-o", SCKENC_BIN, src], check=True)
enc = subprocess.Popen([SCKENC_BIN, str(W), str(H), str(args.fps), args.screen, str(kbit), str(args.gop), args.app],
                       stdout=subprocess.PIPE, bufsize=0, env={**os.environ, "SCKENC_STATS": "1"}) if (SCKENC and not args.splash_only) else None
# DayLink true window capture (Dec 8, 2026): with --app set, the
# capture stage is bin/sckwin — an SCStream over the app's window
# itself (a desktop-independent window filter), so the stream
# carries the window's own content and follows it when it moves
# or resizes. Without --app, sckcap captures the display as
# before. If sckwin has not been built, the sender logs it loudly
# and degrades to the display — never to a dead stream.
want_win = bool(args.app) and not (args.source or args.avf or SCKENC)
use_win = want_win and os.path.exists(SCKWIN)
if want_win and not use_win:
    print("eyepiece: bin/sckwin is not built — window mode unavailable, capturing the display", flush=True)
cap = None if (args.source or args.avf or SCKENC) else subprocess.Popen(
    [SCKWIN, str(W), str(H), str(args.fps), args.screen, args.app] if use_win else
    [SCKCAP, str(W), str(H), str(args.fps), args.screen], stdout=subprocess.PIPE)
# DayLink window crop (Dec 8, 2026): on the --x264 path sckcap
# captures the whole display and has no window mode of its own,
# so window mode is a crop of the captured frame to the picked
# app's window rect, mapped into output pixels by the app. The
# crop runs before the scale/pad below, so the cropped region
# is scaled up to fill the full output frame. Only the sckcap
# rawvideo path crops — avf, test sources and the splash never
# do. Even values only (nv12 chroma), clamped to the frame; a
# malformed rect is logged and ignored.
vf = f"scale={W}:{H}:force_original_aspect_ratio=decrease,pad={W}:{H}:(ow-iw)/2:(oh-ih)/2"
if cap is not None and args.crop and not use_win:
    try:
        cx, cy, cw, ch = (int(v) for v in args.crop.split(","))
        cx = min(max(cx // 2 * 2, 0), W - 16)
        cy = min(max(cy // 2 * 2, 0), H - 16)
        cw = min(max(cw // 2 * 2, 16), W - cx)
        ch = min(max(ch // 2 * 2, 16), H - cy)
        vf = f"crop={cw}:{ch}:{cx}:{cy}," + vf
        print(f"eyepiece: window crop {cw}x{ch} at {cx},{cy} (of {W}x{H})", flush=True)
    except ValueError:
        print(f"eyepiece: ignoring malformed --crop {args.crop!r}", flush=True)
if not SCKENC:
    print(f"eyepiece: ffmpeg: {FFMPEG}", flush=True)
ff = None if SCKENC else subprocess.Popen(
    [FFMPEG, "-hide_banner", "-loglevel", "error",
     *(["-re", "-f", "lavfi", "-i", f"{args.source}=size={W}x{H}:rate={args.fps}"] if args.source else
       ["-f", "avfoundation", "-capture_cursor", "1", "-framerate", str(args.fps),
        "-pixel_format", "nv12", "-i", f"Capture screen {args.screen}"] if args.avf else
       ["-f", "rawvideo", "-pix_fmt", "nv12", "-s", f"{W}x{H}", "-r", str(args.fps), "-i", "-"]),
     "-vf", vf,
     "-fps_mode", "cfr", "-r", str(args.fps),  # repeat frames when macOS sends none (idle screen)
     *(["-c:v", "h264_videotoolbox", "-realtime", "1", "-prio_speed", "1"] if args.vt else
       ["-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-x264-params", "slices=1",
        "-pix_fmt", "yuv420p"]),
     "-profile:v", "high", "-bf", "0", "-g", str(args.gop or args.fps * 2),
     "-b:v", f"{kbit}k", "-maxrate", f"{kbit}k", "-bufsize", f"{kbit // 4}k",
     "-bsf:v", "h264_metadata=aud=insert", "-flush_packets", "1",
     "-f", "h264", "-"],
    stdin=cap.stdout if cap else None, stdout=subprocess.PIPE, bufsize=0)

AUD = b"\x00\x00\x00\x01\x09"


capsent = []  # capture -> sent ms (sckenc only)
rec = open(args.record, "wb") if args.record else None
reccsv = open(args.record + ".csv", "w") if args.record else None


def send_au(au, key=None, cap_ns=0):
    if key is None:
        key = any((au[i + 3] & 0x1F) == 5 for i in range(len(au) - 4)
                  if au[i] == 0 and au[i + 1] == 0 and au[i + 2] == 1)
    pts = int(time.monotonic() * 1e6)
    sent_at[pts] = time.monotonic()
    t_s = time.monotonic()
    sock.sendall(msg(0x01, struct.pack("<QB3x", pts, 0) + au, 1 if key else 0))
    if time.monotonic() - t_s > 0.04:
        print(f"STALL send to goggles (adb/USB) {(time.monotonic() - t_s) * 1000:.0f} ms", flush=True)
    if rec:
        rec.write(au)
        reccsv.write(f"{cap_ns},{time.clock_gettime_ns(time.CLOCK_UPTIME_RAW)},{len(au)},{int(key)}\n")
    if cap_ns:
        capsent.append((time.clock_gettime_ns(time.CLOCK_UPTIME_RAW) - cap_ns) / 1e6)


# ---------------------------------------------------------------- splash
# While the live stream has not taken over, the pre-rendered DayLink
# logo clip (splash.h264 beside the engine root, AUs split on AUD
# markers) plays at the stream's frame rate instead of a black screen.
# When the clip ends, its last frame is re-sent rather than looping,
# so the clip's progress bar never restarts. Splash AUs are sent
# through send_au like any AU, but they never count in the stats
# line's "sent" figure — that counts live AUs only, so the app and
# the cold-test verdict can tell a real stream from a logo.
splash_aus = []
# Which clip plays while capture starts (Dec 8, 2026): the logo
# splash normally; the loading card ("Setting up…") for the early
# splash-only launch on a cold connect (--loading); the switching
# card for a source-switch launch (--switching). A missing card
# falls back to the logo splash; a missing splash leaves the phase
# off entirely, as before. The clip loads on every path now — the
# x264 loop runs the same splash phase the sckenc loop always had.
_clip_name = "splash.h264"
if args.splash_only and args.loading:
    _clip_name = "splash-loading.h264"
elif args.switching:
    _clip_name = "splash-switching.h264"
_engine_root = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
_splash_file = os.path.join(_engine_root, _clip_name)
if not os.path.exists(_splash_file) and _clip_name != "splash.h264":
    _splash_file = os.path.join(_engine_root, "splash.h264")
if os.path.exists(_splash_file):
    _raw = open(_splash_file, "rb").read()
    splash_aus = [AUD + p for p in _raw.split(AUD) if p]
if args.splash_only and not splash_aus:
    sys.exit("splash-only: no splash clip found beside the engine — nothing to show")
splash_on = len(splash_aus) > 0
splash_idx = 0
splash_announced = False


def _send_splash():
    global splash_idx, splash_announced
    if not splash_announced:
        splash_announced = True
        print("splash-only: showing the DayLink logo during setup" if args.splash_only else "splash: showing the DayLink logo while capture starts", flush=True)
    send_au(splash_aus[min(splash_idx, len(splash_aus) - 1)])
    splash_idx += 1


def _is_keyframe(au):
    """True when an annexb AU carries an IDR (NAL type 5) — the same
    test send_au applies when no key flag is given."""
    return any((au[i + 3] & 0x1F) == 5 for i in range(len(au) - 4)
               if au[i] == 0 and au[i + 1] == 0 and au[i + 2] == 1)


def _send_splash_resilient():
    """Splash-only mode only (Dec 8, 2026): the mods install drops
    the connection about a second into the early splash (field,
    session 152930), and the first design's frozen last frame does
    not survive the mods' display restart — the owner saw nothing
    for the ~18 s install. So a lost connection is not the end:
    reconnect (reviving the bridge when nothing is listening) and
    resume the clip where it left off — splash_idx is shared state,
    so the card continues instead of restarting — until the app
    stops this process at stream launch."""
    global sock, reader_thread
    try:
        _send_splash()
        return
    except (BrokenPipeError, ConnectionResetError, OSError):
        pass
    print("splash-only: connection lost (setup restarts the goggles' display stack) — reconnecting to keep the card up", flush=True)
    try:
        sock.close()
    except OSError:
        pass
    if reader_thread is not None:
        reader_thread.join(timeout=1.0)
    while True:
        new_sock = None
        try:
            new_sock = socket.create_connection(("127.0.0.1", PORT), timeout=3)
        except OSError:
            # Nothing is listening. If no bridge process is alive on
            # the goggles either, revive it the way startup did;
            # otherwise it is still coming up — keep waiting.
            try:
                if not _bridge_running():
                    _start_bridge()
            except Exception:
                pass
            time.sleep(1.0)
            continue
        new_sock.settimeout(None)
        new_sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        sock = new_sock
        reader_thread = threading.Thread(target=reader, args=(sock,), daemon=True)
        reader_thread.start()
        _hello(sock)
        print("splash-only: reconnected — the card is back up", flush=True)
        return


encbuf = b""
keyframe_deadline = 0.0  # set when the splash hold ends on a non-keyframe AU

buf, n, t0, last = b"", 0, time.time(), time.time()
splash_t0 = time.monotonic()
try:
    while True:
        if SCKENC:
            # Buffered pipe reader: select() + os.read into a buffer,
            # AUs parsed out of the buffer by their 25-byte headers.
            # While the splash is on, the select wakes every frame
            # interval to pace the logo; otherwise it wakes at least
            # every 3 s, so the stats below keep flowing even while a
            # quiet encoder sends nothing (a still screen). Splash-
            # only mode has no encoder: tick on a plain sleep instead.
            if enc is not None:
                r, _, _ = select.select([enc.stdout], [], [], (1.0 / args.fps) if splash_on else 3.0)
            else:
                time.sleep(1.0 / args.fps)
                r = []
            if r:
                data = os.read(enc.stdout.fileno(), 65536)
                if not data:
                    break
                encbuf += data
            elif splash_on:
                if args.splash_only:
                    _send_splash_resilient()
                else:
                    _send_splash()
            while len(encbuf) >= 25:
                ln, cap_ns, enc_ns, key = struct.unpack_from("<IQQB", encbuf, 4)
                if len(encbuf) < 25 + ln:
                    break
                au = encbuf[25:25 + ln]
                encbuf = encbuf[25 + ln:]
                if splash_on:
                    held = time.monotonic() - splash_t0
                    if held < SPLASH_MIN_S:
                        # Inside the minimum hold: this live AU is
                        # dropped, and a logo AU takes its slot so the
                        # splash keeps animating at frame pace.
                        _send_splash()
                        continue
                    if not key:
                        # Past the hold: wait up to 2 s more for a
                        # keyframe to land the handover on.
                        if not keyframe_deadline:
                            keyframe_deadline = time.monotonic() + 2.0
                        if time.monotonic() < keyframe_deadline:
                            _send_splash()
                            continue
                    splash_on = False
                    reconnect_client()
                    print("splash off — live frames are flowing", flush=True)
                    # Fall through: the handover AU goes out at once.
                elif gate_deadline:
                    # Startup gate: hold live frames until the bridge
                    # acks one on the new connection, or the deadline
                    # passes; gated AUs are dropped, not queued.
                    if stats["acks"] > gate_acks or time.monotonic() >= gate_deadline:
                        gate_deadline = 0.0
                    else:
                        continue
                send_au(au, bool(key), cap_ns)
                n += 1  # "sent" counts live AUs only — never splash
            chunk = b""
        else:
            if splash_on:
                # Splash phase on the x264 path (Dec 8, 2026): pace
                # the clip at frame rate while the encoder spins up
                # instead of blocking on its pipe. A tick with no
                # encoder data sends the next clip AU; the buffered
                # AUs are checked for the first keyframe below, which
                # lands the handover. Mirrors the sckenc loop's phase.
                r, _, _ = select.select([ff.stdout], [], [], 1.0 / args.fps)
                if r:
                    chunk = os.read(ff.stdout.fileno(), 262144)
                else:
                    # Gated (Dec 8, 2026): before SPLASH_GATE_S the
                    # tick sends nothing — if the first keyframe lands
                    # inside the gate, the interstitial never appears
                    # and the switch feels instant. Past the gate the
                    # clip plays from its keyframe until handover.
                    if time.monotonic() - splash_t0 >= SPLASH_GATE_S:
                        _send_splash()
                    chunk = None
            else:
                chunk = ff.stdout.read(262144)
        if chunk is None:
            pass  # splash tick: nothing new to parse this pass
        elif not chunk and not SCKENC:
            break
        else:
            buf += chunk
            while True:
                s = buf.find(AUD)
                e = buf.find(AUD, s + 5) if s >= 0 else -1
                if s < 0 or e < 0:
                    break
                au = buf[s:e]
                buf = buf[e:]
                if splash_on and not SCKENC:
                    # Hold live AUs until the first keyframe; it
                    # lands the handover on a fresh connection (the
                    # bridge drops connections where live frames
                    # follow splash frames — different parameter
                    # sets). Earlier AUs are dropped, not queued.
                    if _is_keyframe(au):
                        splash_on = False
                        reconnect_client()
                        print("splash off — live frames are flowing", flush=True)
                        send_au(au)
                        n += 1
                    continue
                send_au(au)
                n += 1
            # ffmpeg writes a whole packet at once: if the pipe goes quiet for 2 ms, the AU in buf is
            # complete, so send it now instead of waiting ~1 frame for the next AUD.
            if not SCKENC and buf.startswith(AUD) and len(buf) > 64 and not select.select([ff.stdout], [], [], 0.002)[0]:
                if splash_on:
                    au, buf = buf, b""
                    if _is_keyframe(au):
                        splash_on = False
                        reconnect_client()
                        print("splash off — live frames are flowing", flush=True)
                        send_au(au)
                        n += 1
                    # a non-keyframe AU before the first keyframe is dropped
                else:
                    send_au(buf)
                    buf = b""
                    n += 1
        now = time.time()
        if now - last >= 3:
            lat, dec = stats["lat"][-100:], stats["dec"][-100:]
            el = now - last
            print(f"sent {n} AU | shown {stats['frames']} ({stats['frames']/el:.0f} fps) | "
                  + (f"cap->sent {sorted(capsent)[len(capsent)//2]:.0f}/{max(capsent):.0f} ms med/max | " if capsent else "")
                  + f"rtt {sorted(lat)[len(lat)//2] if lat else 0:.0f}/{max(lat) if lat else 0:.0f} ms med/max | "
                  f"goggles recv->shown {sorted(stats['gs'])[len(stats['gs'])//2] if stats['gs'] else 0:.0f} ms | "
                  f"decode {sorted(dec)[len(dec)//2]/1000 if dec else 0:.1f} ms | q {stats['q']} drop {stats['drop']}"
                  + (f" | pose {stats['pose']}" if "pose" in stats else ""), flush=True)
            stats["frames"], n, last = 0, 0, now
            stats["lat"].clear(); stats["dec"].clear(); stats["gs"].clear(); capsent.clear()
            if len(sent_at) > 2000:
                sent_at.clear()
        if args.secs and now - t0 > args.secs:
            break
except (BrokenPipeError, ConnectionResetError) as e:
    print("connection lost:", e)
finally:
    for p in (ff, enc):
        if p:
            p.kill()
    if cap:
        cap.kill()
    # Exit semantics: QUIT and pkill are for a bridge this process
    # owns, at final exit only. A borrowed bridge is left exactly as
    # found. In splash-only mode the bridge is left running on
    # purpose — no QUIT, no pkill — so its last frame holds on the
    # display and the stream launch can borrow the bridge (after the
    # health probe above); a cancelled setup is cleaned up by the
    # app, which pkills the bridge itself.
    if not args.splash_only and not bridge_borrowed:
        try:
            sock.sendall(msg(0x03, bytes([2])))  # QUIT
        except OSError:
            pass
    try:
        sock.close()
    except OSError:
        pass
    if bridge and not args.splash_only:
        time.sleep(0.5)
        adb("shell", f"pkill -f {BRIDGE}; true")
        bridge.kill()
    print("stopped")
