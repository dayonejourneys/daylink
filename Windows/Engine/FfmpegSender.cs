using System.Diagnostics;

namespace DayLink.Windows.Engine;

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
    /// silently produces nothing. Nothing about the outcome is
    /// remembered: the next Connect tests again from the top, because
    /// drivers and GPUs change and a stale answer could strand a
    /// machine on the slow encoder (or a broken one) for good.
    /// </summary>
    public async Task<Process> StartAsync(string appName, int fps)
    {
        foreach (var encoder in await PickCandidatesAsync())
        {
            ResetCounters();
            Process p;
            try
            {
                p = await StartWithEncoderAsync(appName, fps, encoder);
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
            if (moving)
            {
                Log?.Invoke($"Encoder: {encoder}, {KbitFor(fps, encoder)} kbit/s, GOP {fps * 2}.");
                return p;
            }
            Log?.Invoke($"Encoder {encoder} produced no frames. Trying the next one.");
            try { if (!p.HasExited) p.Kill(); } catch { }
            p.Dispose();
        }
        throw new InvalidOperationException(
            "No video encoder on this PC could start. Update the graphics driver, then tap Connect again.");
    }

    /// <summary>
    /// Launches ffmpeg with one named encoder. appName empty = full
    /// desktop; otherwise capture the window whose title matches.
    /// NOTE (test phase): gdigrab title matching is literal; verify
    /// against the sim's real window title (Uncrashed, Liftoff), and
    /// evaluate ddagrab (GPU capture) once a test PC exists — gdigrab
    /// is the proven path but copies frames through the CPU.
    /// </summary>
    private async Task<Process> StartWithEncoderAsync(string appName, int fps, string encoder)
    {
        int kbit = KbitFor(fps, encoder);
        int gop = fps * 2;

        var args = new List<string> { "-hide_banner", "-loglevel", "error" };
        if (string.IsNullOrWhiteSpace(appName))
            args.AddRange(new[] { "-f", "gdigrab", "-framerate", fps.ToString(), "-i", "desktop" });
        else
            args.AddRange(new[] { "-f", "gdigrab", "-framerate", fps.ToString(), "-i", $"title={appName}" });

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
                if (line.Length > 0 && !ConsumeProgressLine(line)) Log?.Invoke("ffmpeg: " + line.Trim());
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
