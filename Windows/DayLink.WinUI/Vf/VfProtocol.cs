using System.Buffers.Binary;

namespace DayLink.WinUI.Vf;

/// <summary>
/// DUML V1 protocol core for DayLink's Goggles 2 / Integra Virtual
/// Flight path — the C# port of the tested Python reference
/// (daylink-1.1/goggles2-mode/vf_protocol.py, Batches 2–3, 46 tests).
/// Pure byte work: no I/O, no transport, no state machines.
/// VfSender owns the USB transport, the handshake state machine,
/// and the heartbeat scheduler, and uses this module.
///
/// Covered here, per DESIGN.md section 1 (goggles2-mode):
///
/// * DUML V1 packet framing: build, parse, validate, and split
///   batched packets (sections 1.1/1.2).
/// * Header CRC-8 (seed 0x77, reflected polynomial 0x8C) and packet
///   CRC-16 (seed 0x3692, reflected polynomial 0x8408, no final
///   XOR) (section 1.2).
/// * The three handshake requests — heartbeat (00/00), identity
///   (00/FF), simulator mode (0B/1A) — from PC source type 10 / ID 1
///   to goggles device type 28 (section 1.3).
/// * Reply matching, including the simulator-mode refusal status
///   0xE0 that means "Virtual Flight is not open yet"
///   (sections 1.2/1.3).
/// * The video packetizer for command 0B/53: 32-byte metadata
///   header, 978 encoded bytes per packet, global fragment counter,
///   the low-32-bits timestamp quirk, and the 56 KB frame-size
///   guard (section 1.5).
/// * One shared 16-bit sequence allocator for control and video
///   traffic that skips the sequence numbers of still-unanswered
///   control requests (section 1.2).
///
/// AMBIGUITY NOTES — carried over from the Python reference, whose
/// DESIGN.md describes behavior without fixing byte-level detail.
/// Each is also flagged at the relevant code site:
///
/// 1. Header layout. Section 1.2 lists the fields (routing header,
///    command set/ID, sequence, flags, checksums) and section 1.5
///    fixes the total framing overhead at 13 bytes, but neither
///    gives byte offsets, a start byte, or a length field. The
///    layout used here is the canonical DUML V1 layout, the one
///    layout consistent with all three documented facts: the field
///    list, exactly 13 bytes of overhead, and section 1.1's "packet
///    boundaries survive batching" (which requires an in-header
///    length). Layout: [0]=0x55 start byte; [1..2]=little-endian
///    length(10 bits)|version(6 bits, =1); [3]=header CRC-8 over
///    bytes 0..2; [4]=source (type&lt;&lt;3)|id; [5]=destination
///    (type&lt;&lt;3)|id; [6..7]=sequence little-endian; [8]=flags;
///    [9]=command set; [10]=command ID; [11..]=payload; last 2
///    bytes = CRC-16 little-endian.
/// 2. CRC-16 coverage. Section 1.2 names it the "payload CRC-16"
///    without stating its byte range. In DUML V1 the CRC-16 covers
///    the entire packet (header + payload); that is what is
///    implemented. (The header CRC-8, by contrast, can only cover
///    bytes 0..2 — it sits at byte 3.) If hardware work shows
///    otherwise, this is a one-line change in BuildPacket/
///    ParsePacket.
/// 3. Address packing. The spec gives type and ID separately
///    ("source type 10, ID 1"); the packing (type&lt;&lt;3)|id is
///    the DUML V1 convention.
/// 4. Flags byte. The spec names one flag, "acknowledgement
///    requested". The DUML V1 conventions are used: 0x80 =
///    acknowledgement requested (set on control requests), 0x40 =
///    this packet is a response (set on replies, never on our
///    requests). Video packets carry flags 0x00, per section 1.5's
///    "no acknowledgement requested".
/// 5. Request payload contents. The spec fixes the heartbeat
///    payload length (6 bytes) and the simulator-mode payload
///    length (4 bytes) but not their contents; both are sent as
///    zero bytes. The identity request payload IS specified: one
///    zero byte.
/// 6. Reply payload shape. Section 1.2 says an accepted reply
///    "carries a success status"; the DUML convention — first
///    payload byte is the status code, remaining bytes are the
///    reply data — is used. For the identity reply that means the
///    identity string starts at payload byte 1.
/// 7. Sequence numbers start at 0. The spec does not fix a
///    starting value.
/// </summary>
public static class VfProtocol
{
    // ------------------------------------------------------------------
    // Constants (DESIGN.md sections 1.2, 1.3, 1.5)
    // ------------------------------------------------------------------

