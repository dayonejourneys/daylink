namespace DayLink.WinUI.Vf;

/// <summary>
/// Virtual Flight sender for DayLink's Goggles 2 / Integra path —
/// the C# port of the tested Python reference
/// (daylink-1.1/goggles2-mode/vf_sender.py, Batch 3). The wire
/// protocol itself lives in VfProtocol (the Batch 2 port) and is
/// used, not duplicated. The spec behind both is DESIGN.md in the
/// goggles2-mode folder.
///
/// What this class owns (DESIGN.md sections 1.3, 1.4, 1.5, 4.2, 4.3):
///
/// * A transport interface (IVfTransport). The real USB transport
///   is WinUsbVfTransport (WinUSB over interface MI04);
///   tests use a scripted fake implementing the same interface.
/// * The handshake state machine: heartbeat → identity → simulator
///   mode. A simulator-mode refusal (status 0xE0) — or no answer at
///   all — is the normal "Virtual Flight is not open yet" waiting
///   state (section 1.3 step 5): the sender keeps heartbeating and
///   keeps retrying. It is never treated as a fatal error.
/// * The 500 ms heartbeat keepalive for the whole session
///   (section 1.4). If heartbeats stop being answered once contact
///   has been established, the session is dead: the sender stops
///   and reports the disconnect. There is NO auto-reconnect — a
///   dead session stays dead until the user taps Connect again
///   (Brock's recorded decision for this path).
/// * Access-unit preparation: Annex-B AUD (type 9) and filler
///   (type 12) NAL units are stripped here, per section 1.5;
///   SPS/PPS and picture NALs pass through unchanged. Packetizing
///   (with the 56 KB guard) is VfProtocol's VideoPacketizer. On
///   DropNeedsKeyframe the frame is dropped, counted, and surfaced
///   via SendFrame's result / NeedsKeyframe / the KeyframeRequests
///   stat so the app/encoder side can force a fresh keyframe.
/// * Send-side-only stats (section 4.3): this path has no
///   frame-shown feedback of any kind, and the stats never pretend
///   otherwise.
///
/// Teardown is section 1.6: there is no "end session" message.
/// Stopping means stop sending video, stop heartbeats, release the
/// transport.
///
/// Sender-side choices the spec leaves open (flagged, not hidden —
/// the same values the Python reference chose): reply-wait timeout
/// per control attempt (0.4 s), simulator-mode retry interval while
/// waiting (1.0 s), how many consecutive missed heartbeats declare
/// the session dead (4, i.e. ~2 s), and write batching: a frame's
/// packets are written in batches of at most 16 KiB, the batch size
/// section 1.1 documents as proven; a frame's last partial batch is
/// flushed immediately rather than held.
/// </summary>
public interface IVfTransport
{
    /// <summary>Send one chunk of bytes; the sender batches packets
    /// into writes of at most VfSender.WriteBatchBytes.</summary>
    void Write(byte[] data);

    /// <summary>Block for up to timeoutSeconds and return whatever
    /// bytes arrived (possibly none, possibly several batched
    /// packets — packet boundaries are recovered from the stream by
    /// the sender).</summary>
    byte[] Read(double timeoutSeconds);

    void Close();
}

public static class VfAccessUnit
{
    public const int NalAud = 9;      // access-unit delimiter (stripped, sec. 1.5)
    public const int NalFiller = 12;  // filler data (stripped, section 1.5)
    public const int NalIdr = 5;

