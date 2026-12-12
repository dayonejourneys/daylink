using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace DayLink.WinUI;

/// <summary>
/// The user-facing words of the one-time goggles-connection setup
/// (Brock's copy pass, Dec 12, 2026). Short, plain, comforting; the
/// register is "permission for DayLink to talk to your goggles" —
/// the words driver, INF and WinUSB never appear in anything the
/// user reads here. (The manual fallback at the bottom is the one
/// exception: it is a set of instructions for a third-party tool,
/// read in the console by someone already troubleshooting, and
/// Zadig's own screen uses those names.)
/// </summary>
internal static class DriverSetupCopy
{
    /// <summary>Beat 1 — before the setup launches: why this is
    /// happening, in one line (Brock's wording, verbatim).</summary>
    public const string BeforeSetup =
        "Quick one-time setup: DayLink needs your OK to talk to your goggles.";

    /// <summary>Beat 2 — while the Windows permission prompt is up:
    /// it is normal, and Yes is the only thing needed.</summary>
    public const string DuringPrompt =
        "Windows will ask for your OK — that's normal, just click Yes.";

    /// <summary>Beat 3 — after success: all set, and never again
    /// on this computer.</summary>
    public const string AfterSuccess =
        "All set — you won't need to do that again on this computer.";

    /// <summary>The user said no to the Windows prompt: nothing
    /// happened, and that's fine.</summary>
    public const string Declined =
        "No problem — nothing was changed. DayLink just can't talk to the goggles yet on this computer.";

    /// <summary>The manual fallback, written to the console when the
    /// setup itself fails: the Zadig steps, the same binding done
    /// by hand (toolya's documented procedure).</summary>
    public static readonly string[] ManualFallback =
    {
        "The automatic setup didn't work — here's the manual way, which does the same thing:",
        "1. Download Zadig from zadig.akeo.ie and run it.",
        "2. In Zadig, open the Options menu and tick List All Devices.",
        "3. Pick the DJI goggles entry (USB ID 2CA3 0020, interface 4), choose WinUSB, then click Replace Driver.",
        "4. Come back here and tap Connect again.",
    };
}

/// <summary>
/// Read-only USB facts the offer decision needs, from the app layer
/// (the engine library stays untouched): are the goggles plugged
/// into THIS computer right now, and is their pre-setup interface
/// already served by WinUSB? Both checks only read; neither needs
/// elevation; neither ever throws.
/// </summary>
internal static class GogglesUsb
{
    private const string DeviceIdPrefix = @"USB\VID_2CA3&PID_0020";
    private const string Mi04EnumKey =
        @"SYSTEM\CurrentControlSet\Enum\USB\VID_2CA3&PID_0020&MI_04";

