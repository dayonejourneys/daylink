using System.Diagnostics;
using DayLink.Windows.Engine;

namespace DayLink.WinUI.Vf;

/// <summary>
/// One Virtual Flight session at the app layer: the VfSender
/// (protocol + handshake + heartbeat) fed by the engine library's
/// FfmpegSender (the same capture/encode the Goggles 3 path uses —
/// DESIGN.md section 4.4: that side "already produces H.264 and is
/// reusable as-is"). This class is the Windows counterpart of
/// vf_sender.py's _run_real wiring: sender on its own threads, an
/// encoder pump feeding it access units, a periodic send-side
/// stats line, and plain-language state for the window.
///
/// State surface mirrors what MainWindow reads from the Goggles 3
/// engine (State / Detail / Log / StateChanged), so the window's
/// RefreshUi rules drive both paths the same way. The mapping to
/// the window's states happens in MainWindow: Connecting and
/// WaitingForVf both present as the engine's Connecting (the
/// headline carries the difference), Streaming as Streaming,
/// Failed as Failed, Disconnected as Disconnected.
///
/// Readiness wording is send-side honest (DESIGN.md section 4.3):
/// this path has no frame-shown feedback of any kind, so the
/// streaming Detail says the video is being SENT and that the link
/// cannot confirm the picture in the goggles. The window's stat
/// tiles (Shown / RTT / Decode / Queue — bridge-ack concepts from
/// the Goggles 3 path) are never fed from here; the send-side
/// numbers live in the session log's stats lines, in the Python
/// sender's format.
///
/// Divergences from the Mac/Python arrangement, on record:
/// * The encoder is ffmpeg via FfmpegSender, not sckenc, so the
///   keyframe policy differs in mechanism: FfmpegSender's GOP is
///   its fixed 2 s (fps × 2) rather than the Mac sender's
///   dense-start 0.5 s → 3 s steady GOP. Forcing a keyframe after
///   an oversized-frame drop still means relaunching the encoder
///   (a fresh ffmpeg starts on an IDR), rate-limited to one
///   relaunch per second — the Python pump's exact policy, with
///   ffmpeg in sckenc's place. Bitrate follows FfmpegSender's
///   rule (fps × 400 kbit/s hardware): 24 Mbit/s at 60 fps,
///   matching DESIGN.md 1.5's documented Windows profile; at
///   100 fps it yields 40 Mbit/s where the design documents 32 —
///   the 56 KB drop-and-rekey guard is the protection either way,
///   and the difference is recorded here rather than hidden.
/// * Frame rate is clamped to 100 fps (the Goggles 2 family's
///   documented maximum, DESIGN.md 1.5/4.3); a 120 fps pick runs
///   at 100 with a plain line in the log saying so.
/// </summary>
public sealed class VfSession
{
    public const string RestingDetail = "Goggles not connected. Plug in, power on, tap Connect.";

    public event Action<string>? Log;
    public event Action? StateChanged;

    private readonly object _lock = new();
    private VfSessionState _state = VfSessionState.Disconnected;
    private string _detail = RestingDetail;

    public VfSessionState State { get { lock (_lock) return _state; } }
    public string Detail { get { lock (_lock) return _detail; } }

    /// <summary>'goggles2' / 'integra', from the probe's identity answer.</summary>
    public string Model { get; private set; } = "";
    /// <summary>The raw identity string the goggles answered with.</summary>
    public string Identity { get; private set; } = "";
    public string ModelDisplay => Model == "integra" ? "Integra" : "Goggles 2";
    public int FrameRate { get; private set; }
    public int BitrateMbit { get; private set; }

    private readonly ToolRunner _tools = new();
    private VfSender? _sender;
    private FfmpegSender? _capture;
    private Process? _ffmpeg;
    private string? _rememberedEncoder;
    private CancellationTokenSource? _pumpCts;
    private Task? _pumpTask;
    private Task? _statsTask;
    private bool _appMode;
    private string _appName = "";
    private long _lastRestartTicks;
    private volatile bool _stopping;
    private CancellationTokenSource? _sessionCts;

