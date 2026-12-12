using System.Diagnostics;
using System.Text.RegularExpressions;

namespace DayLink.Windows.Engine;

public enum EngineState
{
    Disconnected, EnablingAdb, WaitingReplug, StartingMods, Connecting, Streaming, Rebooting, Failed
}

/// <summary>
/// The Windows twin of the Mac app's GogglesManager: same Connect flow,
/// same states, same words on screen.
///   Connect  = find the goggles in adb (enable adb with toolya if needed),
///              install the natartos mods if they were never installed
///              (first setup, one time), start them if they are not
///              running, start the Eyepiece bridge, then stream.
///   Stop     = stop the stream only; adb and the mods stay on.
///   Disconnect &amp; Reboot = stop the stream, then `adb reboot` while adb is
///              still up; the goggles come back stock until the next Connect.
/// </summary>
public sealed class GogglesEngine
{
    private readonly ToolRunner _tools = new();
    private EyepieceClient? _client;
    private FfmpegSender? _sender;
    private Process? _ffmpeg;
    private CancellationTokenSource? _pumpCts;
    private string? _serial;

    // Session discipline (Dec 9, 2026, Windows audit Findings 3, 5,
    // 10, 11): every public operation is serialized on _opLock, and a
    // Connect in flight carries a cancellation token that Stop,
    // Disconnect & Reboot, and app shutdown all pull. _sessionId is
    // bumped at every Connect and every teardown, so a watchdog or
    // monitor callback raised by a session that has since been
    // stopped or replaced can tell it is stale and stand down.
    private readonly SemaphoreSlim _opLock = new(1, 1);
    private CancellationTokenSource? _connectCts;
    private CancellationTokenSource? _watchdogCts;
    private Task? _pumpTask;
    private int _sessionId;

    // Unique-rate sampling: the last client/sender counter readings
    // taken at a stats report. Differenced against the next report
    // over the same wall-clock interval.
    private long _lastSent, _lastDup;
    private DateTime _lastSampleAt;
    private bool _samplePrimed;

    public EngineState State { get; private set; } = EngineState.Disconnected;
    public string Detail { get; private set; } = "Goggles not connected. Plug in, power on, tap Connect.";
    public string? Serial => _serial;
    public bool BridgeWarning { get; private set; }
    public string? Firmware { get; private set; } // detected from the toolya handshake during Connect

    // DL-003 firmware policy (mirrors the Mac): only firmware tested
    // end to end is supported. Unknown is not cleared to modify.
    public static readonly HashSet<string> SupportedFirmware = new() { "01.00.1600" };
    public enum FirmwareVerdict { Supported, Unsupported, Unknown }
    public FirmwareVerdict Verdict =>
        Firmware == null ? FirmwareVerdict.Unknown :
        SupportedFirmware.Contains(Firmware) ? FirmwareVerdict.Supported : FirmwareVerdict.Unsupported;
    // The shipped default frame rate is 60, matching the Mac and the
    // marketing guardrail (Dec 9, 2026). Higher rates remain
    // available in the picker; 100 is no longer anyone's default.
    public int FrameRate { get; private set; } = 60;
    public int BitrateMbit => FrameRate * 2 / 5; // scales with frame rate; 24 Mbit/s at 60 fps

    public event Action? StateChanged;
    public event Action<string>? Log;
    public event Action<StreamStats>? StatsUpdated;

    private void SetState(EngineState state, string detail)
    {
        State = state;
        Detail = detail;
        StateChanged?.Invoke();
    }

    private void Say(string line) => Log?.Invoke(line);