    public const byte StartByte = 0x55;
    public const int ProtocolVersion = 1;
    public const int HeaderSize = 11;             // bytes 0..10
    public const int Crc16Size = 2;
    public const int FramingSize = HeaderSize + Crc16Size; // 13 bytes overhead (sec. 1.5)
    public const int MaxPacketSize = 1023;        // section 1.2

    public const int PcType = 10;                 // the PC sends from source type 10, ID 1
    public const int PcId = 1;
    public const int GogglesType = 28;            // the goggles answer at device type 28

    public const byte FlagAckRequested = 0x80;    // ambiguity note 4
    public const byte FlagIsResponse = 0x40;      // ambiguity note 4

    public const byte CmdSetGeneral = 0x00;
    public const byte CmdHeartbeat = 0x00;        // to 28/0, 6-byte payload
    public const byte CmdIdentity = 0xFF;         // to 28/1, 1-byte zero payload
    public const byte CmdSetSimulator = 0x0B;
    public const byte CmdSimulatorMode = 0x1A;    // to 28/0, 4-byte payload
    public const byte CmdVideo = 0x53;            // to 28/1, no ack requested

    public const byte StatusOk = 0x00;
    public const byte StatusVfNotOpen = 0xE0;     // simulator-mode refusal: Virtual Flight not open

    // Ambiguity note 5: lengths are documented (sec. 1.3), contents are not.
    public static readonly byte[] HeartbeatPayload = new byte[6];
    public static readonly byte[] IdentityPayload = { 0x00 };
    public static readonly byte[] SimulatorModePayload = new byte[4];

    public const int MetadataSize = 32;                    // section 1.5
    public const int VideoChunkSize = 978;                 // encoded bytes per video packet
    public const int MaxFrameBytes = 56 * 1024;            // 56 KB hard cap, section 1.5 (KB = 1024 bytes)

    public const string IdentityGoggles2 = "ZV900";        // identity strings, section 2
    public const string IdentityIntegra = "ZV901";

    // ------------------------------------------------------------------
    // CRCs (DESIGN.md section 1.2). Tables are generated from the
    // bitwise definition so the table code and the spec cannot drift
    // apart — the same construction the Python reference uses.
    // ------------------------------------------------------------------

    private static byte[] ReflectedCrc8Table()
    {
        var table = new byte[256];
        for (int value = 0; value < 256; value++)
        {
            int crc = value;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0x8C : crc >> 1;
            table[value] = (byte)(crc & 0xFF);
        }
        return table;
    }

    private static ushort[] ReflectedCrc16Table()
    {
        var table = new ushort[256];
        for (int value = 0; value < 256; value++)
        {
            int crc = value;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0x8408 : crc >> 1;
            table[value] = (ushort)(crc & 0xFFFF);
        }
        return table;
    }

    private static readonly byte[] Crc8Table = ReflectedCrc8Table();
    private static readonly ushort[] Crc16Table = ReflectedCrc16Table();

    /// <summary>Header CRC-8: seed 0x77, reflected polynomial 0x8C, no final XOR.</summary>
    public static byte Crc8(ReadOnlySpan<byte> data)
    {
        int crc = 0x77;
        foreach (byte b in data)
            crc = Crc8Table[(crc ^ b) & 0xFF];
        return (byte)crc;
    }