    /// <summary>
    /// Start a session on an already-claimed device (the probe in
    /// MainWindow ran first and reported Found with this model and
    /// identity). Returns false when the device cannot be opened
    /// after all — the caller falls back to the Goggles 3 flow,
    /// which produces its own not-found words if nothing is there.
    /// </summary>
    public bool Start(string model, string identity, bool appMode, string appName, int fps)
    {
        Model = model;
        Identity = identity;
        _appMode = appMode;
        _appName = appName;
        if (fps > 100)
        {
            Log?.Invoke("virtual flight: Goggles 2 and Integra top out at 100 fps — sending at 100 fps.");
            fps = 100;
        }
        FrameRate = fps;
        BitrateMbit = FfmpegSender.KbitFor(fps, "h264_qsv") / 1000; // the hardware rule; corrected when the encoder is proven
        _stopping = false;
        _sessionCts = new CancellationTokenSource();

        WinUsbVfTransport transport;
        try
        {
            transport = WinUsbVfTransport.OpenFirst();
        }
        catch (WinUsbVfTransport.VfDeviceNotFoundException e)
        {
            Log?.Invoke($"virtual flight: the claimed device could not be opened again ({e.Message})");
            return false;
        }

        SetState(VfSessionState.Connecting, $"Connecting to your {ModelDisplay}…");
        var sender = new VfSender(transport, log: line => Log?.Invoke(line));
        _sender = sender;
        sender.StateChanged += OnSenderState;
        sender.Start();
        return true;
    }

    private void OnSenderState(VfSenderState state)
    {
        if (_stopping) return;
        switch (state)
        {
            case VfSenderState.WaitingForVf:
                SetState(VfSessionState.WaitingForVf,
                    "Virtual Flight isn't open yet. On the goggles, open More → DJI Virtual Flight "
                    + "and leave it on that screen — DayLink starts on its own when it appears.");
                break;
            case VfSenderState.Streaming:
                SetState(VfSessionState.Streaming,
                    $"Streaming to your {ModelDisplay} — sending only; this link can't confirm what's shown in the goggles.");
                StartCapture();
                StartStatsLoop();
                break;
            case VfSenderState.Disconnected:
                // Heartbeats stopped being answered (DESIGN.md
                // 1.4): the session is dead. No auto-reconnect —
                // the user taps Connect again (Brock's decision).
                try { _sessionCts?.Cancel(); } catch { }
                StopCapture();
                SetState(VfSessionState.Failed,
                    "The goggles stopped answering, so the session ended. Check the cable, then tap Connect to try again.");
                break;
        }
    }

    // ------------------------------------------------------------------
    // Capture pump: ffmpeg stdout → access units → the sender
    // ------------------------------------------------------------------

    private void StartCapture()
    {
        _pumpCts = new CancellationTokenSource();
        var ct = _pumpCts.Token;
        _pumpTask = Task.Run(() => PumpLoop(ct), ct);
    }

    private void StopCapture()
    {
        try { _pumpCts?.Cancel(); } catch { }
        var ffmpeg = _ffmpeg;
        _ffmpeg = null;
        if (ffmpeg is not null)
        {
            try { if (!ffmpeg.HasExited) ffmpeg.Kill(); } catch { }
            ffmpeg.Dispose();
        }
    }

    /// <summary>
    /// Launch (or relaunch) ffmpeg for the current source. The
    /// first launch proves the encoder on the real capture and
    /// remembers the winner; relaunches seed that winner as a hint
    /// that is still test-run first — the engine's own remembered-
    /// encoder pattern (FfmpegSender.SeedEncoderHint). Throws the
    /// engine's user-facing exceptions (WindowNotFoundException,
    /// the no-encoder InvalidOperationException) for the pump to
    /// land on Failed verbatim.
    /// </summary>
    private async Task<Process> LaunchCaptureAsync()
    {
        var capture = new FfmpegSender(_tools);
        capture.Log += line => Log?.Invoke(line);
        _capture = capture;
        string appName = _appMode ? _appName : "";
        if (_rememberedEncoder is null)
        {
            string encoder = await capture.ProveEncoderAsync(appName, FrameRate);
            _rememberedEncoder = encoder;
            BitrateMbit = FfmpegSender.KbitFor(FrameRate, encoder) / 1000;
        }
        else
        {
            capture.SeedEncoderHint(_rememberedEncoder);
        }
        return await capture.StartAsync(appName, FrameRate);
    }

