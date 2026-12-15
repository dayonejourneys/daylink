using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DayLink.WinUI.Vf;

/// <summary>
/// WinUSB transport for DayLink's Goggles 2 / Integra Virtual Flight
/// path on Windows — the counterpart of the Mac's libusb transport
/// (daylink-1.1/goggles2-mode/vf_libusb_transport.py), written
/// against the WinUSB API directly instead of libusb.
///
/// Why WinUSB is enough here (the driver question, settled at the
/// desk — see README-DJI.md for the full reasoning): the Virtual
/// Flight interface is MI_04 (vendor class/subclass/protocol
/// FF/43/01, bulk OUT 0x04, bulk IN 0x85) — the SAME interface and
/// endpoints toolya's DUML handshake uses on the Goggles 3 path,
/// and that handshake is field-proven through DayLink's own WinUSB
/// binding (Dec 12, 2026: "handshake ok (iface 4)" through
/// DayLink's driver package, after the self-setup installed it).
/// DayLink's INF binds exactly this interface to the inbox
/// winusb.sys and registers the standard WinUSB interface GUID, so
/// this transport enumerates that GUID, opens the MI_04 device
/// node, and talks WinUsb_ReadPipe / WinUsb_WritePipe. The
/// reference Windows senders used DJI's driver because they are
/// built on libusb, whose Windows backends need a libusb-compatible
/// binding; this port does not use libusb. When the binding is
/// missing (a fresh machine), the device still enumerates in
/// SetupAPI but no WinUSB interface path opens — the probe reports
/// CouldNotOpen and the app offers the same one-time setup the
/// Goggles 3 path offers, because it installs exactly this binding.
///
/// What the desk cannot settle (stated plainly): that the goggles'
/// firmware treats WinUSB-API bulk traffic identically to
/// libusb-over-DJI-driver traffic. Bulk transfers are bulk
/// transfers and the DUML handshake already proves the pipe, but
/// the Virtual Flight session itself over this stack is
/// UNVERIFIED until a Goggles 2 or Integra is on the desk.
///
/// Read semantics (DESIGN.md section 1.1, mirroring the libusb
/// transport's contract): a read is one bulk transfer with the
/// caller's timeout. A timeout is normal between replies: whatever
/// bytes arrived are returned (possibly none). The IN pipe carries
/// AUTO_CLEAR_STALL, the WinUSB equivalent of the reference's
/// clear-halt-after-a-timed-out-read discipline (section 1.1
/// documents the halt clear as required or the link wedges). Other
/// read errors return what arrived too — the sender's heartbeat
/// bookkeeping is what declares a session dead, not the transport.
/// </summary>
public sealed class WinUsbVfTransport : IVfTransport
{
    // Constants (DESIGN.md sections 1.1, 2)
    public const ushort UsbVid = 0x2CA3;
    public const ushort UsbPid = 0x0020;
    public const byte InterfaceClass = 0xFF;
    public const byte InterfaceSubclass = 0x43;
    public const byte InterfaceProtocol = 0x01;
    public const byte EndpointOut = 0x04;
    public const byte EndpointIn = 0x85;

    private const int ReadBufferBytes = 16 * 1024;
    private const int WriteTimeoutMs = 1000;

    // The interface GUIDs DayLink's INF registers for MI_04
    // (driver/DayLinkGoggles.inf): the standard WinUSB interface
    // GUID first, then the DayLink-specific one. Either proves the
    // WinUSB binding this transport needs.
    private static readonly Guid[] InterfaceGuids =
    {
        new("DEE824EF-729B-4A0E-9C14-B7117D33A817"),
        new("FA79D3C3-8C45-4452-AC7F-8FEBE514B23F"),
    };

    private SafeFileHandle? _deviceHandle;
    private IntPtr _winUsbHandle = IntPtr.Zero;
    private byte _outPipe;
    private byte _inPipe;
    private bool _closed;
    private int _readTimeoutMsSet = -1;
    private readonly byte[] _readBuffer = new byte[ReadBufferBytes];

    private WinUsbVfTransport() { }

    // ------------------------------------------------------------------
    // Errors: device absence is a result, never a traceback
    // ------------------------------------------------------------------

    public class VfTransportException : Exception
    {
        public VfTransportException(string message) : base(message) { }
    }

    public sealed class VfDeviceNotFoundException : VfTransportException
    {
        public VfDeviceNotFoundException(string message) : base(message) { }
    }

    // ------------------------------------------------------------------
    // Device discovery: interface-path match, then descriptor truth
    // ------------------------------------------------------------------

