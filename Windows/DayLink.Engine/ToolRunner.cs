using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DayLink.Windows.Engine;

/// <summary>
/// Locates and runs the engine tools (toolya, adb, ffmpeg). Expected layout,
/// mirroring how the Mac app drives its engine folder:
///   DayLink.exe
///   engine\toolya.exe
///   engine\adb.exe        (with AdbWinApi.dll / AdbWinUsbApi.dll beside it)
///   engine\ffmpeg.exe
///   engine\splash.h264    (the DayLink logo clip the bridge client plays
///                          while the encoder warms up; not a tool)
///   engine\dist\          (the natartos mod files, for the one-time
///                          goggles setup)
/// Falls back to PATH when a tool is not in the engine folder.
///
/// Process discipline (Dec 9, 2026, Windows audit Finding 4): every
/// process started through here — and the ffmpeg sender, via
/// TrackChildProcess — is assigned to a job object with
/// kill-on-job-close. When DayLink exits for any reason, including a
/// Task Manager force-quit (which closes the process's handles), the
/// whole session's children die with it instead of being orphaned.
/// Children our processes spawn inherit the job by default, which is
/// how the adb server is covered when one of our adb calls started it;
/// the orderly quit path also runs `adb kill-server` explicitly
/// (StopAdbServerAsync). In-flight runs are tracked so an app quit can
/// kill a long toolya step immediately instead of leaving it working
/// on the goggles (KillRunningProcesses).
/// </summary>
public sealed class ToolRunner
{
    public string EngineDir { get; }

    private readonly HashSet<Process> _running = new();
    private readonly object _runningLock = new();

    public ToolRunner()
    {
        EngineDir = Path.Combine(AppContext.BaseDirectory, "engine");
    }

    public string Resolve(string tool)
    {
        var inEngine = Path.Combine(EngineDir, tool + ".exe");
        return File.Exists(inEngine) ? inEngine : tool + ".exe"; // PATH fallback
    }

    /// <summary>True when the tool is in the engine folder or anywhere on PATH.</summary>
    public bool Present(string tool)
    {
        if (File.Exists(Path.Combine(EngineDir, tool + ".exe"))) return true;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator))
        {
            try { if (dir.Length > 0 && File.Exists(Path.Combine(dir.Trim(), tool + ".exe"))) return true; }
            catch { /* malformed PATH entry */ }
        }
        return false;
    }

    public async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(
        string tool, string args, bool throwOnError = false, int timeoutMs = 30000,
        CancellationToken ct = default, IReadOnlyDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Resolve(tool),
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (env != null)
            foreach (var (key, value) in env) psi.Environment[key] = value;
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Cannot start {tool}.");
        TrackChildProcess(p);
        RegisterRunning(p);
        try
        {
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            using var timeoutCts = new CancellationTokenSource(timeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            try { await p.WaitForExitAsync(linked.Token); }
            catch (OperationCanceledException)
            {
                // Timeout or caller cancellation: kill the whole tree,
                // not just the direct child, so a timed-out toolya
                // cannot leave its own children behind either.
                try { p.Kill(entireProcessTree: true); } catch { }
                if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                throw new TimeoutException($"{tool} timed out.");
            }
            var result = (p.ExitCode, await outTask, await errTask);
            if (throwOnError && result.Item1 != 0)
                throw new InvalidOperationException($"{tool} failed ({result.Item1}): {result.Item3.Trim()}");
            return result;
        }
        finally { UnregisterRunning(p); }
    }

    public Process StartLongRunning(string tool, string args, bool captureOutput = false)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Resolve(tool),
            Arguments = args,
            RedirectStandardOutput = captureOutput,
            RedirectStandardError = captureOutput,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var p = Process.Start(psi) ?? throw new InvalidOperationException($"Cannot start {tool}.");
        TrackChildProcess(p);
        RegisterRunning(p);
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) => UnregisterRunning(p);
        return p;
    }

    /// <summary>
    /// Kills every tool process this runner currently has in flight,
    /// trees included. Used by the app-quit path: an in-flight toolya
    /// step must die with the app, not keep working on the goggles
    /// after the window is gone (audit Finding 4).
    /// </summary>
    public void KillRunningProcesses()
    {
        Process[] snapshot;
        lock (_runningLock) snapshot = _running.ToArray();
        foreach (var p in snapshot)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        }
    }

    /// <summary>Stops the adb server. Best-effort; part of the orderly quit path.</summary>
    public async Task StopAdbServerAsync()
    {
        try { await RunAsync("adb", "kill-server", timeoutMs: 5000); } catch { }
    }

    private void RegisterRunning(Process p) { lock (_runningLock) _running.Add(p); }
    private void UnregisterRunning(Process p) { lock (_runningLock) _running.Remove(p); }

    /// <summary>
    /// Assigns a process to the app-wide job object (kill-on-close).
    /// Also used by FfmpegSender, which starts ffmpeg itself. A child
    /// process created by an assigned process joins the job by default,
    /// so grandchildren are covered without being tracked one by one.
    /// Best-effort: a process that already exited, or one the OS
    /// refuses, is simply left out — the orderly Stop/quit paths still
    /// kill everything they hold a reference to.
    /// </summary>
    public static void TrackChildProcess(Process p)
    {
        try
        {
            var job = JobHandle;
            if (job == IntPtr.Zero || p.HasExited) return;
            AssignProcessToJobObject(job, p.Handle);
        }
        catch { /* the handle may already be gone; cleanup paths still apply */ }
    }

    private static IntPtr _job;
    private static readonly object _jobLock = new();
    private static IntPtr JobHandle
    {
        get
        {
            lock (_jobLock)
            {
                if (_job != IntPtr.Zero) return _job;
                var job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero) return IntPtr.Zero;
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                {
                    BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                    {
                        LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
                    },
                };
                int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                var ptr = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(info, ptr, false);
                    if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)size))
                        return IntPtr.Zero;
                }
                finally { Marshal.FreeHGlobal(ptr); }
                _job = job;
                return _job;
            }
        }
    }

    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
    private const int JobObjectExtendedLimitInformation = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, IntPtr lpJobObjectInformation, uint cbJobObjectInformationLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}