    /// <summary>
    /// Split an Annex-B access unit into (prefix, nal) pairs.
    /// prefix is the start code as it appeared (3 or 4 bytes); nal
    /// is the NAL unit bytes after it, up to the next start code.
    /// Bytes before the first start code are not part of any NAL
    /// unit. (A direct port of the reference's _split_nals,
    /// including its 4-byte-start-code rule: a 00 00 01 preceded by
    /// a zero byte that is not itself the tail of the previous
    /// start code is a 4-byte start code.)
    /// </summary>
    public static List<(byte[] Prefix, byte[] Nal)> SplitNals(byte[] au)
    {
        var starts = new List<(int Start, int Len)>();
        int i = 0;
        int n = au.Length;
        while (i + 3 <= n)
        {
            if (au[i] == 0 && au[i + 1] == 0 && au[i + 2] == 1)
            {
                if (i > 0 && au[i - 1] == 0 && (starts.Count == 0 || starts[^1].Start + starts[^1].Len <= i - 1))
                    starts.Add((i - 1, 4));
                else
                    starts.Add((i, 3));
                i += 3;
            }
            else
            {
                i += 1;
            }
        }
        var nals = new List<(byte[] Prefix, byte[] Nal)>();
        for (int index = 0; index < starts.Count; index++)
        {
            var (scStart, scLen) = starts[index];
            int end = index + 1 < starts.Count ? starts[index + 1].Start : n;
            nals.Add((au.AsSpan(scStart, scLen).ToArray(),
                      au.AsSpan(scStart + scLen, end - (scStart + scLen)).ToArray()));
        }
        return nals;
    }

    /// <summary>
    /// Remove AUD and filler NAL units from one Annex-B access
    /// unit. Everything else — SPS, PPS, slice NALs, and their
    /// original start codes — passes through byte for byte
    /// (DESIGN.md section 1.5).
    /// </summary>
    public static byte[] StripAccessUnit(byte[] au)
    {
        using var stream = new MemoryStream();
        foreach (var (prefix, nal) in SplitNals(au))
        {
            if (nal.Length == 0) continue;
            int nalType = nal[0] & 0x1F;
            if (nalType is NalAud or NalFiller) continue;
            stream.Write(prefix, 0, prefix.Length);
            stream.Write(nal, 0, nal.Length);
        }
        return stream.ToArray();
    }

    /// <summary>True when the access unit carries an IDR slice (NAL type 5).</summary>
    public static bool AuHasIdr(byte[] au) =>
        SplitNals(au).Any(pair => pair.Nal.Length > 0 && (pair.Nal[0] & 0x1F) == NalIdr);
}

public enum VfSenderState
{
    Idle,
    Connecting,       // heartbeat / identity phase
    WaitingForVf,     // simulator mode refused/absent
    Streaming,
    Disconnected,     // heartbeats stopped being answered
    Stopped,
}

public enum VfSendResult
{
    Sent,
    DroppedNeedsKeyframe,
    NotStreaming,
}

/// <summary>Send-side session statistics (DESIGN.md section 4.3).</summary>
public sealed class VfSenderStats
{
    public long FramesSent;
    public long FramesDroppedOversize;
    public long KeyframeRequests;
    public long PacketsSent;
    public long BytesSent;
    public long HeartbeatsSent;
    public long HeartbeatsAnswered;
    public long HeartbeatsMissedTotal;
    public long HeartbeatsMissedConsecutive;
    public double? LastHeartbeatRttMs;
    public string Identity = "";  // raw identity string, once known
    public string Model = "";     // 'goggles2' / 'integra' / 'unknown'

    public VfSenderStats Snapshot() => (VfSenderStats)MemberwiseClone();
}

public sealed class VfSender
{
    public const double HeartbeatIntervalSeconds = 0.5;   // DESIGN.md section 1.4
    public const double ReplyTimeoutSeconds = 0.4;        // per control attempt; sender-side choice
    public const double SimRetryIntervalSeconds = 1.0;    // while waiting for Virtual Flight to open
    public const int MaxMissedHeartbeats = 4;             // consecutive misses before "session dead"
    public const int WriteBatchBytes = 16 * 1024;         // section 1.1: 16 KiB writes are proven
    public const double ReadPollTimeoutSeconds = 0.05;    // section 1.1: 50 ms read polls are proven

    private readonly IVfTransport _transport;
    private readonly double _heartbeatInterval;
    private readonly double _replyTimeout;
    private readonly double _simRetryInterval;
    private readonly int _maxMissedHeartbeats;
    private readonly Action<string> _log;

    private readonly VfProtocol.SequenceAllocator _allocator = new();
    private readonly VfProtocol.VideoPacketizer _packetizer;

