using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;

namespace DayLink.Windows.Engine;

/// <summary>
/// Port of the Mac eyepiece.py client core: speaks the natartos Eyepiece
/// protocol to eyepiece_bridge on the goggles over `adb forward tcp:42420`.
///
/// Wire format (from eyepiece.py, suhocki/dji-goggles3-pc-display, MIT):
///   header  : 'E' 'P' type flags uint32-le payloadLength
///   0x04    : stream config, payload uint16 W, uint16 H, byte 0, byte fps, uint16 0
///   0x01    : video access unit, flags bit0 = keyframe,
///             payload int64 pts (microseconds) + 1 zero byte + 3 pad bytes + Annex B AU
///   0x03    : control, payload [2] = quit
///   inbound : 0x85 INFO, 0x83 LOG text, 0x84 per-frame ack with decode/queue stats
/// Access units are delimited by AUD NAL units (ffmpeg bsf h264_metadata=aud=insert).
///
/// Efficiency rules (same discipline as the Mac pipeline):
///   - newest frame only: AUs are forwarded as they complete; nothing is
///     queued behind a slow socket beyond the single AU being written.
///   - zero per-byte copying: both directions run through one reusable
///     byte queue with a head offset (no List.RemoveRange front-churn),
///     and outgoing frames are assembled in an ArrayPool buffer and sent
///     as ONE write (header + prefix + AU together).
///   - bounded memory: stats samples are capped per 3 s window, the pts
///     table is pruned by age, and a runaway buffer with no AUD in it is
///     dropped instead of growing forever.
/// </summary>
public sealed class EyepieceClient : IDisposable
{
    public const int Port = 42420;
    private const string BridgePath = "/vendor/natartos/apps/eyepiece/eyepiece_bridge";
    private static readonly byte[] Aud = { 0, 0, 0, 1, 9 };

    private readonly ToolRunner _tools;
    private readonly string _serial;
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private Process? _bridgeProcess;
    private CancellationTokenSource? _readerCts;
    private Task? _readerTask;
    private int _fps;
    private int _width, _height;

    private readonly Dictionary<long, double> _sentAtMs = new();
    private readonly List<double> _rtt = new(), _decodeUs = new(), _recvToShownMs = new();
    private int _shownSinceLast;
    private long _acks; // monotonic count of bridge frame acks (0x84); never resets
    private long _sentAus; // monotonic count of AUs handed to the bridge socket
    // AUs sent so far, splash included. Kept for diagnostics only —
    // never used as evidence of streaming: the splash is frames on the
    // goggles too, and counting it is exactly the measurement trap the
    // Dec 6 reliability audit (§2) documented on the Mac.
    public long SentAuCount => Interlocked.Read(ref _sentAus);
    private long _liveSentAus; // monotonic count of LIVE ffmpeg AUs only (never splash)
    // Live AUs sent so far. GogglesEngine differences this against
    // ffmpeg's dup counter over the same interval to compute the
    // Unique rate (live sent - dup).
    public long LiveSentAuCount => Interlocked.Read(ref _liveSentAus);
    // Pts values of live AUs not yet acked by the bridge. An ack (0x84)
    // whose pts matches one of these is proof the goggles actually
    // showed a live frame — a splash ack can never match, because
    // splash pts are never added here.
    private readonly HashSet<long> _livePts = new();
    private bool _liveConfirmed;
    // Re-arms the live confirmation for a new pump on this same
    // client (a live source switch restarts the sender and pump
    // without replacing the client): the next live ack must be able
    // to fire LiveFramesConfirmed again, or the switched session
    // could never be promoted to Streaming. Stale pts from the old
    // sender age out of _livePts within seconds (PruneSentAt), and
    // the new sender's acks carry fresh pts, so a reset can only be
    // satisfied by frames from the new source.
    public void ResetLiveConfirmation() => _liveConfirmed = false;
    // Fired exactly once, when the first live AU is acked by the
    // bridge (see HandleMessage). GogglesEngine promotes the session
    // to Streaming on this event and on nothing else.
    public event Action? LiveFramesConfirmed;
    // Fired at the live takeover: the moment live frames can first
    // flow (the splash handover, or pump start when there is no
    // splash). GogglesEngine arms the DL-007 no-live-frames watchdog
    // on this event, mirroring the Mac, which arms its 20-second
    // watchdog at the same moment and not a moment earlier.
    public event Action? LiveTakeover;
    private int _lastQ, _lastDrop;
    private DateTime _lastStatsAt = DateTime.UtcNow;