    // Unique rate (Mac parity): the rate of genuinely new frames in
    // the stream. ffmpeg duplicates frames to hold the CFR output
    // rate; its dup counter (FfmpegSender, from -progress blocks) is
    // differenced against the client's LIVE sent-AU counter over the
    // same interval: Unique = (liveSentDelta - dupDelta) / elapsed,
    // clamped to [0, live sent rate]. The live counter, not the total:
    // the total includes splash AUs, which are not captured frames.
    // Never derived from bridge acks — acks fire per AU shown and
    // count repeats exactly like new frames. Stays null (tile shows
    // "—") until the sender has produced progress data and a full
    // interval has been sampled.
    private void OnClientStats(StreamStats s)
    {
        double? unique = null;
        var sender = _sender;
        var client = _client;
        if (sender != null && client != null)
        {
            long sent = client.LiveSentAuCount;
            long dup = sender.DupFrames;
            var now = DateTime.UtcNow;
            if (_samplePrimed && sender.HasDupData)
            {
                double el = (now - _lastSampleAt).TotalSeconds;
                if (el > 0)
                {
                    double sentRate = (sent - _lastSent) / el;
                    double dupRate = (dup - _lastDup) / el;
                    if (sentRate >= 0) unique = Math.Clamp(sentRate - dupRate, 0, sentRate);
                }
            }
            _lastSent = sent;
            _lastDup = dup;
            _lastSampleAt = now;
            _samplePrimed = true;
        }
        StatsUpdated?.Invoke(unique is null ? s : s with { UniqueFps = unique });
    }

