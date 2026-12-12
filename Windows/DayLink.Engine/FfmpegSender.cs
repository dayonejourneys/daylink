using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DayLink.Windows.Engine;

/// <summary>
/// The window-capture failure, kept apart from encoder failure
/// (parity review, Dec 12, 2026, item 1): a picked window that has
/// closed or changed its name is not a graphics-driver problem, and
/// the session must say so. Thrown by FfmpegSender before any
/// encoder is tried (the pick no longer resolves to a live window)
/// or from the candidate loop (ffmpeg itself reported the window
/// missing mid-start). The message is user-facing: GogglesEngine
/// lands it on Failed verbatim.
/// </summary>
public sealed class WindowNotFoundException : Exception
{
    public WindowNotFoundException(string pickedName)
        : base($"The window for \"{pickedName}\" could not be found — it may have closed or changed its name. Pick the window again, then tap Connect.")
    {
    }
}

/// <summary>
/// Builds and runs the ffmpeg sender: Windows capture -> scale/pad to
/// 1920x1080 -> hardware H.264 (NVENC, then AMF, then QuickSync, then
/// libx264) -> raw Annex B H.264 with AUD delimiters on stdout, which
/// EyepieceClient forwards to the goggles.
///
/// Mirrors the ffmpeg path in eyepiece.py: constant frame rate output
/// (repeat frames when the source is idle), High profile, no B-frames,
/// GOP = 2 seconds, bufsize = bitrate/4, flush every packet.
///
/// Encoder choice is proven, not assumed (see
/// windows-parity/ENCODER-SELFTEST-DESIGN.md): StartAsync test-runs
/// each candidate encoder on the real capture path, in preference
/// order, and commits only to the first one whose ffmpeg -progress
/// frame counter actually advances. An encoder can sit in ffmpeg's
/// list while its driver cannot encode at all, so list presence
/// alone is never trusted.
///
/// The proof can run ahead of the stream (ProveEncoderAsync, which
/// GogglesEngine calls before the bridge starts, so the goggles'
/// splash is never stuck behind encoder probes — parity review
/// item 3): it test-runs the candidates on throwaway processes and
/// remembers only the winner, and the StartAsync that follows on
/// the same instance launches that encoder directly. Within one
/// app run the engine remembers the winner across sender instances
/// and seeds it back as a hint (SeedEncoderHint): the hint only
/// reorders the candidate list — the remembered encoder is still
/// test-run on the real capture first, and a failed test falls
/// through to the full preference order, so changed drivers or
/// GPUs can never strand the app on a stale answer. Nothing is
/// remembered across app runs.
///
/// The app-window pick is an app identity, not a frozen title
/// string (parity review item 1, the Mac's sckwin rule): before any
/// candidate starts, the pick is resolved against the live window
/// list — forgiving match, largest window wins — and a pick that no
/// longer resolves fails as WindowNotFoundException, never as an
/// encoder failure. The capture itself is the DESKTOP REGION the
/// winning window covers, not gdigrab's title= window grab: the
/// Dec 12, 2026 field run proved title= returns pure black for
/// GPU-composed windows (Chrome, frontmost and focused, streamed
/// 60 fps at 0.04 Mbit/s while the desktop grab of the same screen
/// carried real content at 10 Mbit/s), because that content never
/// reaches the surface the window grab reads. The region grab is
/// the same composed-desktop path full-screen capture already
/// proves, cropped to the window's rectangle; the app brings the
/// window to the front (T13), so what covers that rectangle is the
/// window itself.
/// </summary>
public sealed class FfmpegSender
{
    public const int Width = 1920;
    public const int Height = 1080;

    // Bitrate scales linearly with frame rate, and the software
    // encoder gets half (the same rule eyepiece.py uses: 40 Mbit/s
    // hardware / 20 Mbit/s libx264 at 100 fps — so at the shipped
    // 60 fps default, 24 Mbit/s hardware and 12 Mbit/s libx264).
    public static int KbitFor(int fps, string encoder) =>
        encoder == "libx264" ? fps * 200 : fps * 400;

