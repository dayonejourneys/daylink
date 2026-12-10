#!/usr/bin/env python3
"""DayLink Virtual Goggles — a protocol-faithful fake Eyepiece bridge.

Written fresh for DayLink (see docs/VIRTUAL-GOGGLES-SPEC.md). It is
NOT the goggles and never pretends to be: every log line it produces
carries the word SIMULATED, and the app labels virtual sessions in
their log header. It exists so DayLink's Mac-side pipeline — stream
launch, splash, the two-connection handover, the readiness gate,
stats, auto-reconnect — can be exercised end to end with no Goggles
3 attached.

It listens on 127.0.0.1:42420, exactly where eyepiece.py connects
(eyepiece.py runs with --virtual, so no adb forward is involved),
and speaks the Eyepiece wire protocol: 8-byte header ('E','P',type,
flags,uint32 LE length); hello 0x04 in, INFO 0x85 out, LOG 0x83,
per-frame shown acks 0x84, video AUs 0x01 in, QUIT in 0x03.

Honesty modes for the acks:
- consume-only (the default): AUs are counted, acks are synthesized
  with a fixed decode time matching the real bridge's measured
  hardware decode (~3 ms). The stats this produces are labeled
  simulated everywhere they appear.
- decode (--decode, experimental): AUs are also decoded by a real
  ffmpeg and ack times are measured from that decode. In testing,
  ffmpeg fed through pipes carried ~2 s of pipeline buffering on
  the test machines, which swamps the numbers this mode exists to
  measure; it stays available for experimentation, is never the
  default, and its LOG line says what it is.

Quirk reproduced on purpose: if a connection's video changes H.264
parameter sets mid-stream (splash clip frames followed by live
encoder frames), the connection is dropped — the real bridge does
exactly that, which is why the stream hands over on a fresh
connection.

Failure injection (for testing DayLink, never on by default):
  --drop-acks       never send frame-shown acks (readiness must fail)
  --kill-after N    exit abruptly N seconds after the first frame
  --slow-start S    wait S seconds before listening
  --ack-delay MS    hold every ack back by MS milliseconds
  --lie-decoder X   report decoder X in INFO (e.g. software)
  --record FILE     also save the received H.264 AUs to FILE
  --preview         show the decoded picture in an ffplay window
                    (ack timing becomes approximate; the LOG says so)
"""
import argparse, heapq, os, shutil, socket, struct, subprocess, sys, threading, time

ap = argparse.ArgumentParser()
ap.add_argument("--port", type=int, default=42420)
ap.add_argument("--consume", action="store_true", help="consume-only mode (the default; accepted for explicitness)")
ap.add_argument("--decode", action="store_true", help="experimental: measure ack timing from a real ffmpeg decode (see header)")
ap.add_argument("--preview", action="store_true", help="show the decoded picture with ffplay")
ap.add_argument("--record", default="", help="also save received H.264 AUs to this file")
ap.add_argument("--drop-acks", action="store_true")
ap.add_argument("--kill-after", type=float, default=0)
ap.add_argument("--slow-start", type=float, default=0)
ap.add_argument("--ack-delay", type=float, default=0, help="milliseconds")
ap.add_argument("--lie-decoder", default="", help="decoder to claim in INFO (software|hardware)")
args = ap.parse_args()

PORT = args.port
SIM_DECODE_US = 3000  # consume-only's fixed, labeled-simulated decode time


def now_us():
    return int(time.monotonic() * 1e6)


def msg(t, payload, flags=0):
    return struct.pack("<BBBBI", ord("E"), ord("P"), t, flags, len(payload)) + payload


def log_line(text):
    print(f"[virtual-bridge] {text}", flush=True)


# ---------------------------------------------------------------- acks
# One sender thread owns the client socket's writes for acks and LOG
# lines, so the read loop and the decoder never interleave bytes.
send_lock = threading.Lock()
ack_heap = []          # (ready_time_s, seq, payload_bytes)
ack_cv = threading.Condition()
ack_seq = 0
client_sock = None     # set while a client is connected


def queue_ack(pts, trecv_us, tshown_us, dec_us, q, drop):
    if args.drop_acks:
        return
    payload = msg(0x84, struct.pack("<QQQIIII", pts, trecv_us, tshown_us, dec_us, 0, q, drop))
    global ack_seq
    with ack_cv:
        ack_seq += 1
        heapq.heappush(ack_heap, (time.monotonic() + args.ack_delay / 1000.0, ack_seq, payload))
        ack_cv.notify()


def send_log(text):
    with send_lock:
        if client_sock is not None:
            try:
                client_sock.sendall(msg(0x83, ("SIMULATED: " + text).encode()))
            except OSError:
                pass


