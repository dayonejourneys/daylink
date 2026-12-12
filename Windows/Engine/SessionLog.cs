using System.Reflection;
using System.Runtime.InteropServices;

namespace DayLink.Windows.Engine;

/// <summary>
/// Troubleshooting log on disk, same design as the Mac app: one file per
/// session in %LOCALAPPDATA%\DayLink\Logs, lines written as they happen
/// with AutoFlush so a crash loses nothing, every line timestamped, a
/// context header at the top, and the folder pruned to the newest 20
/// sessions so it never grows without bound. When something goes wrong,
/// the whole story is in one file the user can send over.
/// </summary>
public sealed class SessionLog : IDisposable
{
    public string FilePath { get; }
    public string FolderPath { get; }

    /// <summary>
    /// This launch's session ID (L6): written in the log header, as
    /// the Mac writes it, and quoted in Copy diagnostics, so a log
    /// file and a diagnostics paste from the same launch can be
    /// tied together at a glance.
    /// </summary>
    public string SessionId { get; } = Guid.NewGuid().ToString();

    private readonly StreamWriter _writer;
    private readonly object _gate = new();

    public SessionLog()
    {
        FolderPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DayLink", "Logs");
        Directory.CreateDirectory(FolderPath);
        FilePath = Path.Combine(FolderPath, "DayLink-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss") + ".log");
        _writer = new StreamWriter(new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            AutoFlush = true,
        };
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0";
        Write("DayLink session log");
        Write($"Session ID: {SessionId}");
        Write($"App: DayLink for Windows {version} Preview");
        Write("Streaming core: DayLink StreamCore");
        Write($"Windows: {Environment.OSVersion.VersionString} ({RuntimeInformation.OSArchitecture})");
        Write($"Runtime: {RuntimeInformation.FrameworkDescription}");
        Write($"Machine: {Environment.MachineName}");
        Write("---");
        Prune();
    }

    /// <summary>
    /// Diagnostics redaction (L7; the Mac's DayLinkCore.redact,
    /// §12): diagnostics leave this PC (clipboard, then email or a
    /// forum post), so the export masks what should not travel —
    /// the user's home path becomes "~" and the goggles' serial is
    /// reduced to its last two characters ("goggles-…XY"). The
    /// session log file on disk keeps the full detail for local
    /// troubleshooting; only the copied text is masked.
    /// </summary>
    public static string RedactForExport(string text, string? serial)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var output = home.Length > 0
            ? text.Replace(home, "~", StringComparison.OrdinalIgnoreCase)
            : text;
        if (!string.IsNullOrEmpty(serial))
        {
            var tail = serial.Length >= 2 ? serial[^2..] : serial;
            output = output.Replace(serial, "goggles-…" + tail, StringComparison.Ordinal);
        }
        return output;
    }

    public void Write(string line)
    {
        lock (_gate)
            _writer.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {line}");
    }

    private void Prune()
    {
        try
        {
            var files = new DirectoryInfo(FolderPath).GetFiles("DayLink-*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc);
            foreach (var f in files.Skip(20))
            {
                try { f.Delete(); } catch { /* a locked old log is not worth surfacing */ }
            }
        }
        catch { /* housekeeping; never block startup */ }
    }

    public void Dispose()
    {
        lock (_gate) _writer.Dispose();
    }
}