    private readonly ToolRunner _tools;
    public event Action<string>? Log;

    // ffmpeg's own duplicate/drop counters under -fps_mode cfr, read
    // from its -progress pipe:2 blocks on stderr (see StartAsync).
    // Cumulative for the life of this sender (one per Connect). The
    // honest source for the Unique stat: a duplicated frame is a
    // repeat of the previous frame, so unique = sent - dup. Bridge
    // acks cannot supply this — they fire per AU shown, repeats
    // included.
    private long _dupFrames, _dropFrames;
    private volatile bool _hasDupData;
    public long DupFrames => Interlocked.Read(ref _dupFrames);
    public long DropFrames => Interlocked.Read(ref _dropFrames);
    // ffmpeg's own encoded-frame counter, from the frame= line that
    // opens each -progress block. The encoder self-test watches this:
    // a candidate counts as working only when the counter advances.
    private long _framesEncoded;
    public long FramesEncoded => Interlocked.Read(ref _framesEncoded);
    // Set by the stderr loop when ffmpeg reports the capture window
    // itself missing ("Can't find window"): the candidate loop
    // reads it after a failed proof and fails the whole start as a
    // window failure instead of cycling the remaining encoders into
    // the graphics-driver message (parity review item 1). Region
    // capture resolves the window before ffmpeg starts, so a
    // missing window now throws from ResolveCaptureInput first;
    // this watch stays as a guard for the same failure arriving
    // from ffmpeg itself.
    private volatile bool _windowMissing;
    // The encoder ProveEncoderAsync proved on this instance, if
    // any: StartAsync launches it directly, without re-testing.
    private string? _provenEncoder;
    // The encoder a previous sender proved earlier in this app
    // run, seeded by the engine (SeedEncoderHint). A hint only:
    // RunCandidatesAsync tries it first but still test-runs it on
    // the real capture, and falls through to the preference order
    // when it no longer proves.
    private string? _encoderHint;
    // True once at least one complete progress block has been parsed;
    // before that, Unique is unavailable rather than guessed.
    public bool HasDupData => _hasDupData;

    public FfmpegSender(ToolRunner tools) => _tools = tools;

    // Preference order, best first. libx264 is last: it needs no GPU,
    // so it is the fallback when every hardware encoder fails its test.
    private static readonly string[] EncoderPreference = { "h264_nvenc", "h264_amf", "h264_qsv", "libx264" };

    public async Task<string> PickEncoderAsync() => (await PickCandidatesAsync())[0];

    /// <summary>
    /// The candidates worth test-running, in preference order: the
    /// encoders ffmpeg lists, best first. When ffmpeg lists none of
    /// them, libx264 alone is still tried — the old PickEncoderAsync
    /// fell back to it unconditionally, and its self-test result is a
    /// better answer than assuming either way.
    /// </summary>
    private async Task<List<string>> PickCandidatesAsync()
    {
        var (_, stdout, _) = await _tools.RunAsync("ffmpeg", "-hide_banner -encoders");
        var list = new List<string>();
        foreach (var name in EncoderPreference)
            if (stdout.Contains(name)) list.Add(name);
        if (list.Count == 0) list.Add("libx264");
        return list;
    }