    public event Action<string>? Log;
    public event Action<StreamStats>? StatsUpdated;
    public event Action<string>? InfoReceived;

    public EyepieceClient(ToolRunner tools, string serial)
    {
        _tools = tools;
        _serial = serial;
    }

    public async Task StartBridgeAsync(CancellationToken ct = default)
    {
        await _tools.RunAsync("adb", $"-s {_serial} shell \"pkill -f {BridgePath}; true\"", ct: ct);
        // -H: no head tracking. -b: (bridge option the Mac launcher passes). -M: metrics on.
        _bridgeProcess = _tools.StartLongRunning("adb",
            $"-s {_serial} shell \"EYEPIECE_METRICS=1 {BridgePath} -H -b -M -l /data/local/tmp/eyepiece.log\"");
        // Bridge settle (Mac root-cause fix, Dec 4, 2026): the bridge
        // needs ~1.2 s from start to reach "listening" (its own log on
        // the goggles proves it). Connecting earlier lands the first
        // protocol bytes in the adb forward's backlog before the bridge
        // is accepting, and the session dies as the bridge comes up.
        await Task.Delay(1500, ct);
        Log?.Invoke("Eyepiece bridge started on the goggles.");
    }

    public async Task ConnectAsync(int width, int height, int fps, CancellationToken ct = default)
    {
        _fps = fps;
        _width = width;
        _height = height;
        // Clear any stale forward first (audit Finding 6): a forward
        // left behind by a crashed run — or held by another tool —
        // makes the create below fail with a raw adb error. The Mac
        // resets its forward the same way before use.
        await RemoveForwardAsync();
        await _tools.RunAsync("adb", $"-s {_serial} forward tcp:{Port} tcp:{Port}", throwOnError: true, ct: ct);
        await OpenSocketAsync(ct);
        Log?.Invoke($"Stream declared {width}x{height} H264 @{fps} fps.");
    }

    /// <summary>
    /// Removes this client's adb forward. Best-effort: a forward that
    /// does not exist is not an error worth surfacing. Called before
    /// the forward is created (stale-forward reset) and from
    /// StopAsync, so a stopped session leaves no listener behind.
    /// </summary>
    public async Task RemoveForwardAsync()
    {
        try { await _tools.RunAsync("adb", $"-s {_serial} forward --remove tcp:{Port}", timeoutMs: 5000); }
        catch { /* no forward, or adb already gone */ }
    }

    /// <summary>
    /// Opens the TCP connection to the bridge (through the adb forward),
    /// starts the reader, and sends the stream-config hello (type 0x04).
    /// Used for the first connection and for the splash handover's fresh
    /// connection; the adb forward itself is set up once, in ConnectAsync.
    /// </summary>
    private async Task OpenSocketAsync(CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            try
            {
                _tcp = new TcpClient { NoDelay = true };
                await _tcp.ConnectAsync("127.0.0.1", Port, ct);
                break;
            }
            catch (SocketException)
            {
                _tcp?.Dispose();
                _tcp = null;
                if (DateTime.UtcNow > deadline) throw new InvalidOperationException("Cannot connect to eyepiece_bridge.");
                await Task.Delay(500, ct);
            }
        }
        _stream = _tcp.GetStream();

        _readerCts = new CancellationTokenSource();
        var token = _readerCts.Token;
        _readerTask = Task.Run(() => ReaderLoopAsync(token));

