using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace DayLink.WinUI;

/// <summary>
/// The one-time goggles-connection setup, as a command-line mode
/// of the DayLink app itself (DRIVER-INSTALL-RESEARCH.md section
/// 4.1; Brock's decision, Dec 12, 2026 — DayLink installs the
/// driver itself, with its own certificate, prompted once at first
/// Connect).
///
/// There is no separate helper program. The first build carried a
/// standalone 68 MB DayLinkDriverSetup.exe; Brock's challenge —
/// "if it's ever needed as a repair, why can't the user just
/// reinstall the app?" — retired it the same day. The setup is
/// only ever launched by the app, after the app itself detected
/// the missing binding, so a second binary's independence from
/// the app's runtime bought nothing: if the app is broken,
/// reinstalling the app is the repair. Instead, the app relaunches
/// ITSELF elevated with --driver-setup; Program.Main hands the
/// process to this mode before the single-instance mutex, before
/// the session log, before WinUI — no window ever opens — and the
/// process exits with the mode's code.
///
/// What the setup does, and all it does:
///   * Checks whether the goggles' pre-setup USB interface
///     (VID_2CA3 / PID_0020, interface MI_04 — the only interface
///     in scope since the Dec 12, 2026 stream proof retired the
///     post-setup binding) is already served by WinUSB. If it is —
///     a Zadig binding, DJI Assistant's package, an earlier DayLink
///     run — it changes nothing and reports AlreadyBound.
///   * Otherwise it places the certificate that signed DayLink's
///     driver package (DayLinkDriverCert.cer, in engine\driver\
///     below the app) in the machine's Trusted Root and Trusted
///     Publishers stores, installs the package (DayLinkGoggles.inf,
///     same folder) with pnputil, and verifies the binding
///     afterwards.
///
/// Modes (the first matching argument wins):
///   --driver-setup   the setup above
///   --driver-check   report only: exit 0 when bound, 6 when not
///   --driver-remove  take the package back out (driver store
///                    entry and the certificate) — the field-test
///                    cleanup and the future uninstaller's engine;
///                    the uninstaller does not call it yet
///
/// Exit codes (the app reads these; they are the contract):
///   0  AlreadyBound   — setup mode: nothing to do, already working
///                       (check mode: bound; remove mode: removed,
///                       or there was nothing to remove)
///   2  InstalledOk    — the package was installed and verified
///   3  InstallFailed  — the package could not be installed
///                       (remove mode: the removal failed)
///   4  VerifyFailed   — the install ran, but the interface is
///                       still not served by WinUSB afterwards
///   1  Error          — anything else (notably: not elevated)
///
/// The app's binary has no console, so the friendly lines below go
/// to the result file's detail and the session log the app folds
/// it into; the technical detail (pnputil's own words) travels the
/// same way. The verdict itself is the exit code — the contract.
/// </summary>
internal static class DriverSetupMode
{
    private const int ExitAlreadyBound = 0;
    private const int ExitError = 1;
    private const int ExitInstalledOk = 2;
    private const int ExitInstallFailed = 3;
    private const int ExitVerifyFailed = 4;
    private const int ExitCheckNotBound = 6;

    private const string InfName = "DayLinkGoggles.inf";
    private const string CerName = "DayLinkDriverCert.cer";
    private const string CertSubject = "CN=DayLink Driver Signing";

    private static readonly List<string> Detail = new();

    /// <summary>
    /// Runs the mode named by the arguments, if any. Returns true
    /// (with the mode's exit code) when an argument claimed this
    /// process; false when the app should start normally.
    /// </summary>
    public static bool TryRun(string[] args, out int exitCode)
    {
        string? mode = null;
        foreach (var arg in args)
        {
            if (arg.Equals("--driver-setup", StringComparison.OrdinalIgnoreCase)) { mode = "setup"; break; }
            if (arg.Equals("--driver-check", StringComparison.OrdinalIgnoreCase)) { mode = "check"; break; }
            if (arg.Equals("--driver-remove", StringComparison.OrdinalIgnoreCase)) { mode = "remove"; break; }
        }
        if (mode is null)
        {
            exitCode = 0;
            return false;
        }
        try
        {
            exitCode = mode switch
            {
                "check" => RunCheck(),
                "remove" => RunRemove(),
                _ => RunSetup(),
            };
            WriteResultFile(exitCode);
            return true;
        }
        catch (Exception ex)
        {
            Detail.Add("exception: " + ex);
            Note("Sorry — something went wrong. Your goggles were not changed.");
            WriteResultFile(ExitError);
            exitCode = ExitError;
            return true;
        }
    }