    private VfSenderState _state = VfSenderState.Idle;
    private readonly object _stateLock = new();
    private readonly VfSenderStats _stats = new();
    private readonly object _statsLock = new();
    private bool _needsKeyframe;

    private sealed class PendingReply
    {
        public required VfProtocol.ControlRequest Request;
        public VfProtocol.ReplyResult? Result;
        public readonly ManualResetEventSlim Event = new(false);
    }

    private readonly Dictionary<ushort, PendingReply> _pending = new();
    private readonly object _pendingLock = new();
    private readonly object _writeLock = new();

    private readonly ManualResetEventSlim _stopEvent = new(false);
    private Thread? _readerThread;
    private Thread? _sessionThread;
    private bool _contactEstablished;   // at least one heartbeat answered

    /// <summary>Raised on every state transition (sender threads).</summary>
    public event Action<VfSenderState>? StateChanged;

    public VfSender(IVfTransport transport,
                    double heartbeatInterval = HeartbeatIntervalSeconds,
                    double replyTimeout = ReplyTimeoutSeconds,
                    double simRetryInterval = SimRetryIntervalSeconds,
                    int maxMissedHeartbeats = MaxMissedHeartbeats,
                    Action<string>? log = null)
    {
        _transport = transport;
        _heartbeatInterval = heartbeatInterval;
        _replyTimeout = replyTimeout;
        _simRetryInterval = simRetryInterval;
        _maxMissedHeartbeats = maxMissedHeartbeats;
        _log = log ?? (_ => { });
        _packetizer = new VfProtocol.VideoPacketizer(_allocator);
    }

    // -- public state ---------------------------------------------------

    public VfSenderState State
    {
        get { lock (_stateLock) return _state; }
    }

    public VfSenderStats Stats
    {
        get { lock (_statsLock) return _stats.Snapshot(); }
    }

    /// <summary>True after an oversized frame was dropped, until an
    /// access unit carrying an IDR is sent. The encoder side should
    /// force a fresh keyframe as soon as it sees this.</summary>
    public bool NeedsKeyframe
    {
        get { lock (_statsLock) return _needsKeyframe; }
    }