    private async Task PumpLoop(CancellationToken ct)
    {
        var splitter = new AuSplitter();
        try
        {
            _ffmpeg = await LaunchCaptureAsync();
            var stream = _ffmpeg.StandardOutput.BaseStream;
            var buffer = new byte[262144];
            while (!ct.IsCancellationRequested)
            {
                int read;
                try { read = await stream.ReadAsync(buffer, 0, buffer.Length, ct); }
                catch (OperationCanceledException) { return; }
                if (read == 0)
                {
                    // ffmpeg ended without being asked: the
                    // capture/encoder died (the Python sender's
                    // pump.dead case). The session ends, plainly.
                    if (!ct.IsCancellationRequested && !_stopping)
                    {
                        Log?.Invoke("virtual flight: the capture/encoder stopped — session ended");
                        StopSender();
                        SetState(VfSessionState.Failed,
                            "The video capture stopped, so the session ended. Tap Connect to try again.");
                    }
                    return;
                }
                foreach (byte[] au in splitter.Feed(buffer, read))
                {
                    if (_sender is null) return;
                    var result = _sender.SendFrame(au);
                    if (result == VfSendResult.DroppedNeedsKeyframe)
                    {
                        // Force a fresh keyframe the only way
                        // ffmpeg allows: relaunch it (a fresh
                        // process starts on an IDR). Rate-limited
                        // to one relaunch per second — the Python
                        // pump's policy (its last_restart starts at
                        // zero, so the first drop always relaunches).
                        long now = Stopwatch.GetTimestamp();
                        double sinceRestart = _lastRestartTicks == 0
                            ? double.MaxValue
                            : Stopwatch.GetElapsedTime(_lastRestartTicks, now).TotalSeconds;
                        if (sinceRestart >= 1.0)
                        {
                            _lastRestartTicks = now;
                            var old = _ffmpeg;
                            _ffmpeg = await LaunchCaptureAsync();
                            if (old is not null)
                            {
                                try { if (!old.HasExited) old.Kill(); } catch { }
                                old.Dispose();
                            }
                            stream = _ffmpeg.StandardOutput.BaseStream;
                            splitter = new AuSplitter();
                            break; // remaining AUs belonged to the old process
                        }
                    }
                }
            }
        }
        catch (WindowNotFoundException e)
        {
            if (!ct.IsCancellationRequested && !_stopping)
            {
                StopSender();
                SetState(VfSessionState.Failed, e.Message);
            }
        }
        catch (InvalidOperationException e)
        {
            // FfmpegSender's no-encoder failure; its message is
            // user-facing by design.
            if (!ct.IsCancellationRequested && !_stopping)
            {
                StopSender();
                SetState(VfSessionState.Failed, e.Message);
            }
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested && !_stopping)
            {
                Log?.Invoke($"virtual flight: the capture pump stopped unexpectedly ({e.Message})");
                StopSender();
                SetState(VfSessionState.Failed,
                    "The video capture stopped, so the session ended. Tap Connect to try again.");
            }
        }
    }

    private void StopSender()
    {
        var sender = _sender;
        _sender = null;
        if (sender is not null)
        {
            sender.StateChanged -= OnSenderState;
            try { sender.Stop(); } catch { }
        }
    }

    // ------------------------------------------------------------------
    // Stats line: the Python sender's format and cadence (3 s),
    // send-side only (DESIGN.md 4.3).
    // ------------------------------------------------------------------

    private void StartStatsLoop()
    {
        // The session token, not the pump's: a source switch
        // restarts the pump (cancelling its token) and must not
        // take the stats line down with it.
        var ct = _sessionCts?.Token ?? CancellationToken.None;
        _statsTask = Task.Run(async () =>
        {
            long lastFrames = 0;
            var last = Stopwatch.GetTimestamp();
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(3000, ct); } catch { return; }
                var sender = _sender;
                if (sender is null) return;
                var stats = sender.Stats;
                double elapsed = Stopwatch.GetElapsedTime(last).TotalSeconds;
                long window = stats.FramesSent - lastFrames;
                lastFrames = stats.FramesSent;
                last = Stopwatch.GetTimestamp();
                int fps = elapsed > 0 ? (int)Math.Round(window / elapsed) : 0;
                string rtt = stats.LastHeartbeatRttMs is double ms ? $"{ms:F0}" : "0";
                string state = sender.State switch
                {
                    VfSenderState.WaitingForVf => "waiting_for_vf",
                    VfSenderState.Streaming => "streaming",
                    VfSenderState.Connecting => "connecting",
                    VfSenderState.Disconnected => "disconnected",
                    VfSenderState.Stopped => "stopped",
                    _ => "idle",
                };
                Log?.Invoke(
                    $"sent {window} AU in {elapsed:F0} s | total {stats.FramesSent} AU | "
                    + $"fps sent {fps} | drop oversize {stats.FramesDroppedOversize} | "
                    + $"heartbeat rtt {rtt} ms | heartbeats "
                    + $"{stats.HeartbeatsAnswered}/{stats.HeartbeatsSent} answered | state {state}");
            }
        }, ct);
    }

    // ------------------------------------------------------------------
    // Stop / switch / shutdown
    // ------------------------------------------------------------------

    /// <summary>
    /// Switch the captured source mid-session (the window's live
    /// switch): only the capture restarts; the USB session and its
    /// heartbeats carry on — the Mac's applySourcePick semantics.
    /// </summary>
    public void SwitchSource(bool appMode, string appName)
    {
        _appMode = appMode;
        _appName = appName;
        if (State != VfSessionState.Streaming || _sender is null) return;
        Log?.Invoke("virtual flight: switching the stream's source — the goggles stay connected.");
        StopCapture();
        StartCapture();
    }

    /// <summary>End the session (DESIGN.md 1.6): stop the capture,
    /// stop heartbeats, release the transport. No teardown message
    /// exists on this path, and nothing was written to the goggles.</summary>
    public Task StopAsync()
    {
        _stopping = true;
        try { _sessionCts?.Cancel(); } catch { }
        StopCapture();
        StopSender();
        SetState(VfSessionState.Disconnected, RestingDetail);
        return Task.CompletedTask;
    }

    public Task ShutdownAsync() => StopAsync();

    private void SetState(VfSessionState state, string detail)
    {
        lock (_lock)
        {
            _state = state;
            _detail = detail;
        }
        StateChanged?.Invoke();
    }

    // ------------------------------------------------------------------
    // Access-unit splitter: ffmpeg's stdout is a raw Annex B stream
    // whose access units are delimited by AUD NAL units (FfmpegSender
    // runs -bsf:v h264_metadata=aud=insert). The split rule is
    // EyepieceClient's: an AU runs from one AUD marker to the next,
    // AUD included at its head. A runaway buffer with no AUD in it
    // is not our stream and is dropped (EyepieceClient's 1 MB rule).
    // ------------------------------------------------------------------

    private sealed class AuSplitter
    {
        private static readonly byte[] Aud = { 0, 0, 0, 1, 9 };
        private readonly List<byte> _buffer = new();

        public List<byte[]> Feed(byte[] data, int count)
        {
            var aus = new List<byte[]>();
            for (int i = 0; i < count; i++) _buffer.Add(data[i]);
            while (true)
            {
                int start = IndexOf(_buffer, Aud, 0);
                if (start < 0)
                {
                    if (_buffer.Count > (1 << 20)) _buffer.Clear();
                    return aus;
                }
                int next = IndexOf(_buffer, Aud, start + Aud.Length);
                if (next < 0)
                {
                    if (start > 0) _buffer.RemoveRange(0, start);
                    return aus;
                }
                aus.Add(_buffer.GetRange(start, next - start).ToArray());
                _buffer.RemoveRange(0, next);
            }
        }

        private static int IndexOf(List<byte> haystack, byte[] needle, int from)
        {
            for (int i = Math.Max(0, from); i + needle.Length <= haystack.Count; i++)
            {
                bool hit = true;
                for (int j = 0; j < needle.Length; j++)
                    if (haystack[i + j] != needle[j]) { hit = false; break; }
                if (hit) return i;
            }
            return -1;
        }
    }
}

public enum VfSessionState
{
    Idle,
    Connecting,
    WaitingForVf,
    Streaming,
    Failed,
    Disconnected,
}