    /// <summary>Packet CRC-16: seed 0x3692, reflected polynomial 0x8408, no final XOR.</summary>
    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        int crc = 0x3692;
        foreach (byte b in data)
            crc = Crc16Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return (ushort)(crc & 0xFFFF);
    }

    // ------------------------------------------------------------------
    // Packet build / parse (ambiguity notes 1–4 cover the layout)
    // ------------------------------------------------------------------

    /// <summary>Raised when a byte string is not a valid DUML V1 packet.</summary>
    public sealed class PacketException : Exception
    {
        public PacketException(string message) : base(message) { }
    }

    public sealed record Packet(
        int SrcType, int SrcId, int DstType, int DstId,
        ushort Seq, byte Flags, byte CmdSet, byte CmdId, byte[] Payload)
    {
        public bool IsResponse => (Flags & FlagIsResponse) != 0;
        public bool AckRequested => (Flags & FlagAckRequested) != 0;
    }

    private static byte PackAddress(int devType, int devId)
    {
        if (devType is < 0 or > 0x1F || devId is < 0 or > 0x07)
            throw new ArgumentOutOfRangeException(nameof(devType), $"address out of range: type={devType} id={devId}");
        return (byte)((devType << 3) | devId);
    }

    /// <summary>Serialize one DUML V1 packet, checksums included.</summary>
    public static byte[] BuildPacket(
        int dstType, int dstId, byte cmdSet, byte cmdId,
        ReadOnlySpan<byte> payload, ushort seq, byte flags,
        int srcType = PcType, int srcId = PcId)
    {
        int total = FramingSize + payload.Length;
        if (total > MaxPacketSize)
            throw new ArgumentException($"packet would be {total} bytes; maximum is {MaxPacketSize}");
        var packet = new byte[total];
        packet[0] = StartByte;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(1), (ushort)((ProtocolVersion << 10) | total));
        packet[3] = Crc8(packet.AsSpan(0, 3)); // CRC-8 over bytes 0..2, sits at byte 3
        packet[4] = PackAddress(srcType, srcId);
        packet[5] = PackAddress(dstType, dstId);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6), seq);
        packet[8] = flags;
        packet[9] = cmdSet;
        packet[10] = cmdId;
        payload.CopyTo(packet.AsSpan(HeaderSize));
        // Ambiguity note 2: CRC-16 over the entire packet built so far.
        BinaryPrimitives.WriteUInt16LittleEndian(
            packet.AsSpan(total - Crc16Size), Crc16(packet.AsSpan(0, total - Crc16Size)));
        return packet;
    }

    /// <summary>
    /// Parse and validate one complete DUML V1 packet. Throws
    /// PacketException on a bad start byte, a length field that does
    /// not match the buffer, or either checksum failing.
    /// </summary>
    public static Packet ParsePacket(ReadOnlySpan<byte> data)
    {
        if (data.Length < FramingSize)
            throw new PacketException($"packet too short: {data.Length} bytes");
        if (data[0] != StartByte)
            throw new PacketException($"bad start byte 0x{data[0]:X2}");
        ushort lengthAndVersion = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(1));
        int total = lengthAndVersion & 0x03FF;
        int version = lengthAndVersion >> 10;
        if (version != ProtocolVersion)
            throw new PacketException($"unsupported version field {version}");
        if (total != data.Length)
            throw new PacketException($"length field says {total} bytes, buffer has {data.Length}");
        if (Crc8(data.Slice(0, 3)) != data[3])
            throw new PacketException("header CRC-8 mismatch");
        ushort expectedCrc16 = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(total - 2));
        if (Crc16(data.Slice(0, total - 2)) != expectedCrc16)
            throw new PacketException("packet CRC-16 mismatch");
        return new Packet(
            SrcType: data[4] >> 3, SrcId: data[4] & 0x07,
            DstType: data[5] >> 3, DstId: data[5] & 0x07,
            Seq: BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(6)),
            Flags: data[8],
            CmdSet: data[9],
            CmdId: data[10],
            Payload: data.Slice(HeaderSize, total - Crc16Size - HeaderSize).ToArray());
    }

    /// <summary>
    /// Split a received byte stream into complete packets. Section
    /// 1.1: writes may batch several packets into one transfer and
    /// packet boundaries survive batching — the in-header length
    /// field is what makes that work. Returns (packets, remainder):
    /// packets is a list of raw packet byte strings (validate each
    /// with ParsePacket), remainder is the trailing partial packet
    /// (possibly empty) to prepend to the next read. Bytes before a
    /// start byte are dropped.
    /// </summary>
    public static (List<byte[]> Packets, byte[] Remainder) SplitPackets(byte[] buffer)
    {
        var packets = new List<byte[]>();
        int pos = 0;
        int end = buffer.Length;
        while (pos < end)
        {
            int start = Array.IndexOf(buffer, StartByte, pos);
            if (start < 0)
                return (packets, Array.Empty<byte>());
            if (end - start < 3)
                return (packets, buffer.AsSpan(start).ToArray());
            int total = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(start + 1)) & 0x03FF;
            if (total < FramingSize || total > MaxPacketSize)
            {
                pos = start + 1; // not a real start byte; keep scanning
                continue;
            }
            if (end - start < total)
                return (packets, buffer.AsSpan(start).ToArray());
            packets.Add(buffer.AsSpan(start, total).ToArray());
            pos = start + total;
        }
        return (packets, Array.Empty<byte>());
    }

    // ------------------------------------------------------------------
    // Sequence allocation (section 1.2): one 16-bit allocator shared
    // by control and video; sequences of still-unanswered control
    // requests are skipped.
    // ------------------------------------------------------------------

    /// <summary>
    /// Hands out 16-bit DUML sequence numbers. Allocate() is for
    /// traffic that expects no reply (video). AllocateControl()
    /// additionally records the number as outstanding until
    /// Release() is called; every allocation skips outstanding
    /// numbers, so a control reply can always be matched
    /// unambiguously. Numbers increase monotonically (wrapping
    /// 0xFFFF → 0); a released number is not reused until the
    /// counter wraps back around to it. Internally locked: the
    /// Python reference relies on the GIL for the same safety (its
    /// session thread allocates control sequences while the feed
    /// thread allocates video sequences); the lock is the C# shape
    /// of that guarantee, and it changes no allocation order.
    /// </summary>
    public sealed class SequenceAllocator
    {
        private ushort _next;
        private readonly HashSet<ushort> _outstanding = new();
        private readonly object _lock = new();

        public SequenceAllocator(ushort start = 0)
        {
            // Ambiguity note 7: the spec does not fix a starting value.
            _next = start;
        }

        private ushort Take()
        {
            for (int i = 0; i < 0x10000; i++)
            {
                ushort seq = _next;
                _next = (ushort)((_next + 1) & 0xFFFF);
                if (!_outstanding.Contains(seq))
                    return seq;
            }
            throw new InvalidOperationException("all 65536 sequence numbers are outstanding");
        }

        public ushort Allocate()
        {
            lock (_lock) return Take();
        }

        public ushort AllocateControl()
        {
            lock (_lock)
            {
                ushort seq = Take();
                _outstanding.Add(seq);
                return seq;
            }
        }

        public void Release(ushort seq)
        {
            lock (_lock) _outstanding.Remove(seq);
        }

        public bool IsOutstanding(ushort seq)
        {
            lock (_lock) return _outstanding.Contains(seq);
        }
    }

    // ------------------------------------------------------------------
    // Handshake requests (section 1.3) and reply matching (1.2/1.3)
    // ------------------------------------------------------------------

    public sealed record ControlRequest(byte[] Packet, ushort Seq, byte CmdSet, byte CmdId);

    private static ControlRequest BuildRequest(
        SequenceAllocator allocator, int dstId, byte cmdSet, byte cmdId, byte[] payload)
    {
        ushort seq = allocator.AllocateControl();
        byte[] packet = BuildPacket(GogglesType, dstId, cmdSet, cmdId, payload, seq, FlagAckRequested);
        return new ControlRequest(packet, seq, cmdSet, cmdId);
    }

    /// <summary>Step 2 of the handshake; also the session keepalive (section 1.4).</summary>
    public static ControlRequest BuildHeartbeatRequest(SequenceAllocator allocator) =>
        BuildRequest(allocator, dstId: 0, CmdSetGeneral, CmdHeartbeat, HeartbeatPayload);

    /// <summary>Step 3: the reply's data names the exact model (section 2).</summary>
    public static ControlRequest BuildIdentityRequest(SequenceAllocator allocator) =>
        BuildRequest(allocator, dstId: 1, CmdSetGeneral, CmdIdentity, IdentityPayload);

    /// <summary>Step 4: success completes the handshake; refusal means
    /// the user has not opened Virtual Flight on the goggles yet (step 5).</summary>
    public static ControlRequest BuildSimulatorModeRequest(SequenceAllocator allocator) =>
        BuildRequest(allocator, dstId: 0, CmdSetSimulator, CmdSimulatorMode, SimulatorModePayload);

    public enum ReplyOutcome
    {
        Success,
        RefusedVfNotOpen,
        Error,       // matched reply, other nonzero status
        NotAReply,   // route/cmd/seq/flags do not match
    }

    public sealed record ReplyResult(ReplyOutcome Outcome, byte? Status, byte[] Data);

    /// <summary>
    /// Classify a parsed packet against an outstanding control
    /// request. Acceptance follows section 1.2: route, command
    /// set/ID, and sequence must all match the request, the packet
    /// must be a response, and success requires status 0x00. A
    /// simulator-mode request answered with status 0xE0 — by any of
    /// the goggles' device IDs, per section 1.3 step 5 — is the
    /// distinct RefusedVfNotOpen outcome, a normal waiting state.
    /// </summary>
    public static ReplyResult MatchReply(Packet packet, ControlRequest request)
    {
        if (packet.SrcType != GogglesType
            || packet.DstType != PcType || packet.DstId != PcId
            || packet.CmdSet != request.CmdSet
            || packet.CmdId != request.CmdId
            || packet.Seq != request.Seq
            || !packet.IsResponse)
            return new ReplyResult(ReplyOutcome.NotAReply, null, Array.Empty<byte>());
        if (packet.Payload.Length == 0)
            return new ReplyResult(ReplyOutcome.Error, null, Array.Empty<byte>());
        // Ambiguity note 6: first payload byte is the status, rest is data.
        byte status = packet.Payload[0];
        byte[] data = packet.Payload.AsSpan(1).ToArray();
        if (status == StatusOk)
            return new ReplyResult(ReplyOutcome.Success, status, data);
        if (status == StatusVfNotOpen
            && request.CmdSet == CmdSetSimulator
            && request.CmdId == CmdSimulatorMode)
            return new ReplyResult(ReplyOutcome.RefusedVfNotOpen, status, data);
        return new ReplyResult(ReplyOutcome.Error, status, data);
    }

    /// <summary>Extract the identity string from an identity reply's
    /// data (the reply payload after its status byte). E.g. "E3T ZV900 …".</summary>
    public static string ParseIdentity(byte[] data) =>
        System.Text.Encoding.ASCII.GetString(data).Trim('\0').Trim();

    /// <summary>"goggles2", "integra", or "unknown", per the section 2 table.</summary>
    public static string IdentifyModel(string identity)
    {
        if (identity.Contains(IdentityGoggles2)) return "goggles2";
        if (identity.Contains(IdentityIntegra)) return "integra";
        return "unknown";
    }

    // ------------------------------------------------------------------
    // Video packetizer (section 1.5)
    // ------------------------------------------------------------------

    public enum FrameDecision
    {
        Send,
        // The frame exceeded the 56 KB cap: drop it and have the
        // encoder produce a fresh keyframe instead. The core never
        // encodes; it only reports the decision for the sender.
        DropNeedsKeyframe,
    }

    public sealed record FrameResult(FrameDecision Decision, List<byte[]> Packets);

    /// <summary>
    /// Section 1.5's timestamp quirk, reproduced exactly: keep only
    /// the low 32 bits of the Unix time in milliseconds, interpret
    /// them as a signed 32-bit value, and sign-extend back to 64
    /// bits. (In C# the (int) cast on the low bits does exactly the
    /// signed reinterpretation, and the widening back to long
    /// sign-extends.)
    /// </summary>
    private static long VfTimestamp(long unixMs)
    {
        uint low = (uint)(unixMs & 0xFFFFFFFF);
        return (int)low;
    }

    /// <summary>
    /// Splits encoded H.264 access units into 0B/53 DUML packets.
    /// Input is one access unit per call, already prepared per
    /// section 1.5 (Annex B, access-unit delimiters and filler NALs
    /// stripped — that preparation is the sender's job, not the
    /// core's). Sequence numbers come from the shared allocator, so
    /// video traffic never reuses the sequence of an unanswered
    /// control request.
    /// </summary>
    public sealed class VideoPacketizer
    {
        private readonly SequenceAllocator _allocator;
        private uint _fragmentCounter;

        public VideoPacketizer(SequenceAllocator allocator, uint fragmentCounterStart = 0)
        {
            _allocator = allocator;
            _fragmentCounter = fragmentCounterStart & 0xFFFFFFFF;
        }

        /// <summary>The counter value the next emitted packet will carry.</summary>
        public uint FragmentCounter => _fragmentCounter;

        /// <summary>
        /// Packetize one access unit, or report the oversize
        /// decision. Frames larger than 56 KB are never emitted
        /// (section 1.5): the result is DropNeedsKeyframe with no
        /// packets, and neither the fragment counter nor the
        /// sequence allocator advances.
        /// </summary>
        public FrameResult Packetize(byte[] frame, long? timestampMs = null)
        {
            if (frame.Length > MaxFrameBytes)
                return new FrameResult(FrameDecision.DropNeedsKeyframe, new List<byte[]>());
            long ts = timestampMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var chunks = new List<byte[]>();
            for (int i = 0; i < frame.Length; i += VideoChunkSize)
            {
                int len = Math.Min(VideoChunkSize, frame.Length - i);
                chunks.Add(frame.AsSpan(i, len).ToArray());
            }
            // An empty frame yields no chunks and therefore no
            // packets; the spec does not cover empty access units,
            // and sending nothing is the harmless literal reading.
            bool multiFragment = chunks.Count > 1;
            var packets = new List<byte[]>();
            for (int index = 0; index < chunks.Count; index++)
            {
                byte[] chunk = chunks[index];
                var metadata = new byte[MetadataSize];
                // Layout per section 1.5; flag bytes are literal
                // 0/1. The "spans multiple fragments" flag describes
                // the frame, so it is set on every fragment of a
                // multi-fragment frame.
                metadata[1] = (byte)(multiFragment ? 1 : 0);
                metadata[2] = (byte)(index == chunks.Count - 1 ? 1 : 0);
                BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(4), _fragmentCounter);
                BinaryPrimitives.WriteInt64LittleEndian(metadata.AsSpan(8), VfTimestamp(ts));
                BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(16), MetadataSize);
                BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(20), (uint)chunk.Length);
                metadata[24] = (byte)(index == 0 ? 1 : 0);
                var payload = new byte[MetadataSize + chunk.Length];
                metadata.CopyTo(payload, 0);
                chunk.CopyTo(payload, MetadataSize);
                packets.Add(BuildPacket(
                    GogglesType, 1, CmdSetSimulator, CmdVideo,
                    payload, _allocator.Allocate(),
                    flags: 0)); // section 1.5: no acknowledgement requested
                _fragmentCounter = (_fragmentCounter + 1) & 0xFFFFFFFF;
            }
            return new FrameResult(FrameDecision.Send, packets);
        }
    }
}