    /// <summary>
    /// The device interface paths whose hardware ID names the
    /// Goggles 2 family (VID 2CA3 / PID 0020), under either WinUSB
    /// interface GUID DayLink's package registers. A path only
    /// exists when a WinUSB binding serves the interface — its
    /// absence on a machine where the goggles are plugged in is
    /// the missing-driver case, not the no-device case.
    /// </summary>
    private static List<string> EnumerateInterfacePaths()
    {
        var paths = new List<string>();
        foreach (Guid guidValue in InterfaceGuids)
        {
            Guid guid = guidValue; // a local: the SetupAPI calls take the GUID by ref
            IntPtr set = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero,
                DigcfPresent | DigcfDeviceInterface);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) continue;
            try
            {
                for (uint i = 0; ; i++)
                {
                    var data = new SpDeviceInterfaceData
                    {
                        cbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>(),
                    };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data))
                        break;
                    string? path = GetInterfacePath(set, ref data);
                    if (path is not null
                        && path.Contains("vid_2ca3&pid_0020", StringComparison.OrdinalIgnoreCase)
                        && !paths.Contains(path))
                        paths.Add(path);
                }
            }
            catch { /* enumeration trouble reads as "no paths"; the probe reports it */ }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
        return paths;
    }

    private static string? GetInterfacePath(IntPtr set, ref SpDeviceInterfaceData data)
    {
        SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out uint required, IntPtr.Zero);
        if (required == 0) return null;
        IntPtr buffer = Marshal.AllocHGlobal((int)required);
        try
        {
            // SP_DEVICE_INTERFACE_DETAIL_DATA: cbSize, then the path
            // string. cbSize is 8 in a 64-bit process, 6 in a 32-bit
            // one (4 bytes + the first WCHAR, packed).
            Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
            if (!SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, required, out _, IntPtr.Zero))
                return null;
            return Marshal.PtrToStringUni(buffer + 4);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>
    /// Open one interface path and verify, from the descriptor
    /// itself, that it is the DUML interface: class/subclass/
    /// protocol FF/43/01 carrying bulk endpoints 0x04 OUT and 0x85
    /// IN (the libusb transport's descriptor walk, in WinUSB
    /// terms). Returns null when the path does not open or does not
    /// verify — the caller tries the next candidate.
    /// </summary>
    private static WinUsbVfTransport? TryOpenPath(string path)
    {
        var transport = new WinUsbVfTransport();
        bool success = false;
        try
        {
            transport._deviceHandle = CreateFile(path,
                GenericRead | GenericWrite, FileShareRead | FileShareWrite,
                IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (transport._deviceHandle.IsInvalid) return null;
            if (!WinUsb_Initialize(transport._deviceHandle, out transport._winUsbHandle))
                return null;

            if (!WinUsb_QueryInterfaceSettings(transport._winUsbHandle, 0, out var descriptor))
                return null;
            if (descriptor.bInterfaceClass != InterfaceClass
                || descriptor.bInterfaceSubClass != InterfaceSubclass
                || descriptor.bInterfaceProtocol != InterfaceProtocol)
                return null;

            bool hasOut = false, hasIn = false;
            for (uint i = 0; i < descriptor.bNumEndpoints; i++)
            {
                if (!WinUsb_QueryPipeInformation(transport._winUsbHandle, 0, i, out var pipe))
                    continue;
                if (pipe.PipeType != UsbdPipeTypeBulk) continue;
                if (pipe.PipeId == EndpointOut) { hasOut = true; transport._outPipe = pipe.PipeId; }
                else if (pipe.PipeId == (EndpointIn | 0x80)) { hasIn = true; transport._inPipe = pipe.PipeId; }
            }
            if (!hasOut || !hasIn) return null;

            // Pipe policies: the IN pipe auto-clears stalls (the
            // clear-halt discipline of DESIGN.md 1.1, in WinUSB
            // form); the OUT pipe gets the write timeout the
            // reference uses. A refused policy is not fatal — the
            // defaults still move bytes — so failures are ignored
            // here, exactly as the reference ignores a failed
            // clear-halt.
            byte autoClearStall = 1;
            WinUsb_SetPipePolicy(transport._winUsbHandle, transport._inPipe,
                PolicyAutoClearStall, 1, ref autoClearStall);
            uint writeTimeout = WriteTimeoutMs;
            WinUsb_SetPipePolicy(transport._winUsbHandle, transport._outPipe,
                PolicyPipeTransferTimeout, 4, ref writeTimeout);
            success = true;
            return transport;
        }
        catch
        {
            return null;
        }
        finally
        {
            // Every non-returning path releases whatever was opened:
            // a half-open candidate must never hold the interface
            // against the next candidate (or the session's open).
            if (!success)
                transport.DisposeHandles();
        }
    }

    /// <summary>
    /// Open the first Goggles 2 family device on USB. Throws
    /// VfDeviceNotFoundException when no WinUSB interface path
    /// verifies. Never a raw OS error for device absence.
    /// </summary>
    public static WinUsbVfTransport OpenFirst()
    {
        foreach (string path in EnumerateInterfacePaths())
        {
            var transport = TryOpenPath(path);
            if (transport is not null) return transport;
        }
        throw new VfDeviceNotFoundException(
            "no Goggles 2 / Integra USB device (VID 0x2CA3, PID 0x0020, "
            + "DUML interface) is attached or openable");
    }

    // ------------------------------------------------------------------
    // IVfTransport
    // ------------------------------------------------------------------

    public void Write(byte[] data)
    {
        if (_closed)
            throw new IOException("virtual flight transport is closed");
        int sent = 0;
        while (sent < data.Length)
        {
            var chunk = data.AsSpan(sent).ToArray();
            if (!WinUsb_WritePipe(_winUsbHandle, _outPipe, chunk, (uint)chunk.Length,
                                  out uint transferred, IntPtr.Zero))
            {
                int error = Marshal.GetLastWin32Error();
                throw new IOException(
                    $"USB write to the goggles failed: Win32 error {error}");
            }
            sent += (int)transferred;
            if (transferred == 0)
                throw new IOException("USB write to the goggles made no progress");
        }
    }

    public byte[] Read(double timeoutSeconds)
    {
        if (_closed) return Array.Empty<byte>();
        int timeoutMs = Math.Max(1, (int)Math.Round(timeoutSeconds * 1000));
        if (timeoutMs != _readTimeoutMsSet)
        {
            uint value = (uint)timeoutMs;
            if (WinUsb_SetPipePolicy(_winUsbHandle, _inPipe,
                    PolicyPipeTransferTimeout, 4, ref value))
                _readTimeoutMsSet = timeoutMs;
        }
        // The return value is deliberately not branched on: a
        // timeout (ERROR_SEM_TIMEOUT) is the normal between-replies
        // case, and any other failure also returns what arrived,
        // per this transport's read contract — the sender's
        // heartbeat bookkeeping judges the link, not this call.
        WinUsb_ReadPipe(_winUsbHandle, _inPipe, _readBuffer,
            (uint)_readBuffer.Length, out uint transferred, IntPtr.Zero);
        return _readBuffer.AsSpan(0, (int)Math.Min(transferred, (uint)_readBuffer.Length)).ToArray();
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        DisposeHandles();
    }

    private void DisposeHandles()
    {
        if (_winUsbHandle != IntPtr.Zero)
        {
            try { WinUsb_Free(_winUsbHandle); } catch { }
            _winUsbHandle = IntPtr.Zero;
        }
        try { _deviceHandle?.Dispose(); } catch { }
        _deviceHandle = null;
    }

    // ------------------------------------------------------------------
    // The detection probe (DESIGN.md section 2)
    // ------------------------------------------------------------------

    public enum VfProbeOutcome
    {
        Found,
        NotFound,
        /// <summary>A family device path exists but none could be
        /// opened/verified — the shape a missing or foreign driver
        /// binding takes. The app layer decides what to offer.</summary>
        CouldNotOpen,
    }

    public sealed record VfProbeResult(
        VfProbeOutcome Outcome, string Model, string Identity, string Detail, bool SawFamilyDevice);

    /// <summary>Send one control request over an already-open
    /// transport and wait for its matched reply. Mirrors the
    /// sender's matching rules (VfProtocol.MatchReply) without
    /// running the sender itself.</summary>
    private static VfProtocol.ReplyResult? ProbeExchange(
        IVfTransport transport, VfProtocol.ControlRequest request,
        VfProtocol.SequenceAllocator allocator, double deadlineSeconds)
    {
        transport.Write(request.Packet);
        byte[] buffer = Array.Empty<byte>();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(deadlineSeconds);
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                byte[] chunk = transport.Read(0.05);
                if (chunk.Length == 0) continue;
                buffer = buffer.Concat(chunk).ToArray();
                var (rawPackets, remainder) = VfProtocol.SplitPackets(buffer);
                buffer = remainder;
                foreach (byte[] raw in rawPackets)
                {
                    VfProtocol.Packet packet;
                    try { packet = VfProtocol.ParsePacket(raw); }
                    catch (VfProtocol.PacketException) { continue; }
                    var result = VfProtocol.MatchReply(packet, request);
                    if (result.Outcome != VfProtocol.ReplyOutcome.NotAReply)
                        return result;
                }
            }
            return null;
        }
        finally
        {
            allocator.Release(request.Seq);
        }
    }

    /// <summary>
    /// Detect a Goggles 2 / Integra and learn its exact model —
    /// the port of probe_vf_goggles. Enumerates the WinUSB
    /// interface paths for the family descriptor, opens the first
    /// that verifies, and runs the section 1.3 heartbeat and
    /// identity exchanges. Only an identity naming ZV900 or ZV901
    /// counts as found — the identity exchange is the guard that
    /// keeps a Goggles 3 (adb identity e3t_zv902, a different link
    /// entirely; and pre-adb it answers this same identity request
    /// with its own model string, which is not ZV900/ZV901) or any
    /// other DJI device from ever being claimed by this path.
    /// Everything opened is released before returning, on every
    /// path; device absence is a result, never an exception.
    /// </summary>
    public static VfProbeResult Probe(double timeoutSeconds = 2.5)
    {
        try
        {
            var paths = EnumerateInterfacePaths();
            if (paths.Count == 0)
            {
                return new VfProbeResult(VfProbeOutcome.NotFound, "", "",
                    "no Goggles 2 / Integra USB device is attached", SawFamilyDevice: false);
            }
            foreach (string path in paths)
            {
                var transport = TryOpenPath(path);
                if (transport is null) continue;
                VfProtocol.ReplyResult? result;
                try
                {
                    var allocator = new VfProtocol.SequenceAllocator();
                    // Handshake order (section 1.3): heartbeat
                    // first — it is answered whether or not Virtual
                    // Flight is open — then identity, whose reply
                    // names the model.
                    ProbeExchange(transport,
                        VfProtocol.BuildHeartbeatRequest(allocator),
                        allocator, Math.Min(1.0, timeoutSeconds));
                    result = ProbeExchange(transport,
                        VfProtocol.BuildIdentityRequest(allocator),
                        allocator, timeoutSeconds);
                }
                finally
                {
                    transport.Close();
                }
                if (result is null || result.Outcome != VfProtocol.ReplyOutcome.Success)
                {
                    return new VfProbeResult(VfProbeOutcome.NotFound, "", "",
                        "a Goggles 2 family device is attached but did not answer the identity request",
                        SawFamilyDevice: true);
                }
                string identity = VfProtocol.ParseIdentity(result.Data);
                string model = VfProtocol.IdentifyModel(identity);
                if (model == "unknown")
                {
                    return new VfProbeResult(VfProbeOutcome.NotFound, "", identity,
                        $"the attached device answered as {identity}, which is not a Goggles 2 or Integra",
                        SawFamilyDevice: true);
                }
                return new VfProbeResult(VfProbeOutcome.Found, model, identity,
                    $"{identity} answered the identity request", SawFamilyDevice: true);
            }
            return new VfProbeResult(VfProbeOutcome.CouldNotOpen, "", "",
                "a Goggles 2 family device is attached but its DUML interface could not be opened",
                SawFamilyDevice: true);
        }
        catch (Exception e)  // device absence must never become a crash
        {
            return new VfProbeResult(VfProbeOutcome.NotFound, "", "",
                $"the Virtual Flight probe could not run: {e.Message}", SawFamilyDevice: false);
        }
    }

    // ------------------------------------------------------------------
    // P/Invoke: SetupAPI, kernel32, winusb
    // ------------------------------------------------------------------

    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;

    private const uint UsbdPipeTypeBulk = 2;
    private const byte PolicyAutoClearStall = 0x02;
    private const byte PolicyPipeTransferTimeout = 0x03;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public UIntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct UsbInterfaceDescriptor
    {
        public byte bLength;
        public byte bDescriptorType;
        public byte bInterfaceNumber;
        public byte bAlternateSetting;
        public byte bNumEndpoints;
        public byte bInterfaceClass;
        public byte bInterfaceSubClass;
        public byte bInterfaceProtocol;
        public byte iInterface;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinUsbPipeInformation
    {
        public uint PipeType;
        public byte PipeId;
        public ushort MaximumPacketSize;
        public byte Interval;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SpDeviceInterfaceData deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Initialize(SafeFileHandle deviceHandle, out IntPtr interfaceHandle);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Free(IntPtr interfaceHandle);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_QueryInterfaceSettings(IntPtr interfaceHandle, byte alternateInterfaceNumber, out UsbInterfaceDescriptor usbAltInterfaceDescriptor);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_QueryPipeInformation(IntPtr interfaceHandle, byte alternateInterfaceNumber, uint pipeIndex, out WinUsbPipeInformation pipeInformation);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(IntPtr interfaceHandle, byte pipeID, uint policyType, uint valueLength, ref byte value);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(IntPtr interfaceHandle, byte pipeID, uint policyType, uint valueLength, ref uint value);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ReadPipe(IntPtr interfaceHandle, byte pipeID, byte[] buffer, uint bufferLength, out uint lengthTransferred, IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_WritePipe(IntPtr interfaceHandle, byte pipeID, byte[] buffer, uint bufferLength, out uint lengthTransferred, IntPtr overlapped);
}