    /// <summary>
    /// One plain line of progress, in the register Brock set for
    /// this flow. The app binary has no console to watch, so the
    /// line is recorded in the result file's detail — the app
    /// folds it into the session log, next to the beats it shows
    /// the user itself.
    /// </summary>
    private static void Note(string line) => Detail.Add(line);

    // ------------------------------------------------------------------
    // Modes
    // ------------------------------------------------------------------

    private static int RunCheck()
    {
        if (GogglesUsb.IsWinUsbBound())
        {
            Note("All set up — DayLink can talk to your goggles.");
            Detail.Add("check: WinUSB already serves the goggles' pre-setup interface (MI_04).");
            return ExitAlreadyBound;
        }
        Note("Not set up yet on this computer.");
        Detail.Add("check: no WinUSB binding found for the goggles' pre-setup interface (MI_04).");
        return ExitCheckNotBound;
    }

    private static int RunSetup()
    {
        if (!IsElevated())
        {
            Note("Windows needs an administrator's OK for this step, so it has to start from DayLink — nothing was changed.");
            Detail.Add("setup refused: the process is not elevated (the app launches this mode with the runas verb).");
            return ExitError;
        }

        Note("Setting up DayLink's connection to your goggles — one moment…");

        if (GogglesUsb.IsWinUsbBound())
        {
            Note("Already set up — DayLink can talk to your goggles. Nothing to do.");
            Detail.Add("setup: WinUSB already serves MI_04 (Zadig, DJI Assistant, or an earlier DayLink run). No changes made.");
            return ExitAlreadyBound;
        }

        string infPath = Path.Combine(DriverSetupHelper.DriverFolderPath, InfName);
        string cerPath = Path.Combine(DriverSetupHelper.DriverFolderPath, CerName);
        if (!File.Exists(infPath) || !File.Exists(cerPath))
        {
            Note("This DayLink copy is missing a piece of its goggles connection setup. Reinstall DayLink, then try again.");
            Detail.Add($"setup failed: package incomplete in engine\\driver (inf present: {File.Exists(infPath)}, cert present: {File.Exists(cerPath)}).");
            return ExitInstallFailed;
        }

        InstallCertificate(cerPath);

        var (addExit, addOutput) = RunPnpUtil($"/add-driver \"{infPath}\" /install");
        Detail.Add($"pnputil /add-driver exited {addExit}:");
        foreach (var line in addOutput) Detail.Add("  " + line);
        RunPnpUtil("/scan-devices");

        // pnputil's exit code alone is not the verdict — the
        // binding is. Give enumeration a few seconds to settle.
        for (int i = 0; i < 20 && !GogglesUsb.IsWinUsbBound(); i++)
            Thread.Sleep(500);

        if (GogglesUsb.IsWinUsbBound())
        {
            Note("All set — DayLink can talk to your goggles now.");
            Detail.Add("setup: package installed and the MI_04 binding verified as WinUSB.");
            return ExitInstalledOk;
        }
        if (addExit != 0)
        {
            Note("Sorry — that didn't work. Your goggles were not changed.");
            Detail.Add("setup failed: pnputil could not install the package, and no binding appeared.");
            return ExitInstallFailed;
        }
        Note("Sorry — Windows didn't finish the job. Your goggles were not changed.");
        Detail.Add("setup unverified: pnputil reported success but MI_04 is still not served by WinUSB.");
        return ExitVerifyFailed;
    }