    public bool WaitForState(VfSenderState state, double timeoutSeconds)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            if (State == state) return true;
            if (_stopEvent.IsSet && state is not (VfSenderState.Stopped or VfSenderState.Disconnected))
                return false;
            Thread.Sleep(5);
        }
        return State == state;
    }

    // -- lifecycle --------------------------------------------------------

    public void Start()
    {
        if (_sessionThread is not null)
            throw new InvalidOperationException("sender already started");
        SetState(VfSenderState.Connecting);
        _readerThread = new Thread(ReaderLoop) { Name = "vf-reader", IsBackground = true };
        _sessionThread = new Thread(SessionLoop) { Name = "vf-session", IsBackground = true };
        _readerThread.Start();
        _sessionThread.Start();
    }

    /// <summary>End the session (DESIGN.md section 1.6): stop video,
    /// stop heartbeats, release the transport. No teardown message exists.</summary>
    public void Stop()
    {
        _stopEvent.Set();
        _sessionThread?.Join(TimeSpan.FromSeconds(2));
        _readerThread?.Join(TimeSpan.FromSeconds(2));
        try { _transport.Close(); } catch { /* teardown never throws */ }
        if (State != VfSenderState.Disconnected)
            SetState(VfSenderState.Stopped);
    }

    public bool IsRunning => _sessionThread is { IsAlive: true };

    // -- video --------------------------------------------------------------

    /// <summary>
    /// Send one encoded Annex-B H.264 access unit. AUD and filler
    /// NALs are stripped first (section 1.5). An oversized frame is
    /// dropped — never emitted — and reported as
    /// DroppedNeedsKeyframe so the caller can force a fresh
    /// keyframe from the encoder.
    /// </summary>
    public VfSendResult SendFrame(byte[] au)
    {
        if (State != VfSenderState.Streaming)
            return VfSendResult.NotStreaming;
        byte[] prepared = VfAccessUnit.StripAccessUnit(au);
        if (prepared.Length == 0)
            return VfSendResult.Sent;  // nothing but AUD/filler: nothing to send
        var result = _packetizer.Packetize(prepared);
        if (result.Decision == VfProtocol.FrameDecision.DropNeedsKeyframe)
        {
            lock (_statsLock)
            {
                _stats.FramesDroppedOversize += 1;
                _stats.KeyframeRequests += 1;
                _needsKeyframe = true;
            }
            return VfSendResult.DroppedNeedsKeyframe;
        }
        WritePackets(result.Packets);
        lock (_statsLock)
        {
            _stats.FramesSent += 1;
            _stats.PacketsSent += result.Packets.Count;
            _stats.BytesSent += result.Packets.Sum(p => (long)p.Length);
            if (VfAccessUnit.AuHasIdr(prepared))
                _needsKeyframe = false;
        }
        return VfSendResult.Sent;
    }

    /// <summary>Write a frame's packets in batches of at most
    /// 16 KiB (section 1.1); the final partial batch goes out immediately.</summary>
    private void WritePackets(List<byte[]> packets)
    {
        lock (_writeLock)
        {
            var batch = new List<byte>();
            foreach (byte[] packet in packets)
            {
                if (batch.Count + packet.Length > WriteBatchBytes && batch.Count > 0)
                {
                    _transport.Write(batch.ToArray());
                    batch = new List<byte>();
                }
                batch.AddRange(packet);
            }
            if (batch.Count > 0)
                _transport.Write(batch.ToArray());
        }
    }

    private void Write(byte[] data)
    {
        lock (_writeLock)
            _transport.Write(data);
    }

    // -- reader thread: demultiplex replies to pending requests -----------

    private void ReaderLoop()
    {
        byte[] buffer = Array.Empty<byte>();
        while (!_stopEvent.IsSet)
        {
            byte[] chunk;
            try { chunk = _transport.Read(ReadPollTimeoutSeconds); }
            catch { chunk = Array.Empty<byte>(); }
            if (chunk.Length == 0) continue;
            buffer = buffer.Concat(chunk).ToArray();
            var (rawPackets, remainder) = VfProtocol.SplitPackets(buffer);
            buffer = remainder;
            foreach (byte[] raw in rawPackets)
            {
                VfProtocol.Packet packet;
                try { packet = VfProtocol.ParsePacket(raw); }
                catch (VfProtocol.PacketException) { continue; }  // not a valid DUML packet
                Dispatch(packet);
            }
        }
    }

    private void Dispatch(VfProtocol.Packet packet)
    {
        PendingReply? pending;
        lock (_pendingLock)
            _pending.TryGetValue(packet.Seq, out pending);
        if (pending is null) return;
        var result = VfProtocol.MatchReply(packet, pending.Request);
        if (result.Outcome == VfProtocol.ReplyOutcome.NotAReply) return;
        pending.Result = result;
        pending.Event.Set();
    }

    // -- control exchanges (session thread only) ----------------------------

    /// <summary>Send one control request and wait for its matched
    /// reply. Returns the ReplyResult, or null on timeout.</summary>
    private VfProtocol.ReplyResult? Exchange(VfProtocol.ControlRequest request, double timeoutSeconds)
    {
        var pending = new PendingReply { Request = request };
        lock (_pendingLock)
            _pending[request.Seq] = pending;
        try
        {
            Write(request.Packet);
            if (pending.Event.Wait(TimeSpan.FromSeconds(timeoutSeconds)))
                return pending.Result;
            return null;
        }
        finally
        {
            lock (_pendingLock)
                _pending.Remove(request.Seq);
            _allocator.Release(request.Seq);
        }
    }

    /// <summary>One heartbeat exchange; updates heartbeat health
    /// stats. Returns true when the goggles answered successfully.</summary>
    private bool HeartbeatOnce()
    {
        var request = VfProtocol.BuildHeartbeatRequest(_allocator);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (_statsLock)
            _stats.HeartbeatsSent += 1;
        var result = Exchange(request, _replyTimeout);
        bool answered = result is { Outcome: VfProtocol.ReplyOutcome.Success };
        lock (_statsLock)
        {
            if (answered)
            {
                _contactEstablished = true;
                _stats.HeartbeatsAnswered += 1;
                _stats.HeartbeatsMissedConsecutive = 0;
                _stats.LastHeartbeatRttMs =
                    System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }
            else
            {
                _stats.HeartbeatsMissedTotal += 1;
                _stats.HeartbeatsMissedConsecutive += 1;
            }
        }
        return answered;
    }

    /// <summary>Section 1.4: once contact exists, heartbeats that
    /// stop being answered mean the session is dead. Before first
    /// contact the handshake simply keeps retrying (the app
    /// supervises the overall connect attempt, as it does on the
    /// Goggles 3 path).</summary>
    private bool SessionDead()
    {
        if (!_contactEstablished) return false;
        lock (_statsLock)
            return _stats.HeartbeatsMissedConsecutive >= _maxMissedHeartbeats;
    }

    // -- session thread: handshake, then keepalive for the session's life --

    private void SetState(VfSenderState state)
    {
        lock (_stateLock)
            _state = state;
        StateChanged?.Invoke(state);
    }

    /// <summary>Sleep out the remainder of one heartbeat interval.</summary>
    private void Pace(long startedTimestamp)
    {
        double remaining = _heartbeatInterval
            - System.Diagnostics.Stopwatch.GetElapsedTime(startedTimestamp).TotalSeconds;
        if (remaining > 0)
            _stopEvent.Wait(TimeSpan.FromSeconds(remaining));
    }

    private void SessionLoop()
    {
        // Phase 1: heartbeat contact (handshake step 2, DESIGN.md 1.3).
        while (!_stopEvent.IsSet)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            if (HeartbeatOnce()) break;
            Pace(started);
        }
        if (_stopEvent.IsSet) return;

        // Phase 2: identity (step 3) — the reply names the model.
        while (!_stopEvent.IsSet)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var request = VfProtocol.BuildIdentityRequest(_allocator);
            var result = Exchange(request, _replyTimeout);
            if (result is { Outcome: VfProtocol.ReplyOutcome.Success })
            {
                string identity = VfProtocol.ParseIdentity(result.Data);
                lock (_statsLock)
                {
                    _stats.Identity = identity;
                    _stats.Model = VfProtocol.IdentifyModel(identity);
                }
                _log($"virtual flight: goggles identified as {(identity.Length > 0 ? identity : "unknown")}");
                break;
            }
            // Keep the keepalive warm while retrying, per section
            // 1.4's session-long cadence.
            HeartbeatOnce();
            Pace(started);
        }
        if (_stopEvent.IsSet) return;

        // Phase 3: simulator mode (step 4), then keepalive forever.
        // Refusal or silence here is the step-5 waiting state, not
        // an error: keep heartbeating, keep retrying.
        bool announcedWaiting = false;
        double lastSimAttempt = 0.0;   // monotonic seconds; 0 = never attempted
        var phaseStart = System.Diagnostics.Stopwatch.GetTimestamp();
        while (!_stopEvent.IsSet)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            double nowSeconds = System.Diagnostics.Stopwatch.GetElapsedTime(phaseStart).TotalSeconds;
            HeartbeatOnce();
            if (SessionDead())
            {
                SetState(VfSenderState.Disconnected);
                _log("virtual flight: goggles stopped answering heartbeats — session ended");
                return;
            }
            if (State != VfSenderState.Streaming && (
                    nowSeconds - lastSimAttempt >= _simRetryInterval
                    || lastSimAttempt == 0.0))
            {
                lastSimAttempt = nowSeconds;
                var request = VfProtocol.BuildSimulatorModeRequest(_allocator);
                var result = Exchange(request, _replyTimeout);
                if (result is { Outcome: VfProtocol.ReplyOutcome.Success })
                {
                    SetState(VfSenderState.Streaming);
                    _log("virtual flight: simulator mode accepted — video is flowing");
                }
                else if (State != VfSenderState.WaitingForVf)
                {
                    SetState(VfSenderState.WaitingForVf);
                    if (!announcedWaiting)
                    {
                        announcedWaiting = true;
                        _log("virtual flight: waiting — on the goggles, open More → DJI Virtual Flight");
                    }
                }
            }
            Pace(started);
        }
    }
}