    /// <summary>
    /// True when Windows can see a Goggles 3 on this machine's USB
    /// right now (SetupAPI, present devices only). This is what
    /// separates "plugged in but Windows won't let DayLink talk to
    /// them" (the setup offer) from "not here at all" (a cable or
    /// power problem, where the engine's own advice stands).
    /// </summary>
    public static bool IsGogglesPresent()
    {
        IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, "USB", IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return false;
        try
        {
            for (uint i = 0; ; i++)
            {
                var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                if (!SetupDiEnumDeviceInfo(set, i, ref data)) return false;
                var id = new StringBuilder(512);
                if (SetupDiGetDeviceInstanceId(set, ref data, id, (uint)id.Capacity, out _)
                    && id.ToString().StartsWith(DeviceIdPrefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { return false; }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    /// <summary>
    /// True when the goggles' pre-setup interface (MI_04) is already
    /// served by WinUSB — the same ground truth the setup mode
    /// checks (an instance under the interface's Enum key whose
    /// Service is WinUSB, whoever put it there: Zadig, DJI
    /// Assistant, or an earlier DayLink setup). When this is true a
    /// driver-shaped Connect failure has some other cause, and the
    /// setup offer would be a false promise, so it is not made.
    /// </summary>
    public static bool IsWinUsbBound()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(Mi04EnumKey);
            if (key is null) return false;
            foreach (string instance in key.GetSubKeyNames())
            {
                using var sub = key.OpenSubKey(instance);
                if (sub?.GetValue("Service") is string service
                    && string.Equals(service, "WinUSB", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
        catch { return false; }
    }

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_ALLCLASSES = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public UIntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInstanceId(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData, StringBuilder deviceInstanceId, uint deviceInstanceIdSize, out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
}

/// <summary>How a setup run ended, in the app's terms.</summary>
internal enum DriverSetupOutcome
{
    /// <summary>The binding already existed; the setup changed nothing.</summary>
    AlreadyBound,
    /// <summary>The setup installed the package and verified it.</summary>
    Installed,
    /// <summary>The user said no to the Windows prompt.</summary>
    Declined,
    /// <summary>The setup ran (or could not start) and did not succeed.</summary>
    Failed,
    /// <summary>The driver package is not in this install — a packaging bug.</summary>
    Missing,
}

/// <summary>
/// Runs the one-time goggles-connection setup by relaunching
/// DayLink ITSELF elevated with --driver-setup, and reads the
/// verdict. There is no separate helper program (Brock's call,
/// Dec 12, 2026: the setup is only ever launched by the app, after
/// the app detected the missing binding — if the app itself is
/// broken, reinstalling the app is the repair). The elevated
/// instance hands the process to DriverSetupMode before any
/// window opens and exits with that mode's exit-code contract.
/// An elevated process cannot have its output redirected, so the
/// verdict travels by exit code and the result file, which the
/// app folds into its session log.
/// </summary>
internal static class DriverSetupHelper
{
    /// <summary>The shipped driver package lives in engine\driver\,
    /// beside the tools.</summary>
    public static string DriverFolderPath =>
        Path.Combine(AppContext.BaseDirectory, "engine", "driver");

    private static readonly string[] PayloadFiles =
        { "DayLinkGoggles.inf", "DayLinkGoggles.cat", "DayLinkDriverCert.cer" };

    /// <summary>
    /// True when the whole shipped package (INF + catalog +
    /// certificate) is in this install. When it is not, the setup
    /// offer would be a dead button — a packaging bug, not a user
    /// problem — so the offer is not made.
    /// </summary>
    public static bool DriverPayloadPresent =>
        PayloadFiles.All(f => File.Exists(Path.Combine(DriverFolderPath, f)));

    /// <summary>
    /// Where the elevated run leaves its report: the Logs folder —
    /// the same folder family the session logs live in (the path
    /// formula matches CrashLog.LogsFolderPath). The result file
    /// moved out of engine\driver\ with the self-relaunch: the
    /// install folder is not writable in general, the Logs folder
    /// is the app's own.
    /// </summary>
    public static string ResultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DayLink", "Logs", "DayLinkDriverSetup-result.txt");

    /// <summary>This process's own exe — the file the elevated
    /// instance relaunches.</summary>
    private static string SelfExePath =>
        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "DayLink.exe");

    public static async Task<(DriverSetupOutcome Outcome, List<string> ResultLines)> RunAsync()
    {
        if (!DriverPayloadPresent) return (DriverSetupOutcome.Missing, new List<string>());
        var psi = new ProcessStartInfo
        {
            FileName = SelfExePath,
            Arguments = "--driver-setup",
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = true,
            Verb = "runas",
        };
        Process? p;
        try { p = Process.Start(psi); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // ERROR_CANCELLED: the user pressed No at the prompt.
            return (DriverSetupOutcome.Declined, new List<string>());
        }
        catch { return (DriverSetupOutcome.Failed, new List<string>()); }
        if (p is null) return (DriverSetupOutcome.Failed, new List<string>());
        using (p)
        {
            await p.WaitForExitAsync();
            var lines = ReadResultLines();
            var outcome = p.ExitCode switch
            {
                0 => DriverSetupOutcome.AlreadyBound,
                2 => DriverSetupOutcome.Installed,
                _ => DriverSetupOutcome.Failed,
            };
            return (outcome, lines);
        }
    }

    private static List<string> ReadResultLines()
    {
        try
        {
            if (!File.Exists(ResultFilePath)) return new List<string>();
            var lines = File.ReadAllLines(ResultFilePath).Where(l => l.Length > 0).ToList();
            try { File.Delete(ResultFilePath); } catch { /* the next run overwrites it anyway */ }
            return lines;
        }
        catch { return new List<string>(); }
    }
}