    // Encoder self-test tuning. A working encoder at any supported
    // frame rate passes in well under a second (progress blocks land
    // about twice a second, and the frame counter moves by the dozen
    // between them); a broken one either exits at once or sits at
    // zero frames, so the timeout only ever costs time on a machine
    // where streaming was going to fail anyway.
    private const long SelfTestMinFrames = 10;
    private static readonly TimeSpan SelfTestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// True when ffmpeg is still running and its encoded-frame
    /// counter reaches the threshold before the timeout. Process exit
    /// at any point is an immediate fail.
    /// </summary>
    private async Task<bool> ConfirmFramesMovingAsync(Process p)
    {
        var deadline = DateTime.UtcNow + SelfTestTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (p.HasExited) return false;
            if (FramesEncoded >= SelfTestMinFrames) return true;
            await Task.Delay(100);
        }
        return !p.HasExited && FramesEncoded >= SelfTestMinFrames;
    }

    /// <summary>
    /// Reads ffmpeg's stdout and throws it away, for the length of a
    /// self-test attempt (see StartAsync). Ends on cancellation, on
    /// end-of-stream, or when the process is killed under it.
    /// </summary>
    private static async Task DrainStdoutAsync(Process p, CancellationToken ct)
    {
        var buf = new byte[262144];
        try
        {
            while (await p.StandardOutput.BaseStream.ReadAsync(buf, 0, buf.Length, ct) > 0) { }
        }
        catch { /* cancelled, or the process ended mid-read */ }
    }

    private void ResetCounters()
    {
        Interlocked.Exchange(ref _framesEncoded, 0);
        Interlocked.Exchange(ref _dupFrames, 0);
        Interlocked.Exchange(ref _dropFrames, 0);
        _hasDupData = false;
        _inProgressBlock = false;
        _pendingDup = null;
        _pendingDrop = null;
        _windowMissing = false;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out WindowRect rect);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    private const int SwShow = 5;
    private const int SwRestore = 9;

    private struct WindowRect
    {
        public int Left, Top, Right, Bottom;
    }

    /// <summary>
    /// Resolves a committed app pick against the live window list.
    /// The pick names the app — the Mac's sckwin matches it
    /// substring, case-insensitive, against the app name or the
    /// window title and takes the largest window (sckwin/main.swift).
    /// This is the Windows shape of that rule, over the process
    /// table's main windows: an exact title match first, then a
    /// substring match either way (a title that drifted by a suffix
    /// since the pick still finds its window), then the process
    /// name; the largest window wins inside a tier. The winner's
    /// CURRENT title and handle come back, so drift between pick
    /// and Connect heals itself, and the window the capture
    /// resolved is the window every other consumer (the region
    /// grab, T13's bring-to-front) acts on. Null when nothing
    /// matches — the caller fails the start as a window failure,
    /// honestly.
    /// </summary>
    private static (string Title, IntPtr Handle)? ResolveWindow(string pick)
    {
        var candidates = new List<(string Title, IntPtr Handle, long Area, int Tier)>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.MainWindowHandle == IntPtr.Zero) continue;
                string title = p.MainWindowTitle?.Trim() ?? "";
                if (title.Length == 0) continue;
                int tier;
                if (string.Equals(title, pick, StringComparison.OrdinalIgnoreCase)) tier = 0;
                else if (title.Contains(pick, StringComparison.OrdinalIgnoreCase)
                         || pick.Contains(title, StringComparison.OrdinalIgnoreCase)) tier = 1;
                else if (string.Equals(p.ProcessName, pick, StringComparison.OrdinalIgnoreCase)
                         || p.ProcessName.Contains(pick, StringComparison.OrdinalIgnoreCase)) tier = 2;
                else continue;
                long area = 0;
                if (GetWindowRect(p.MainWindowHandle, out var r))
                    area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                candidates.Add((title, p.MainWindowHandle, area, tier));
            }
            catch { /* a process exiting mid-scan is not an error */ }
        }
        if (candidates.Count == 0) return null;
        var winner = candidates.OrderBy(c => c.Tier).ThenByDescending(c => c.Area).First();
        return (winner.Title, winner.Handle);
    }

    /// <summary>
    /// T13: bring the picked app's window to the front — the
    /// Windows shape of the Mac's NSRunningApplication.activate()
    /// at promotion. The window is the same one the capture
    /// resolution picks (same scan, same tiers). A minimized
    /// window is restored first. SetForegroundWindow is the
    /// strongest standard request a process can make; Windows may
    /// still refuse a background process's request under its
    /// foreground lock, in which case the app's taskbar button
    /// flashes — the attempt is made either way, and false is
    /// returned only when the pick no longer resolves at all.
    /// </summary>
    public static bool TryBringToFront(string pick)
    {
        if (ResolveWindow(pick) is not { } window || window.Handle == IntPtr.Zero) return false;
        ShowWindow(window.Handle, IsIconic(window.Handle) ? SwRestore : SwShow);
        SetForegroundWindow(window.Handle);
        return true;
    }

    /// <summary>
    /// What one sender run captures: the whole desktop, or the
    /// desktop region the picked app's window covers (offset and
    /// size in virtual-screen pixels). The region form exists
    /// because gdigrab's title= window grab reads GPU-composed
    /// windows as pure black (Dec 12, 2026 field proof: Chrome,
    /// frontmost and focused, streamed black at 0.04 Mbit/s while
    /// the desktop grab of the same screen carried real content);
    /// the desktop grab reads the composed screen, which is where
    /// those windows actually appear.
    /// </summary>
    private sealed record CaptureSpec(string Title, int OffsetX, int OffsetY, int Width, int Height)
    {
        public static readonly CaptureSpec Desktop = new("", 0, 0, 0, 0);
        public bool IsDesktop => Title.Length == 0;
    }

    /// <summary>
    /// The capture input for one sender run: the desktop, or the
    /// region of the window the pick resolves to. Logs the chosen
    /// source — until now neither the engine nor the sender ever
    /// logged it, so a session log could not show which source a
    /// session actually ran (parity review item 1). A minimized
    /// window is restored first (its rectangle is a placeholder
    /// off-screen position while iconic, so the rectangle is
    /// polled briefly until the real one lands); the rectangle is
    /// then clipped to the virtual screen, and a window with no
    /// on-screen area at all fails as a window failure, honestly.
    /// </summary>
    private CaptureSpec ResolveCaptureInput(string appName)
    {
        if (string.IsNullOrWhiteSpace(appName))
        {
            Log?.Invoke("Capture source: full screen (desktop).");
            return CaptureSpec.Desktop;
        }
        if (ResolveWindow(appName) is not { } window || window.Handle == IntPtr.Zero)
            throw new WindowNotFoundException(appName);
        Log?.Invoke(string.Equals(window.Title, appName, StringComparison.Ordinal)
            ? $"Capture source: app window \"{window.Title}\"."
            : $"Capture source: app window \"{window.Title}\" (picked as \"{appName}\").");
        if (IsIconic(window.Handle)) ShowWindow(window.Handle, SwRestore);
        WindowRect r = default;
        for (int i = 0; i < 12; i++)
        {
            if (GetWindowRect(window.Handle, out r) && r.Left > -30000) break;
            Thread.Sleep(50);
        }
        int vx = GetSystemMetrics(SmXVirtualScreen), vy = GetSystemMetrics(SmYVirtualScreen);
        int vw = GetSystemMetrics(SmCxVirtualScreen), vh = GetSystemMetrics(SmCyVirtualScreen);
        int left = Math.Max(r.Left, vx), top = Math.Max(r.Top, vy);
        int right = Math.Min(r.Right, vx + vw), bottom = Math.Min(r.Bottom, vy + vh);
        if (right - left < 2 || bottom - top < 2)
            throw new WindowNotFoundException(appName);
        Log?.Invoke($"Capture region: {right - left}x{bottom - top} at {left},{top} — the screen area the window covers.");
        return new CaptureSpec(window.Title, left, top, right - left, bottom - top);
    }

    private static string[] EncoderArgs(string encoder, int kbit, int gop) => encoder switch
    {
        // Zero-latency hardware encoding, CBR, no B-frames.
        "h264_nvenc" => new[] { "-c:v", "h264_nvenc", "-preset", "p1", "-tune", "ull", "-rc", "cbr", "-bf", "0",
                                "-b:v", $"{kbit}k", "-maxrate", $"{kbit}k", "-bufsize", $"{kbit / 4}k" },
        "h264_amf" => new[] { "-c:v", "h264_amf", "-usage", "ultralowlatency", "-rc", "cbr", "-bf", "0",
                              "-b:v", $"{kbit}k", "-maxrate", $"{kbit}k", "-bufsize", $"{kbit / 4}k" },
        "h264_qsv" => new[] { "-c:v", "h264_qsv", "-preset", "veryfast", "-bf", "0",
                              "-b:v", $"{kbit}k", "-maxrate", $"{kbit}k", "-bufsize", $"{kbit / 4}k" },
        _ => new[] { "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-x264-params", "slices=1",
                     "-pix_fmt", "yuv420p", "-bf", "0", "-b:v", $"{kbit}k", "-maxrate", $"{kbit}k", "-bufsize", $"{kbit / 4}k" },
    };

    /// <summary>
    /// Starts ffmpeg on the first encoder that proves it can encode:
    /// each candidate is launched on the real capture path and kept
    /// only when its frames actually move (ConfirmFramesMovingAsync).
    /// A failed candidate is killed and the next one tried, best
    /// first, inside this one Connect — the caller sees either a
    /// working sender or one clear failure, never a stream that
    /// silently produces nothing. Within an app run the winner is
    /// remembered as a hint for the next sender (SeedEncoderHint),
    /// but the hint is never trusted: the next proof test-runs it
    /// first on the real capture and falls through to the full
    /// preference order when it fails, because drivers and GPUs
    /// change and a stale answer could strand a machine on the
    /// slow encoder (or a broken one)
    /// for good. When ProveEncoderAsync already proved an encoder on
    /// this instance (the Connect flow proves before the bridge
    /// starts), that encoder is launched directly.
    /// </summary>
    public async Task<Process> StartAsync(string appName, int fps)
    {
        if (_provenEncoder is { } proven)
        {
            var input = ResolveCaptureInput(appName);
            ResetCounters();
            var p = await StartWithEncoderAsync(input, fps, proven);
            Log?.Invoke($"Encoder: {proven}, {KbitFor(fps, proven)} kbit/s, GOP {fps * 2}.");
            return p;
        }
        var (_, process) = await RunCandidatesAsync(appName, fps, keepWinner: true);
        return process!;
    }

    /// <summary>
    /// The encoder proof, run ahead of the stream: the same
    /// candidate loop as StartAsync, on throwaway processes, keeping
    /// only the winner's name. GogglesEngine calls this BEFORE the
    /// bridge starts, so the probes' seconds are spent while the
    /// goggles cannot show anything anyway — not in front of the
    /// splash, where the field log showed them as ~4.4 s of black
    /// (parity review item 3). Throws WindowNotFoundException when
    /// the pick no longer resolves or ffmpeg reports the window
    /// missing, and the graphics-driver InvalidOperationException
    /// when no candidate can encode.
    /// </summary>
    public async Task<string> ProveEncoderAsync(string appName, int fps)
    {
        var (encoder, _) = await RunCandidatesAsync(appName, fps, keepWinner: false);
        _provenEncoder = encoder;
        Log?.Invoke($"Encoder proven for this capture: {encoder}.");
        return encoder;
    }

    /// <summary>
    /// Seeds the encoder a previous sender proved earlier in this
    /// app run. The hint only reorders the next proof's candidate
    /// list — that encoder is test-run on the real capture like
    /// any other candidate before a stream relies on it, and the
    /// proof falls through to the preference order when it fails.
    /// </summary>
    public void SeedEncoderHint(string? encoder) => _encoderHint = encoder;

    /// <summary>
    /// The candidate loop both entry points share. Resolves the
    /// capture input once, then test-runs each candidate encoder on
    /// it, best first. With keepWinner the first moving candidate's
    /// process is returned alive; without it the winner is killed
    /// like the losers and only its name comes back. A capture-side
    /// failure — the pick no longer resolves, or ffmpeg's own
    /// "Can't find window" — aborts the loop at once as a
    /// WindowNotFoundException: cycling more encoders at a missing
    /// window only ever produced the wrong diagnosis.
    /// </summary>
    private async Task<(string Encoder, Process? Process)> RunCandidatesAsync(string appName, int fps, bool keepWinner)
    {
        var input = ResolveCaptureInput(appName);
        var candidates = await PickCandidatesAsync();
        if (_encoderHint is { } hint && candidates.Remove(hint))
            candidates.Insert(0, hint);
        foreach (var encoder in candidates)
        {
            ResetCounters();
            Process p;
            try
            {
                p = await StartWithEncoderAsync(input, fps, encoder);
            }
            catch (Exception ex)
            {
                Log?.Invoke($"Encoder {encoder} could not start: {ex.Message} Trying the next one.");
                continue;
            }
            // Nobody pumps stdout during the test, and an undrained
            // pipe would fill within a few frames at streaming
            // bitrates and stall a working encoder into looking
            // broken — so the test drains and discards it. The lost
            // head of the stream costs nothing: the pump's splash
            // phase drops live frames for its first seconds anyway,
            // and the next keyframe lands within one GOP (2 s).
            var drainCts = new CancellationTokenSource();
            var drain = DrainStdoutAsync(p, drainCts.Token);
            bool moving = await ConfirmFramesMovingAsync(p);
            drainCts.Cancel();
            await Task.WhenAny(drain, Task.Delay(2000));
            drainCts.Dispose();
            if (_windowMissing)
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
                p.Dispose();
                throw new WindowNotFoundException(appName.Length > 0 ? appName : input.Title);
            }
            if (moving)
            {
                Log?.Invoke($"Encoder: {encoder}, {KbitFor(fps, encoder)} kbit/s, GOP {fps * 2}.");
                if (keepWinner) return (encoder, p);
                try { if (!p.HasExited) p.Kill(); } catch { }
                p.Dispose();
                return (encoder, null);
            }
            Log?.Invoke($"Encoder {encoder} produced no frames. Trying the next one.");
            try { if (!p.HasExited) p.Kill(); } catch { }
            p.Dispose();
        }
        throw new InvalidOperationException(
            "No video encoder on this PC could start. Update the graphics driver, then tap Connect again.");
    }

    /// <summary>
    /// Launches ffmpeg with one named encoder. The spec is the
    /// desktop, or the desktop region the picked window covers
    /// (ResolveCaptureInput has already resolved the pick and
    /// clipped its rectangle to the virtual screen): an app window
    /// is captured as gdigrab desktop with offset and size, never
    /// title= — the window grab reads GPU-composed windows as
    /// black (Dec 12, 2026 field proof).
    /// NOTE (test phase): evaluate ddagrab (GPU capture) once a test
    /// PC exists — gdigrab is the proven path but copies frames
    /// through the CPU.
    /// </summary>
    private async Task<Process> StartWithEncoderAsync(CaptureSpec spec, int fps, string encoder)
    {
        int kbit = KbitFor(fps, encoder);
        int gop = fps * 2;

        var args = new List<string> { "-hide_banner", "-loglevel", "error" };
        if (spec.IsDesktop)
            args.AddRange(new[] { "-f", "gdigrab", "-framerate", fps.ToString(), "-i", "desktop" });
        else
            args.AddRange(new[] { "-f", "gdigrab", "-framerate", fps.ToString(),
                                  "-offset_x", spec.OffsetX.ToString(), "-offset_y", spec.OffsetY.ToString(),
                                  "-video_size", $"{spec.Width}x{spec.Height}", "-i", "desktop" });

        args.AddRange(new[]
        {
            "-vf", $"scale={Width}:{Height}:force_original_aspect_ratio=decrease,pad={Width}:{Height}:(ow-iw)/2:(oh-ih)/2",
            "-fps_mode", "cfr", "-r", fps.ToString(),
        });
        args.AddRange(EncoderArgs(encoder, kbit, gop));
        args.AddRange(new[]
        {
            "-profile:v", "high", "-g", gop.ToString(),
            "-bsf:v", "h264_metadata=aud=insert", "-flush_packets", "1",
            // Machine-readable progress on stderr: key=value blocks
            // (frame=, dup_frames=, drop_frames=, ..., progress=) about
            // twice a second, emitted even at -loglevel error (verified
            // against ffmpeg 8.x). The stderr loop below parses them
            // silently for the dup/drop counters; they never reach the
            // session log, and real error lines still do.
            "-progress", "pipe:2",
            "-f", "h264", "-",
        });

        var psi = new ProcessStartInfo
        {
            FileName = _tools.Resolve("ffmpeg"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi) ?? throw new InvalidOperationException("Cannot start ffmpeg.");
        // The sender joins the app-wide job object: if DayLink dies
        // without running its cleanup (force-quit, crash), ffmpeg
        // dies with it instead of capturing to a dead pipe forever
        // (audit Finding 4).
        ToolRunner.TrackChildProcess(p);
        // Forward ffmpeg's stderr line by line as it happens: live errors in
        // the log, and nothing accumulates in memory over a long session.
        // -progress blocks are consumed silently by ConsumeProgressLine.
        _ = Task.Run(async () =>
        {
            string? line;
            while ((line = await p.StandardError.ReadLineAsync()) != null)
            {
                // gdigrab's own verdict on a missing capture window:
                // noted on the side (the candidate loop reads it)
                // and still forwarded to the log like any error.
                if (line.Contains("Can't find window", StringComparison.OrdinalIgnoreCase))
                    _windowMissing = true;
                if (line.Length > 0 && !ConsumeProgressLine(line)) Log?.Invoke("ffmpeg: " + line.Trim());
            }
        });
        return p;
    }

    // -progress pipe:2 state: a block opens with "frame=" and closes
    // with "progress=continue|end"; every line between is key=value.
    // Returns true when the line belongs to a progress block (consumed,
    // never logged). A non-progress line inside a block (an interleaved
    // error) ends the block and is NOT consumed, so real ffmpeg errors
    // still reach the session log.
    private bool _inProgressBlock;
    private long? _pendingDup, _pendingDrop;

    private bool ConsumeProgressLine(string rawLine)
    {
        var line = rawLine.Trim();
        if (line.StartsWith("frame=", StringComparison.Ordinal))
        {
            _inProgressBlock = true;
            _pendingDup = null;
            _pendingDrop = null;
            // The frame count is committed at once, not at the block's
            // progress= line like dup/drop: the self-test polls it
            // while ffmpeg runs, and a half-second-earlier reading is
            // the difference between passing on the first block and
            // waiting for the second.
            if (long.TryParse(line.AsSpan(6).Trim(), out var f)) Interlocked.Exchange(ref _framesEncoded, f);
            return true;
        }
        if (!_inProgressBlock) return false;
        if (line.StartsWith("dup_frames=", StringComparison.Ordinal))
        {
            if (long.TryParse(line.AsSpan(11), out var v)) _pendingDup = v;
            return true;
        }
        if (line.StartsWith("drop_frames=", StringComparison.Ordinal))
        {
            if (long.TryParse(line.AsSpan(12), out var v)) _pendingDrop = v;
            return true;
        }
        if (line.StartsWith("progress=", StringComparison.Ordinal))
        {
            if (_pendingDup is { } d) { Interlocked.Exchange(ref _dupFrames, d); _hasDupData = true; }
            if (_pendingDrop is { } dr) Interlocked.Exchange(ref _dropFrames, dr);
            _inProgressBlock = false;
            return true;
        }
        if (line.StartsWith("fps=", StringComparison.Ordinal)
            || line.StartsWith("stream_", StringComparison.Ordinal)
            || line.StartsWith("bitrate=", StringComparison.Ordinal)
            || line.StartsWith("total_size=", StringComparison.Ordinal)
            || line.StartsWith("out_time", StringComparison.Ordinal)
            || line.StartsWith("speed=", StringComparison.Ordinal))
            return true;
        _inProgressBlock = false;
        return false;
    }
}