def ack_sender():
    while True:
        with ack_cv:
            while not ack_heap:
                ack_cv.wait()
            ready, _, payload = ack_heap[0]
            wait = ready - time.monotonic()
            if wait > 0:
                ack_cv.wait(timeout=wait)
                continue
            heapq.heappop(ack_heap)
        with send_lock:
            if client_sock is not None:
                try:
                    client_sock.sendall(payload)
                except OSError:
                    pass


threading.Thread(target=ack_sender, daemon=True).start()

# ---------------------------------------------------------------- decode
ffmpeg_path = shutil.which("ffmpeg")
ffplay_path = shutil.which("ffplay")
decode_mode = args.decode and ffmpeg_path is not None and not args.preview
preview_mode = args.preview and ffplay_path is not None
if args.preview and not preview_mode:
    log_line("SIMULATED: --preview asked for but ffplay not found; using consume-only")
    decode_mode = False
if args.decode and not decode_mode and not preview_mode:
    log_line("SIMULATED: --decode asked for but ffmpeg not found; using consume-only")

decoder = None         # subprocess (ffmpeg or ffplay)
decoder_lock = threading.Lock()
pending = []           # (pts, trecv_us, written_us) awaiting a decoded frame
pending_lock = threading.Lock()
drops_total = 0
frame_size = 1920 * 1080 * 3 // 2


def decoder_reader(proc, width, height):
    """Count decoded frames out of ffmpeg; each one completes the
    oldest pending AU with real measured timing."""
    global drops_total
    size = width * height * 3 // 2
    buf = b""
    try:
        while True:
            chunk = proc.stdout.read(size - len(buf))
            if not chunk:
                break
            buf += chunk
            if len(buf) < size:
                continue
            buf = b""
            with pending_lock:
                if not pending:
                    continue
                pts, trecv_us, written_us = pending.pop(0)
                q = len(pending)
                drop = drops_total
            done_us = now_us()
            dec_us = max(0, min(done_us - written_us, 200_000))
            queue_ack(pts, trecv_us, done_us, dec_us, q, drop)
    except (OSError, ValueError):
        pass
    log_line("SIMULATED: decoder output ended")


def start_decoder(width, height):
    global decoder
    with decoder_lock:
        if decoder is not None:
            return True
        if preview_mode:
            cmd = [ffplay_path, "-hide_banner", "-loglevel", "error",
                   "-fflags", "nobuffer", "-flags", "low_delay",
                   "-window_title", "DayLink Virtual Goggles", "-i", "pipe:0"]
            try:
                decoder = subprocess.Popen(cmd, stdin=subprocess.PIPE)
                log_line("SIMULATED: preview decoder started (ffplay); ack timing is approximate in preview mode")
                return True
            except OSError as e:
                log_line(f"SIMULATED: ffplay failed to start ({e}); falling back to consume-only")
                return False
        if not decode_mode:
            return False
        cmd = [ffmpeg_path, "-hide_banner", "-loglevel", "error",
               "-probesize", "32", "-analyzeduration", "0",
               "-fflags", "nobuffer", "-flags", "low_delay", "-threads", "1",
               "-i", "pipe:0", "-f", "rawvideo", "-pix_fmt", "yuv420p", "pipe:1"]
        try:
            decoder = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.PIPE, bufsize=0)
        except OSError as e:
            log_line(f"SIMULATED: ffmpeg failed to start ({e}); falling back to consume-only")
            return False
        threading.Thread(target=decoder_reader, args=(decoder, width, height), daemon=True).start()
        log_line("SIMULATED: decode mode — acks are measured from a real ffmpeg decode")
        return True


def feed_au(au, pts, trecv_us):
    """Route one video AU: to the decoder when there is one, else a
    synthesized consume-only ack."""
    global drops_total
    if preview_mode or decode_mode:
        if start_decoder(current_w, current_h):
            with pending_lock:
                if len(pending) > 60:
                    pending.pop(0)
                    drops_total += 1
                pending.append((pts, trecv_us, now_us()))
            try:
                decoder.stdin.write(au)
                decoder.stdin.flush()
                if preview_mode:
                    # No frame-out signal from ffplay: ack on write
                    # completion and say plainly that it is approximate.
                    with pending_lock:
                        pending.pop()
                    queue_ack(pts, trecv_us, now_us(), SIM_DECODE_US, 0, drops_total)
                return
            except (OSError, ValueError):
                log_line("SIMULATED: decoder write failed; falling back to consume-only for this AU")
                with pending_lock:
                    if pending and pending[-1][0] == pts:
                        pending.pop()
    # consume-only
    tshown = trecv_us + SIM_DECODE_US
    queue_ack(pts, trecv_us, tshown, SIM_DECODE_US, 0, drops_total)