    private static int RunRemove()
    {
        if (!IsElevated())
        {
            Note("Windows needs an administrator's OK for this step — nothing was changed.");
            Detail.Add("remove refused: the process is not elevated.");
            return ExitError;
        }

        bool didSomething = false;

        // The driver package, found by its original name (the
        // pnputil listing is English-shaped on the machines this
        // serves; the match is on the INF's file name, which does
        // not localize).
        string? published = FindPublishedDriverName();
        if (published is not null)
        {
            var (exit, output) = RunPnpUtil($"/delete-driver {published} /uninstall");
            Detail.Add($"pnputil /delete-driver {published} exited {exit}:");
            foreach (var line in output) Detail.Add("  " + line);
            if (exit != 0)
            {
                Note("Sorry — that didn't work.");
                return ExitInstallFailed;
            }
            didSomething = true;
        }

        if (RemoveCertificate()) didSomething = true;

        Note(didSomething
            ? "Removed. DayLink's goggles connection setup is gone from this computer."
            : "Nothing to remove — it wasn't set up.");
        Detail.Add($"remove: package {(published is null ? "not present" : "deleted")}; certificate removal attempted.");
        return ExitAlreadyBound;
    }

    // ------------------------------------------------------------------
    // Certificate and driver-store work
    // ------------------------------------------------------------------

    private static void InstallCertificate(string cerPath)
    {
        var cert = new X509Certificate2(cerPath);
        foreach (var storeName in new[] { StoreName.Root, StoreName.TrustedPublisher })
        {
            using var store = new X509Store(storeName, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            bool present = false;
            foreach (var existing in store.Certificates)
                if (string.Equals(existing.Thumbprint, cert.Thumbprint, StringComparison.OrdinalIgnoreCase))
                    present = true;
            if (!present) store.Add(cert);
            Detail.Add($"certificate {(present ? "already in" : "added to")} LocalMachine\\{storeName} (thumbprint {cert.Thumbprint}).");
        }
    }

    private static bool RemoveCertificate()
    {
        bool removed = false;
        foreach (var storeName in new[] { StoreName.Root, StoreName.TrustedPublisher })
        {
            using var store = new X509Store(storeName, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            foreach (var cert in store.Certificates)
            {
                if (string.Equals(cert.Subject, CertSubject, StringComparison.OrdinalIgnoreCase))
                {
                    store.Remove(cert);
                    removed = true;
                    Detail.Add($"certificate removed from LocalMachine\\{storeName} (thumbprint {cert.Thumbprint}).");
                }
            }
        }
        return removed;
    }

    private static string? FindPublishedDriverName()
    {
        var (_, output) = RunPnpUtil("/enum-drivers");
        string joined = string.Join("\n", output);
        foreach (var block in Regex.Split(joined, @"\r?\n\s*\r?\n"))
        {
            if (!block.Contains(InfName, StringComparison.OrdinalIgnoreCase)) continue;
            var match = Regex.Match(block, @"oem\d+\.inf", RegexOptions.IgnoreCase);
            if (match.Success) return match.Value;
        }
        return null;
    }

    private static (int Exit, List<string> Lines) RunPnpUtil(string args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "pnputil.exe"),
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Cannot start pnputil.");
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        var lines = (stdout + "\n" + stderr)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Take(60)
            .ToList();
        return (p.ExitCode, lines);
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    // ------------------------------------------------------------------
    // The result file (the app folds it into the session log)
    // ------------------------------------------------------------------

    private static void WriteResultFile(int exit)
    {
        try
        {
            string outcome = exit switch
            {
                ExitAlreadyBound => "already-bound",
                ExitInstalledOk => "installed",
                ExitInstallFailed => "install-failed",
                ExitVerifyFailed => "verify-failed",
                ExitCheckNotBound => "not-bound",
                _ => "error",
            };
            var lines = new List<string> { $"outcome={outcome}", $"exit={exit}" };
            lines.AddRange(Detail);
            string path = DriverSetupHelper.ResultFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllLines(path, lines);
        }
        catch { /* best-effort: the exit code is the contract */ }
    }
}