    public async Task ConnectAsync(bool appMode, string appName, int frameRate)
    {
        FrameRate = frameRate;
        if (State is EngineState.Streaming or EngineState.Connecting) return;
        await _opLock.WaitAsync();
        // The connect token lives in a local as well as the field:
        // Stop and shutdown cancel through the field, and the finally
        // below must dispose the source this call created even after
        // the field has been cleared.
        CancellationTokenSource? cts = null;
        try
        {
            // Re-checked under the lock: a second Connect that waited
            // here while the first one ran must not start over the
            // top of the session the first one built (audit
            // Finding 11).
            if (State is EngineState.Streaming or EngineState.Connecting) return;
            // Prerequisites are enforced, not only shown in the checklist
            // (mirrors the Mac gate): with a streaming tool missing, a connect
            // attempt can only fail later and stranger, so it never starts.
            if (!_tools.Present("toolya") || !_tools.Present("adb") || !_tools.Present("ffmpeg"))
            {
                SetState(EngineState.Failed, "Streaming components are missing, so streaming cannot start. Run the installer again, then tap Connect.");
                Say("Connect blocked: streaming components missing.");
                return;
            }
            BridgeWarning = false;
            cts = new CancellationTokenSource();
            _connectCts = cts;
            var ct = cts.Token;
            int session = ++_sessionId;
            try
            {
            _serial = await FindSerialAsync(ct);
            if (_serial == null)
            {
                SetState(EngineState.EnablingAdb, "Enabling adb on the goggles with toolya. If asked, unplug the USB cable, plug it back in, and allow the accessory.");
                Say("Goggles not in adb. Running toolya adb (one-time root step)...");
                var (_, stdout, stderr) = await _tools.RunAsync("toolya", "adb --yes --no-telemetry", timeoutMs: 180000, ct: ct);
                var combined = stdout + stderr;
                foreach (var line in combined.Split('\n', StringSplitOptions.RemoveEmptyEntries)) Say(line.Trim());
                var fw = Regex.Match(combined, @"\d{2}\.\d{2}\.\d{4}");
                if (fw.Success) { Firmware = fw.Value; Say($"Goggles firmware: {Firmware}"); }
                if (combined.Contains("silent", StringComparison.OrdinalIgnoreCase))
                {
                    SetState(EngineState.Failed, "The goggles did not answer. Power them off, wait 5 seconds, power them back on with the cable still connected, then tap Connect again.");
                    return;
                }
                // Fail fast on toolya's not-found result (first
                // real-PC field log, Dec 9, 2026): toolya has
                // already looked for the goggles on USB and found
                // nothing there, so the replug wait below can only
                // sit silent until its deadline — in that log the
                // app sat ~50 seconds before the user gave up and
                // pressed Stop. Nothing has been started yet, so
                // landing on Failed here is the clean end state,
                // same as the "silent" path above. Detection
                // matches toolya's output text, the same mechanism
                // as the "silent" check: toolya's exit code for
                // this outcome is not a verified signal.
                if (combined.Contains("goggles not found", StringComparison.OrdinalIgnoreCase))
                {
                    SetState(EngineState.Failed, "Goggles not found — check the cable, that they're powered on, and that they're not plugged into another computer.");
                    Say("Connect stopped: toolya could not find the goggles on USB, so there is nothing to wait for.");
                    return;
                }
                SetState(EngineState.WaitingReplug, "Waiting for the goggles in adb. If the cable prompt appeared, unplug and replug the USB cable now.");
                var deadline = DateTime.UtcNow.AddSeconds(120);
                while (_serial == null && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(2000, ct);
                    _serial = await FindSerialAsync(ct);
                }
                if (_serial == null)
                {
                    SetState(EngineState.Failed, "The goggles never appeared in adb. Check the cable is a data cable and the goggles are on, then tap Connect again.");
                    return;
                }
            }
            Say($"Goggles found: {_serial}");

            // DL-003 enforcement, at the last responsible moment: after
            // identification, before the mods are started.
            var modsRunning = await NatartosRunningAsync(ct);
            switch (Verdict)
            {
                case FirmwareVerdict.Unsupported:
                    SetState(EngineState.Failed, $"These goggles run firmware {Firmware}, which DayLink has not tested. DayLink supports firmware 01.00.1600 and will not start the mods on an untested version. Nothing was changed on the goggles.");
                    Say($"Connect blocked by the firmware policy: {Firmware} is not a supported version.");
                    return;
                case FirmwareVerdict.Unknown when !modsRunning:
                    SetState(EngineState.Failed, "DayLink could not identify the goggles' firmware, and the mods are not running yet. To keep the goggles safe, DayLink will not start the mods on an unidentified version. Power the goggles off and back on, then tap Connect again — a fresh connection identifies the firmware first.");
                    Say("Connect blocked by the firmware policy: firmware unidentified and the mods are not running.");
                    return;
                case FirmwareVerdict.Unknown:
                    Say("Firmware not identified this session; the mods are already running from an earlier session, so streaming may proceed. No new device changes will be made.");
                    break;
                case FirmwareVerdict.Supported:
                    Say($"Firmware {Firmware}: supported.");
                    break;
            }

            if (!modsRunning)
            {
                // First setup (Dec 9, 2026): a goggles whose natartos
                // payload was never installed cannot be started —
                // toolya's start refuses with "natartos is not
                // installed". Until now the app told the user to run
                // the one-time install by hand (which in practice
                // meant the Mac app's setup), so a Windows-only user
                // with a fresh goggles was stuck. The app now does
                // the install itself, with the same command the
                // project's one-time setup has always used
                // (suhocki's install.sh on the Mac side, and the
                // engine-setup.ps1 this tree ships):
                //   toolya natartos install --local <engine\dist>
                //     --mods overlay,popen,menu,stream,zuim_eyepiece --yes
                // Detection is toolya's own presence check — the
                // payload's inject.sh on /vendor — and the install
                // runs only when it is missing. An already-set-up
                // goggles takes the exact path it always took: no
                // install attempt, no extra delay.
                if (!await NatartosInstalledAsync(ct))
                {
                    var distDir = Path.Combine(_tools.EngineDir, "dist");
                    if (!File.Exists(Path.Combine(distDir, "manifest.json")))
                    {
                        SetState(EngineState.Failed, "Streaming components are missing, so the goggles cannot be set up. Run the installer again, then tap Connect.");
                        Say("Connect blocked: the bundled natartos payload (engine\\dist) is missing.");
                        return;
                    }
                    SetState(EngineState.StartingMods, "Setting up DayLink on the goggles…");
                    Say("First setup: this goggles has never been set up, so DayLink is installing the natartos mods (one time only)...");
                    // Pin toolya to the goggles this Connect already
                    // identified, the way install.sh and the Mac do.
                    var installEnv = new Dictionary<string, string>
                    {
                        ["NATARTOS_ADB_HOST"] = "127.0.0.1:5037",
                        ["NATARTOS_ADB_SERIAL"] = _serial!,
                    };
                    // The timeout is deliberately long: ToolRunner
                    // kills the process tree when a timeout fires,
                    // and a toolya install must never be killed
                    // mid-write to /vendor. Five minutes is far
                    // beyond a real install (a few MB of pushes plus
                    // the goggles' UI restart), and the user's Stop
                    // still cancels through ct. Nothing else in this
                    // flow can cut the window short: the engine has
                    // no overall connect watchdog (the DL-007 clock
                    // arms only at the live takeover, long after
                    // setup), so this timeout is the only cap here.
                    var (icode, iout, ierr) = await _tools.RunAsync("toolya",
                        $"natartos install --local \"{distDir}\" --mods overlay,popen,menu,stream,zuim_eyepiece --yes",
                        timeoutMs: 300000, ct: ct, env: installEnv);
                    foreach (var line in (iout + ierr).Split('\n', StringSplitOptions.RemoveEmptyEntries)) Say(line.Trim());
                    if (icode != 0)
                    {
                        SetState(EngineState.Failed, "DayLink could not finish setting up the goggles. Tap Connect to try again.");
                        Say("First setup failed: the natartos install did not complete.");
                        return;
                    }
                    Say("First setup complete: the natartos mods are installed on the goggles.");
                    // The install activates the mods itself (it runs
                    // inject.sh before it returns), but the goggles'
                    // UI process needs its startup time before the
                    // loader shows in its maps. Poll for that; when
                    // it confirms, the start below is skipped.
                    for (int i = 0; i < 20 && !modsRunning; i++)
                    {
                        await Task.Delay(1500, ct);
                        modsRunning = await NatartosRunningAsync(ct);
                    }
                    if (modsRunning) Say("Mods confirmed running after the install.");
                }
            }

            if (!modsRunning)
            {
                SetState(EngineState.StartingMods, "Starting the natartos mods on the goggles...");
                // Same env pin as the install above (Dec 12, 2026):
                // without NATARTOS_ADB_HOST, toolya's start falls back
                // to direct USB on the re-enumerated post-enable
                // device and is refused ("Access denied") on Windows,
                // where that interface has no WinUSB binding. Riding
                // the adb server this Connect already used works.
                var startEnv = new Dictionary<string, string>
                {
                    ["NATARTOS_ADB_HOST"] = "127.0.0.1:5037",
                    ["NATARTOS_ADB_SERIAL"] = _serial!,
                };
                var (code, stdout, stderr) = await _tools.RunAsync("toolya", "natartos start", timeoutMs: 60000, ct: ct, env: startEnv);
                foreach (var line in (stdout + stderr).Split('\n', StringSplitOptions.RemoveEmptyEntries)) Say(line.Trim());
                if (code != 0)
                {
                    SetState(EngineState.Failed, "The mods did not start. Power the goggles off and back on, then tap Connect to try again.");
                    return;
                }
                await Task.Delay(6000, ct);
            }

            SetState(EngineState.Connecting, "Starting the bridge and the stream...");
            _client = new EyepieceClient(_tools, _serial);
            _client.Log += Say;
            _client.StatsUpdated += OnClientStats;
            _client.InfoReceived += info =>
            {
                Say("INFO: " + info);
                if (info.Contains("decoder=none"))
                {
                    BridgeWarning = true;
                    StateChanged?.Invoke();
                }
            };
            // Truthful status (Dec 6 reconstruction; reliability audit
            // §2): the session is promoted to Streaming ONLY when the
            // bridge acks a live AU — proof a captured frame was shown
            // on the goggles. Connection-established, bridge-started and
            // splash-shown never promote: until this event fires the
            // session stays in Connecting, however healthy the splash
            // stats look. The guards keep a late ack from reviving a
            // session that was stopped or replaced meanwhile.
            var thisClient = _client;
            var streamDetail = appMode ? $"Streaming the {appName} window to the goggles." : "Streaming the full screen to the goggles.";
            _client.LiveFramesConfirmed += () =>
            {
                if (State != EngineState.Connecting || !ReferenceEquals(_client, thisClient)) return;
                _watchdogCts?.Cancel(); // live frames confirmed: the DL-007 clock stops
                SetState(EngineState.Streaming, streamDetail);
                Say("First live frame confirmed from the goggles — streaming.");
            };
            // DL-007 (audit Finding 5): the no-live-frames watchdog
            // arms at the live takeover — the first moment live
            // frames can flow — exactly as the Mac arms its
            // 20-second watchdog, and not a moment earlier: the
            // splash phase's own delays (bridge settle, the splash's
            // 5-second hold, the ack gate) are deliberate and must
            // not be raced by a clock.
            _client.LiveTakeover += () => ArmLiveFramesWatchdog(thisClient, session, appMode, appName);
            await _client.StartBridgeAsync(ct);
            await _client.ConnectAsync(FfmpegSender.Width, FfmpegSender.Height, frameRate, ct);

            var sender = new FfmpegSender(_tools);
            sender.Log += Say;
            _sender = sender;
            _samplePrimed = false; // fresh counters: re-prime at the first stats report
            _ffmpeg = await sender.StartAsync(appMode ? appName : "", frameRate);
            // The self-test inside StartAsync cannot see the connect
            // token, so a Stop or shutdown that landed during it is
            // honored here, before any pump starts: the attempt
            // unwinds through the cancellation path and the teardown
            // kills the sender it just started.
            ct.ThrowIfCancellationRequested();
            _pumpCts = new CancellationTokenSource();
            _pumpTask = Task.Run(() => _client.PumpAsync(_ffmpeg.StandardOutput.BaseStream, _pumpCts.Token));
            // Dead-sender watch (audit Finding 5): if ffmpeg exits,
            // its stdout closes, the pump ends, and this monitor —
            // not the user staring at a frozen "waiting" — ends the
            // session with a plain explanation.
            _ = WatchSessionAsync(thisClient, _ffmpeg, session);

            // The sender is running, but nothing has been shown yet:
            // stay in Connecting until LiveFramesConfirmed promotes the
            // session. (Skipped if a first ack somehow already landed.)
            if (State == EngineState.Connecting)
                SetState(EngineState.Connecting, "Connected — waiting for the first live frame from the goggles...");
            Say("Sender started. Waiting for live frames before calling this streaming.");
        }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Stop, Disconnect & Reboot, or app shutdown pulled
                // the connect token. Whoever pulled it owns the
                // final state and message; this attempt just unwinds
                // and cleans up after itself.
                await TeardownSessionAsync();
                Say("Connect stopped.");
            }
            catch (Exception ex)
            {
                // A failed Connect tears down whatever it started
                // (audit Finding 3): the bridge, the client, the
                // sender, and the adb forward all go, so nothing is
                // left running under a handle the next Connect would
                // simply overwrite and lose.
                await TeardownSessionAsync();
                SetState(EngineState.Failed, "Something went wrong: " + ex.Message);
                Say("Error: " + ex.Message);
            }
        }
        finally
        {
            if (cts != null && ReferenceEquals(_connectCts, cts)) _connectCts = null;
            cts?.Dispose();
            _opLock.Release();
        }
    }

    /// <summary>
    /// Tears down everything a Connect started — pump, sender,
    /// bridge client (which stops the bridge on the goggles and
    /// removes the adb forward) — and invalidates the session's
    /// watchdog and monitor callbacks. Sets no state: the caller
    /// owns the words. Never throws; every step is best-effort, so
    /// cleanup can be called from failure paths, Stop, shutdown, and
    /// the watchdog itself. Callers hold _opLock, except the failure
    /// paths inside ConnectAsync, which hold it already.
    /// </summary>
    private async Task TeardownSessionAsync()
    {
        _sessionId++; // watchdog/monitor callbacks for this session are stale now
        _watchdogCts?.Cancel();
        _pumpCts?.Cancel();
        try { if (_ffmpeg is { HasExited: false }) _ffmpeg.Kill(entireProcessTree: true); } catch { }
        _ffmpeg = null;
        _sender = null;
        _pumpTask = null;
        var client = _client;
        _client = null;
        if (client != null)
        {
            try { await client.StopAsync(); } catch { }
        }
    }

    /// <summary>
    /// The watchdog/monitor failure path (audit Finding 5): the
    /// session is torn down and the app lands on Failed with a plain
    /// explanation, in a state where Connect works again. Stale
    /// callbacks — a session already stopped or replaced — stand
    /// down on the session id and state checks.
    /// </summary>
    private async Task FailSessionAsync(int session, string detail, string logLine)
    {
        await _opLock.WaitAsync();
        try
        {
            if (session != _sessionId) return;
            if (State is not (EngineState.Connecting or EngineState.Streaming)) return;
            await TeardownSessionAsync();
            SetState(EngineState.Failed, detail);
            Say(logLine);
        }
        finally { _opLock.Release(); }
    }

    /// <summary>
    /// DL-007 (mirrors the Mac): armed at the live takeover, this
    /// gives the session 20 seconds to confirm a live frame. If none
    /// arrives, the session is stopped with the named DL-007 error
    /// instead of sitting in Connecting forever. Promotion to
    /// Streaming cancels it (see the LiveFramesConfirmed handler);
    /// teardown cancels it too.
    /// </summary>
    private void ArmLiveFramesWatchdog(EyepieceClient client, int session, bool appMode, string appName)
    {
        _watchdogCts?.Cancel();
        var cts = new CancellationTokenSource();
        _watchdogCts = cts;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(20), cts.Token); }
            catch { return; } // disarmed: frames confirmed, or the session ended
            if (session != _sessionId || !ReferenceEquals(_client, client)) return;
            if (State != EngineState.Connecting) return;
            var detail = appMode
                ? $"Live video took over in the goggles, but no live frames were confirmed within 20 seconds, so the session was stopped (DL-007). If {appName} closed, minimized or paused itself, that's the likely cause. Tap Connect to try again."
                : "Live video took over in the goggles, but no live frames were confirmed within 20 seconds, so the session was stopped (DL-007). Check the cable, then tap Connect again.";
            await FailSessionAsync(session, detail,
                "DL-007: no live frames within 20 seconds of the live takeover — stopping the session.");
        });
    }

    /// <summary>
    /// Dead-sender watch (audit Finding 5): the pump ends when
    /// ffmpeg's stdout closes, and ffmpeg's own exit closes it, so
    /// watching both covers a sender that dies at any point — during
    /// Connecting or mid-stream. A pump that ends because teardown
    /// cancelled it is not news: teardown bumps the session id
    /// first, and this monitor stands down on the mismatch.
    /// </summary>
    private async Task WatchSessionAsync(EyepieceClient client, Process ffmpeg, int session)
    {
        var pump = _pumpTask;
        if (pump == null) return;
        try { await Task.WhenAny(pump, ffmpeg.WaitForExitAsync()); } catch { return; }
        if (session != _sessionId || !ReferenceEquals(_client, client)) return;
        if (State is not (EngineState.Connecting or EngineState.Streaming)) return;
        await FailSessionAsync(session,
            "The video sender stopped unexpectedly, so the session was stopped. Tap Connect to try again.",
            "The video sender (ffmpeg) stopped unexpectedly — ending the session.");
    }

    public async Task StopAsync()
    {
        // Cancel first, then take the lock (audit Finding 11): a
        // Connect in flight unwinds on the token and releases the
        // lock, and only then does Stop tear down — the two no
        // longer race over the session fields. Nothing in here may
        // throw out of the click handler (audit Finding 10): the
        // teardown is best-effort by construction and the state is
        // set whatever happened underneath.
        _connectCts?.Cancel();
        await _opLock.WaitAsync();
        try
        {
            await TeardownSessionAsync();
            SetState(EngineState.Disconnected, "Stream stopped. The goggles keep adb and the mods until they reboot.");
            Say("Stopped.");
        }
        catch
        {
            try { SetState(EngineState.Disconnected, "Stream stopped. The goggles keep adb and the mods until they reboot."); } catch { }
        }
        finally { _opLock.Release(); }
    }

    /// <summary>
    /// App quit, from any state (audit Finding 4): an in-flight
    /// Connect is cancelled and its tool processes killed at once —
    /// a toolya step must not keep working on the goggles after the
    /// window is gone — then the session is torn down under the
    /// lock and the adb server is stopped. The job object
    /// (ToolRunner) is the backstop for the paths no code can run
    /// on: force-quit and crashes kill the session's processes with
    /// the app. Never throws.
    /// </summary>
    public async Task ShutdownAsync()
    {
        try
        {
            _connectCts?.Cancel();
            _tools.KillRunningProcesses();
            await _opLock.WaitAsync();
            try { await TeardownSessionAsync(); }
            finally { _opLock.Release(); }
            await _tools.StopAdbServerAsync();
        }
        catch { /* quitting: nothing here may keep the app alive */ }
    }

    public async Task DisconnectAndRebootAsync()
    {
        // Same interlock as Stop (audit Findings 10, 11): cancel an
        // in-flight Connect, serialize on the lock, tear the session
        // down, and let nothing throw out of the About dialog's
        // click handler mid-cleanup.
        _connectCts?.Cancel();
        await _opLock.WaitAsync();
        try
        {
            await TeardownSessionAsync();

            var serial = _serial ?? await FindSerialAsync();
            if (serial == null)
            {
                SetState(EngineState.Disconnected, "The goggles are not in adb, so DayLink cannot reboot them. Power them off and on by hand.");
                return;
            }
            SetState(EngineState.Rebooting, "Rebooting the goggles back to stock...");
            await _tools.RunAsync("adb", $"-s {serial} reboot");
            var deadline = DateTime.UtcNow.AddSeconds(30);
            var vanished = false;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(2000);
                if (await FindSerialAsync() == null) { vanished = true; break; }
            }
            if (vanished)
            {
                _serial = null;
                SetState(EngineState.Disconnected, "Goggles rebooted to stock: adb, root, and the mods are off until the next Connect.");
                Say("Goggles rebooted.");
            }
            else
            {
                SetState(EngineState.Failed, "The reboot command was sent, but the goggles still show in adb. Unplug the cable and power the goggles off and on, and they will be back to stock.");
                Say("Reboot sent, but the goggles are still in adb after 30 seconds.");
            }
        }
        catch (Exception ex)
        {
            SetState(EngineState.Failed, "Something went wrong while rebooting the goggles: " + ex.Message);
            Say("Error during Disconnect & Reboot: " + ex.Message);
        }
        finally { _opLock.Release(); }
    }

    public sealed record SetupCheck(bool Toolya, bool Adb, bool Ffmpeg, string? GogglesSerial);

    /// <summary>
    /// First-run checklist facts, mirroring the Mac app's "Before you connect"
    /// card: are the engine tools in place, and can adb see the goggles?
    /// Windows has no screen-capture permission to check — one prompt fewer.
    /// </summary>
    public async Task<SetupCheck> CheckSetupAsync()
    {
        string? serial = null;
        if (_tools.Present("adb"))
        {
            try { serial = await FindSerialAsync(); }
            catch { /* adb server cold, or the DJI USB driver is missing */ }
        }
        return new SetupCheck(_tools.Present("toolya"), _tools.Present("adb"), _tools.Present("ffmpeg"), serial);
    }

    private async Task<string?> FindSerialAsync(CancellationToken ct = default)
    {
        var (_, stdout, _) = await _tools.RunAsync("adb", "devices -l", ct: ct);
        foreach (var line in stdout.Split('\n'))
            if (line.Contains("e3t_zv902"))
                return line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return null;
    }

    private async Task<bool> NatartosInstalledAsync(CancellationToken ct = default)
    {
        // The same presence check toolya's own `natartos start`
        // makes before it will run: the payload's inject.sh on
        // /vendor. Present means the one-time install has been
        // done (by any tool, this app included); absent means
        // this goggles needs first setup. The payload survives
        // reboots, so this is a one-time question per goggles.
        var (_, stdout, _) = await _tools.RunAsync("adb",
            $"-s {_serial} shell \"[ -f /vendor/natartos/inject.sh ] && echo daylink-installed || echo daylink-missing\"", ct: ct);
        return stdout.Contains("daylink-installed");
    }

    private async Task<bool> NatartosRunningAsync(CancellationToken ct = default)
    {
        // Same check the Mac launcher uses: natartos_loader present in the
        // dji_glasses process maps.
        var (_, stdout, _) = await _tools.RunAsync("adb",
            $"-s {_serial} shell \"grep -c natartos_loader /proc/$(pidof dji_glasses)/maps\"", ct: ct);
        return int.TryParse(stdout.Trim(), out var count) && count > 0;
    }
}