        // Stream config (type 0x04).
        var payload = new byte[8];
        BitConverter.GetBytes((ushort)_width).CopyTo(payload, 0);
        BitConverter.GetBytes((ushort)_height).CopyTo(payload, 2);
        payload[4] = 0;
        payload[5] = (byte)_fps;
        await SendAsync(0x04, payload, 0);
    }

    /// <summary>
    /// Splash handover (Mac fork, Dec 2-4, 2026): the logo splash and the
    /// live encoder produce different H.264 parameter sets, and the bridge
    /// drops a connection where live frames follow splash frames, so the
    /// live stream takes over on a fresh connection. NO quit command is
    /// sent here: the bridge treats QUIT as end-of-session and shuts
    /// itself down, which is what killed every Mac session about a second
    /// after the handover before the Dec 4 fix. A plain close ends only
    /// this connection; the bridge process keeps running for the live one.
    /// QUIT is sent only by StopAsync, the final shutdown path.
    /// </summary>
    private async Task ReconnectAsync()
    {
        _readerCts?.Cancel();
        var oldStream = _stream;
        _stream = null;
        try { oldStream?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _tcp = null;
        if (_readerTask != null)
        {
            try { await Task.WhenAny(_readerTask, Task.Delay(1000)); } catch { }
            _readerTask = null;
        }
        await OpenSocketAsync();
    }

    // Which clip the next pump plays in its splash phase: the logo
    // on an ordinary start, the switching card on a source-switch
    // restart (the Mac's --switching launch, eyepiece.py). Set via
    // UseSwitchingSplash; consumed — and reset to Logo — by the
    // PumpAsync that follows, so a stale choice can never leak into
    // a later session.
    public enum SplashClip { Logo, Switching }
    private SplashClip _nextSplash = SplashClip.Logo;
    public void UseSwitchingSplash() => _nextSplash = SplashClip.Switching;

    // The splash hands over at the first live keyframe, with no
    // minimum hold — the current Mac behavior on its x264 path
    // (CORE-NOTES item 21), aligned Dec 12, 2026 (parity review
    // item 3). The five-second minimum this replaces was the
    // retired sckenc path's rule (owner, Dec 4, 2026); on a warm
    // source switch the Mac's handover lands in ~0.25 s. When no
    // keyframe is at hand the handover waits at most ~2 s past the
    // (zero) minimum before taking the next frame regardless.
    private const double SplashMinS = 0.0;

    /// <summary>
    /// Reads ffmpeg's raw H.264 stdout and forwards access units to the
    /// bridge. While the encoder warms up, the splash clip plays
    /// on its own connection (the Mac design): live AUs are dropped in
    /// favour of splash AUs until the first live keyframe, then the
    /// stream takes over on a fresh connection (see ReconnectAsync), and
    /// a startup gate holds the frames behind the handover keyframe
    /// until the bridge acks a shown frame — proof its decoder is
    /// actually consuming — or 3 s pass. Without a splash clip in the
    /// engine folder this is the plain pump it always was.
    /// </summary>
    public async Task PumpAsync(Stream ffmpegStdout, CancellationToken ct)
    {
        var q = new ByteQueue();
        var chunk = new byte[262144];

        var splashChoice = _nextSplash;
        _nextSplash = SplashClip.Logo;
        var (splashAus, splashIsSwitching) = LoadSplashAus(splashChoice);
        bool splashOn = splashAus is { Length: > 0 };
        // With no splash clip there is no handover to wait for: live
        // frames can flow from the first AU, so the takeover — and
        // the engine's DL-007 clock — starts with the pump.
        if (!splashOn) LiveTakeover?.Invoke();
        int splashIdx = 0;
        var splashT0 = DateTime.UtcNow;
        bool gateArmed = false;
        long gateAcks = 0;
        var gateDeadline = DateTime.MinValue;
        var ready = new List<byte[]>();

        void SendSplashAu()
        {
            if (splashAus == null) return;
            if (splashIdx == 0)
                Log?.Invoke(splashIsSwitching
                    ? "splash: showing the switching card while capture starts"
                    : "splash: showing the DayLink logo while capture starts");
            // Once the clip is exhausted, hold its last frame rather
            // than looping back to an empty progress bar (Mac rule).
            Emit(splashAus[Math.Min(splashIdx, splashAus.Length - 1)], isLive: false);
            splashIdx++;
        }

        async Task HandleLiveAuAsync(byte[] au)
        {
            // Startup gate (Mac, Dec 4, 2026): after the handover, hold
            // live frames until the bridge acks one on the new
            // connection, or the deadline passes. The ungated start
            // flooded a still-initializing decoder (field log: decode
            // queue overflows, 250 frames dropped in the first seconds).
            if (gateArmed)
            {
                if (_acks > gateAcks || DateTime.UtcNow >= gateDeadline)
                    gateArmed = false;
                else
                    return; // dropped; the decoder is not consuming yet
            }
            if (splashOn)
            {
                double held = (DateTime.UtcNow - splashT0).TotalSeconds;
                if (held < SplashMinS || (!IsKeyframe(au) && held < SplashMinS + 2.0))
                {
                    // Before the handover — the splash's (zero)
                    // minimum hold has not passed, or it has and this
                    // AU is not the keyframe being waited for: this
                    // live AU is dropped and the splash takes its
                    // slot, so the clip keeps animating at frame pace.
                    SendSplashAu();
                    return;
                }
                splashOn = false;
                await ReconnectAsync();
                // The live takeover (Mac DL-007 arming point): live
                // frames can flow from here, so the engine's
                // no-live-frames clock starts now.
                LiveTakeover?.Invoke();
                gateAcks = _acks;
                gateDeadline = DateTime.UtcNow.AddSeconds(3);
                gateArmed = true;
                Log?.Invoke("splash off — live frames are flowing");
            }
            Emit(au, isLive: true);
        }

        async Task DrainReadyAsync(bool flushTail)
        {
            ready.Clear();
            ExtractAus(q, flushTail, ready);
            foreach (var au in ready) await HandleLiveAuAsync(au);
        }

        var readTask = ffmpegStdout.ReadAsync(chunk, 0, chunk.Length, ct);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // While the splash is up, wake every frame interval to
                // send the next logo AU. Otherwise, if a partial AU is
                // buffered, give ffmpeg 2 ms to deliver the rest; a
                // quiet pipe means the AU is complete (same rule as
                // eyepiece.py).
                var timeout = splashOn
                    ? Task.Delay(TimeSpan.FromSeconds(1.0 / Math.Max(_fps, 1)), ct)
                    : q.Count > 64 ? Task.Delay(2, ct) : Task.Delay(Timeout.Infinite, ct);
                var done = await Task.WhenAny(readTask, timeout);
                if (done == readTask)
                {
                    int n = await readTask;
                    if (n == 0) break; // ffmpeg ended
                    q.Append(chunk.AsSpan(0, n));
                    readTask = ffmpegStdout.ReadAsync(chunk, 0, chunk.Length, ct);
                    if (splashOn || gateArmed) await DrainReadyAsync(flushTail: false);
                    else SendCompleteAus(q, flushTail: false);
                }
                else if (splashOn)
                {
                    SendSplashAu();
                    if (q.Count > 0) await DrainReadyAsync(flushTail: true);
                }
                else if (gateArmed)
                {
                    if (q.Count > 0) await DrainReadyAsync(flushTail: true);
                }
                else
                {
                    SendCompleteAus(q, flushTail: true);
                }
                MaybeReportStats();
            }
        }
        catch (OperationCanceledException) { }
        if (q.Count > 0)
        {
            if (splashOn || gateArmed) await DrainReadyAsync(flushTail: true);
            else SendCompleteAus(q, flushTail: true);
        }
    }

    /// <summary>
    /// The pre-rendered splash clip, split into access units on AUD
    /// markers, each AU prefixed with its AUD — the Mac fork's split
    /// exactly. The logo (engine\splash.h264, the same file the Mac
    /// ships) is the ordinary clip; a source switch asks for the
    /// switching card (engine\splash-switching.h264) and falls back
    /// to the logo when the card is not in the engine folder — the
    /// Mac's own fallback rule in eyepiece.py. Returns null (and
    /// false) when no clip is available.
    /// </summary>
    private (byte[][]? Aus, bool IsSwitching) LoadSplashAus(SplashClip choice)
    {
        try
        {
            bool switching = choice == SplashClip.Switching;
            var file = Path.Combine(_tools.EngineDir, switching ? "splash-switching.h264" : "splash.h264");
            if (switching && !File.Exists(file))
            {
                switching = false;
                file = Path.Combine(_tools.EngineDir, "splash.h264");
            }
            if (!File.Exists(file)) return (null, false);
            var raw = File.ReadAllBytes(file);
            var aus = new List<byte[]>();
            int pos = IndexOf(raw, Aud, 0);
            while (pos >= 0)
            {
                int contentStart = pos + Aud.Length;
                int next = IndexOf(raw, Aud, contentStart);
                int contentEnd = next < 0 ? raw.Length : next;
                if (contentEnd > contentStart)
                {
                    var au = new byte[Aud.Length + (contentEnd - contentStart)];
                    Aud.CopyTo(au, 0);
                    Array.Copy(raw, contentStart, au, Aud.Length, contentEnd - contentStart);
                    aus.Add(au);
                }
                pos = next;
            }
            return aus.Count > 0 ? (aus.ToArray(), switching) : (null, false);
        }
        catch { return (null, false); }
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int from)
    {
        for (int i = Math.Max(0, from); i + needle.Length <= haystack.Length; i++)
        {
            bool hit = true;
            for (int j = 0; j < needle.Length; j++)
                if (haystack[i + j] != needle[j]) { hit = false; break; }
            if (hit) return i;
        }
        return -1;
    }

    /// <summary>
    /// ExtractAus mirrors SendCompleteAus, but copies the completed AUs
    /// into a list instead of emitting them, so the splash phase can
    /// decide per AU (drop for a logo frame, hand over, gate). Used only
    /// while the splash or the startup gate is active; the steady-state
    /// path keeps the zero-copy SendCompleteAus.
    /// </summary>
    private void ExtractAus(ByteQueue q, bool flushTail, List<byte[]> sink)
    {
        while (true)
        {
            int start = q.IndexOf(Aud, 0);
            if (start < 0)
            {
                if (flushTail) { q.Clear(); return; }
                if (q.Count > (1 << 20)) q.Clear(); // no AUD in over 1 MB: not our stream, drop it
                return;
            }
            int next = q.IndexOf(Aud, start + Aud.Length);
            if (next < 0)
            {
                if (!flushTail) { if (start > 0) q.Drop(start); return; }
                sink.Add(q.Span.Slice(start).ToArray());
                q.Clear();
                return;
            }
            sink.Add(q.Span.Slice(start, next - start).ToArray());
            q.Drop(next);
        }
    }

    private void SendCompleteAus(ByteQueue q, bool flushTail)
    {
        while (true)
        {
            int start = q.IndexOf(Aud, 0);
            if (start < 0)
            {
                if (flushTail) { q.Clear(); return; }
                if (q.Count > (1 << 20)) q.Clear(); // no AUD in over 1 MB: not our stream, drop it
                return;
            }
            int next = q.IndexOf(Aud, start + Aud.Length);
            if (next < 0)
            {
                if (!flushTail) { if (start > 0) q.Drop(start); return; }
                Emit(q.Span.Slice(start), isLive: true);
                q.Clear();
                return;
            }
            Emit(q.Span.Slice(start, next - start), isLive: true);
            q.Drop(next);
        }
    }

    private void Emit(ReadOnlySpan<byte> au, bool isLive)
    {
        var stream = _stream;
        if (stream == null || au.Length == 0) return;
        bool key = IsKeyframe(au);
        Interlocked.Increment(ref _sentAus);
        if (isLive) Interlocked.Increment(ref _liveSentAus);
        long pts = (long)(Stopwatch.GetTimestamp() * 1_000_000.0 / Stopwatch.Frequency);
        lock (_sentAtMs)
        {
            _sentAtMs[pts] = NowMs();
            if (isLive) _livePts.Add(pts);
            PruneSentAt();
        }
        // One pooled buffer, one write: 8-byte header + 12-byte prefix + AU.
        int total = 8 + 12 + au.Length;
        var buf = ArrayPool<byte>.Shared.Rent(total);
        try
        {
            buf[0] = (byte)'E'; buf[1] = (byte)'P'; buf[2] = 0x01; buf[3] = (byte)(key ? 1 : 0);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), (uint)(12 + au.Length));
            BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(8), pts);
            buf[16] = 0; buf[17] = 0; buf[18] = 0; buf[19] = 0;
            au.CopyTo(buf.AsSpan(20));
            stream.Write(buf, 0, total);
        }
        catch { /* socket closing */ }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    private void PruneSentAt()
    {
        if (_sentAtMs.Count <= 2000) return;
        double cutoff = NowMs() - 5000;
        var dead = _sentAtMs.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList();
        foreach (var k in dead) { _sentAtMs.Remove(k); _livePts.Remove(k); }
        if (_sentAtMs.Count > 4000) { _sentAtMs.Clear(); _livePts.Clear(); }
    }

    private static bool IsKeyframe(ReadOnlySpan<byte> au)
    {
        // Keyframe AUs carry SPS/PPS/IDR at the front; only scan the head.
        int limit = Math.Min(au.Length - 4, 512);
        for (int i = 0; i < limit; i++)
        {
            if (au[i] == 0 && au[i + 1] == 0)
            {
                if (au[i + 2] == 1 && (au[i + 3] & 0x1F) == 5) return true;
                if (au[i + 2] == 0 && i + 4 < au.Length && au[i + 3] == 1 && (au[i + 4] & 0x1F) == 5) return true;
            }
        }
        return false;
    }

    private async Task SendAsync(byte type, byte[] payload, int flags)
    {
        var stream = _stream ?? throw new InvalidOperationException("Not connected.");
        var header = new byte[8];
        header[0] = (byte)'E'; header[1] = (byte)'P'; header[2] = type; header[3] = (byte)flags;
        BitConverter.GetBytes((uint)payload.Length).CopyTo(header, 4);
        await stream.WriteAsync(header, 0, header.Length);
        if (payload.Length > 0) await stream.WriteAsync(payload, 0, payload.Length);
    }

    private async Task ReaderLoopAsync(CancellationToken ct)
    {
        var q = new ByteQueue();
        var chunk = new byte[65536];
        try
        {
            while (!ct.IsCancellationRequested && _stream != null)
            {
                int n = await _stream.ReadAsync(chunk, 0, chunk.Length, ct);
                if (n == 0) return;
                q.Append(chunk.AsSpan(0, n));
                DrainQueue(q);
            }
        }
        catch { /* closing */ }
    }

    // Synchronous on purpose: the queue's Span is a ref struct, which C# 12
    // does not allow as a local inside an async method. All span handling
    // stays in this helper; the async reader loop only appends and calls it.
    private void DrainQueue(ByteQueue q)
    {
        while (q.Count >= 8)
        {
            var s = q.Span;
            byte t = s[2];
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(4, 4));
            if (len > (1 << 24)) { q.Clear(); break; } // corrupt length: drop and resync
            if (q.Count < 8 + (int)len) break;
            var payload = s.Slice(8, (int)len).ToArray();
            q.Drop(8 + (int)len);
            HandleMessage(t, payload);
        }
    }

    private void HandleMessage(byte type, byte[] p)
    {
        switch (type)
        {
            case 0x85 when p.Length >= 12:
            {
                var s = p.AsSpan();
                uint ver = BinaryPrimitives.ReadUInt32LittleEndian(s);
                ushort fw = BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(4));
                ushort fh = BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(6));
                byte dec = p[8];
                string decName = dec < 3 ? new[] { "none", "software", "hardware" }[dec] : dec.ToString();
                InfoReceived?.Invoke($"proto v{ver}, fb {fw}x{fh}, decoder={decName}");
                break;
            }
            case 0x83:
            {
                var text = System.Text.Encoding.UTF8.GetString(p).Trim();
                // Log hygiene (Mac parity, Dec 4, 2026): the bridge
                // forwards the goggles' display-driver debug output.
                // It is voluminous — most of a two-minute Mac session
                // log was driver lines — and it is not DayLink signal,
                // so it stays out of the app/session log. The full
                // record remains in the bridge's own log on the goggles.
                if (text.Contains("DUSS") || text.Contains("DISPSRVW")
                    || text.Contains("vsi_dec_picture") || text.Contains("recycle_fb vop"))
                    break;
                Log?.Invoke("Bridge: " + text);
                break;
            }
            case 0x84 when p.Length >= 40:
            {
                var s = p.AsSpan();
                long pts = BinaryPrimitives.ReadInt64LittleEndian(s);
                long trecv = BinaryPrimitives.ReadInt64LittleEndian(s.Slice(8));
                long tshown = BinaryPrimitives.ReadInt64LittleEndian(s.Slice(16));
                uint decUs = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(24));
                _lastQ = (int)BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(32));
                _lastDrop = (int)BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(36));
                _shownSinceLast++;
                _acks++;
                AddSample(_decodeUs, decUs);
                AddSample(_recvToShownMs, (tshown - trecv) / 1000.0);
                bool firstLiveAck = false;
                lock (_sentAtMs)
                {
                    if (_sentAtMs.TryGetValue(pts, out var t0)) { AddSample(_rtt, NowMs() - t0); _sentAtMs.Remove(pts); }
                    // Truthful-status check (Dec 6 reconstruction): this
                    // ack confirms a LIVE frame only when its pts belongs
                    // to a live AU. Splash acks never match — their pts
                    // were never registered as live — so the splash can
                    // no longer promote a session on its own.
                    if (!_liveConfirmed && _livePts.Remove(pts))
                    {
                        _liveConfirmed = true;
                        firstLiveAck = true;
                    }
                }
                if (firstLiveAck) LiveFramesConfirmed?.Invoke();
                break;
            }
        }
    }

    // Stats samples live only until the next 3 s report; cap them anyway so
    // a flood of acks can never grow memory inside a window.
    private static void AddSample(List<double> xs, double v)
    {
        xs.Add(v);
        if (xs.Count > 900) xs.RemoveAt(0);
    }

    private void MaybeReportStats()
    {
        var now = DateTime.UtcNow;
        double el = (now - _lastStatsAt).TotalSeconds;
        if (el < 3) return;
        _lastStatsAt = now;
        var stats = new StreamStats(
            ShownFps: _shownSinceLast / el,
            RttMedianMs: Median(_rtt),
            RecvToShownMs: Median(_recvToShownMs),
            DecodeMs: Median(_decodeUs) / 1000.0,
            Queue: _lastQ,
            Drop: _lastDrop);
        _shownSinceLast = 0;
        _rtt.Clear(); _decodeUs.Clear(); _recvToShownMs.Clear();
        StatsUpdated?.Invoke(stats);
    }

    private static double Median(List<double> xs) =>
        xs.Count == 0 ? 0 : xs.OrderBy(x => x).ElementAt(xs.Count / 2);

    private static double NowMs() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    public async Task StopAsync()
    {
        try { if (_stream != null) await SendAsync(0x03, new byte[] { 2 }, 0); } catch { }
        _readerCts?.Cancel();
        _stream?.Dispose();
        _tcp?.Dispose();
        if (_bridgeProcess != null)
        {
            await Task.Delay(500);
            // Short timeout, and the throw is contained (audit
            // Finding 10): a hung adb must not freeze Stop for 30 s
            // or throw out of it and strand the rest of the cleanup.
            try { await _tools.RunAsync("adb", $"-s {_serial} shell \"pkill -f {BridgePath}; true\"", timeoutMs: 5000); }
            catch { /* the bridge process kill below still applies */ }
            try { if (!_bridgeProcess.HasExited) _bridgeProcess.Kill(); } catch { }
            _bridgeProcess = null;
        }
        // The forward belongs to this session; leaving it up keeps a
        // listener pointed at the goggles after everything else has
        // stopped, and a stale one breaks the next Connect
        // (audit Finding 6).
        await RemoveForwardAsync();
    }

    public void Dispose() => _ = StopAsync();

    /// <summary>
    /// A byte buffer with a head offset: appends and front-drops are O(1)
    /// amortized, compaction happens only when the tail runs out of room.
    /// Replaces the List-of-byte pattern whose RemoveRange(0, n) memmoves
    /// the whole remainder for every access unit.
    /// </summary>
    private sealed class ByteQueue
    {
        private byte[] _buf = new byte[1 << 16];
        private int _head;

        public int Count { get; private set; }
        public ReadOnlySpan<byte> Span => _buf.AsSpan(_head, Count);

        public void Append(ReadOnlySpan<byte> data)
        {
            Ensure(Count + data.Length);
            data.CopyTo(_buf.AsSpan(_head + Count));
            Count += data.Length;
        }

        private void Ensure(int total)
        {
            if (_head + total <= _buf.Length) return;
            if (total <= _buf.Length)
            {
                Array.Copy(_buf, _head, _buf, 0, Count);
                _head = 0;
                return;
            }
            var nb = new byte[Math.Max(_buf.Length * 2, total)];
            Array.Copy(_buf, _head, nb, 0, Count);
            _buf = nb;
            _head = 0;
        }

        public int IndexOf(byte[] needle, int from)
        {
            var s = Span;
            for (int i = Math.Max(0, from); i + needle.Length <= s.Length; i++)
                if (s.Slice(i, needle.Length).SequenceEqual(needle)) return i;
            return -1;
        }

        public void Drop(int n)
        {
            _head += n;
            Count -= n;
            if (Count == 0) _head = 0;
        }

        public void Clear() { _head = 0; Count = 0; }
    }
}

// UniqueFps is filled in by GogglesEngine, not here: it needs
// ffmpeg's dup counter, which lives on the sender the engine owns.
// Null means no honest value for that interval (no progress data
// yet) — the tile shows "—" rather than a guess.
public sealed record StreamStats(double ShownFps, double RttMedianMs, double RecvToShownMs, double DecodeMs, int Queue, int Drop, double? UniqueFps = null);