# ---------------------------------------------------------------- sps quirk
def extract_sps(au):
    """Return the SPS NAL bytes of an AU (start code included), or
    None. Used to reproduce the real bridge dropping a connection
    whose video changes parameter sets mid-stream."""
    i = 0
    n = len(au)
    while i + 4 < n:
        if au[i] == 0 and au[i + 1] == 0 and (au[i + 2] == 1 or (au[i + 2] == 0 and au[i + 3] == 1)):
            sc = 3 if au[i + 2] == 1 else 4
            nal_start = i
            hdr = i + sc
            if hdr >= n:
                break
            nal_type = au[hdr] & 0x1F
            # find the end (next start code or AU end)
            j = hdr + 1
            end = n
            while j + 3 < n:
                if au[j] == 0 and au[j + 1] == 0 and (au[j + 2] == 1 or (au[j + 2] == 0 and au[j + 3] == 1)):
                    end = j
                    break
                j += 1
            if nal_type == 7:
                return au[nal_start:end]
            i = end if end > i else i + 1
            if end == n:
                break
        else:
            i += 1
    return None


# ---------------------------------------------------------------- server
current_w, current_h = 1920, 1080
kill_timer_started = False
rec_file = open(args.record, "ab") if args.record else None


def handle_client(conn):
    global client_sock, current_w, current_h, kill_timer_started
    client_sock = conn
    conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
    buf = b""
    conn_sps = None
    frames = 0
    log_line("SIMULATED: client connected")
    try:
        while True:
            data = conn.recv(262144)
            if not data:
                break
            buf += data
            while len(buf) >= 8:
                m0, m1, t, _flags, n = struct.unpack_from("<BBBBI", buf)
                if m0 != ord("E") or m1 != ord("P"):
                    log_line("SIMULATED: bad frame magic — closing connection")
                    return
                if len(buf) < 8 + n:
                    break
                payload, buf = buf[8:8 + n], buf[8 + n:]
                if t == 0x04:  # hello
                    w, h, _z, fps, _z2 = struct.unpack_from("<HHBBH", payload)
                    current_w, current_h = w, h
                    dec_byte = 1 if args.lie_decoder == "software" else 2
                    info = msg(0x85, struct.pack("<IHHBBH", 1, w, h, dec_byte, 0, 0))
                    with send_lock:
                        conn.sendall(info)
                    mode = "preview" if preview_mode else ("decode" if decode_mode else "consume-only")
                    send_log(f"virtual bridge — no goggles connected (mode: {mode}; stats are not hardware measurements)")
                    log_line(f"SIMULATED: hello {w}x{h}@{fps}, INFO sent (decoder={'software' if dec_byte == 1 else 'hardware'})")
                elif t == 0x01:  # video AU
                    trecv_us = now_us()
                    pts = struct.unpack_from("<Q", payload)[0]
                    au = payload[12:]
                    sps = extract_sps(au)
                    if sps is not None:
                        if conn_sps is None:
                            conn_sps = sps
                        elif sps != conn_sps:
                            log_line("SIMULATED: parameter sets changed mid-connection — dropping it (the real bridge does the same; the stream must hand over on a fresh connection)")
                            return
                    if rec_file:
                        rec_file.write(au)
                        rec_file.flush()
                    frames += 1
                    if not kill_timer_started and args.kill_after > 0:
                        kill_timer_started = True
                        threading.Timer(args.kill_after, lambda: os._exit(2)).start()
                        log_line(f"SIMULATED: kill-after armed — this process will exit in {args.kill_after}s")
                    feed_au(au, pts, trecv_us)
                elif t == 0x03:  # control
                    if payload and payload[0] == 2:  # QUIT
                        log_line("SIMULATED: QUIT received — closing this connection, still listening")
                        return
                    # headtrack enable etc.: accepted and ignored (INFO says headtrack=0)
                # other types are ignored, like a tolerant endpoint
    except (OSError, struct.error) as e:
        log_line(f"SIMULATED: connection ended ({e})")
    finally:
        with pending_lock:
            pending.clear()
        try:
            conn.close()
        except OSError:
            pass
        client_sock = None
        log_line(f"SIMULATED: client disconnected after {frames} frames")


def main():
    if args.slow_start > 0:
        log_line(f"SIMULATED: slow-start — listening in {args.slow_start}s")
        time.sleep(args.slow_start)
    srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind(("127.0.0.1", PORT))
    srv.listen(4)
    mode = "preview" if preview_mode else ("decode" if decode_mode else "consume-only")
    log_line(f"SIMULATED DayLink Virtual Goggles listening on 127.0.0.1:{PORT} (mode: {mode}) — no hardware is involved in anything this process reports")
    while True:
        conn, _addr = srv.accept()
        handle_client(conn)


if __name__ == "__main__":
    main()
