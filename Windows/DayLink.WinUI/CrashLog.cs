using DayLink.Windows.Engine;

namespace DayLink.WinUI;

/// <summary>
/// The startup armor's plumbing — ported nearly line-for-line from the
/// shipping WinForms Program.cs (fix round, Dec 10, 2026): a static
/// hand-off point for the session log, so the handlers registered in
/// Program.Main can reach the log without holding a window reference.
/// Program.Main registers its SessionLog BEFORE Application.Start —
/// strictly stronger than the WinForms order, where registration was
/// the form constructor's first act. Until registration (or if the log
/// itself fails), WriteFatal falls back to appending to
/// DayLink-crash.log in the same Logs folder, so a startup failure can
/// never again be a silent death. Every method here is fully guarded:
/// the armor itself must never throw.
/// </summary>
internal static class CrashLog
{
    private static readonly object Gate = new();
    private static SessionLog? _sessionLog;

    /// <summary>
    /// The Logs folder path, computed the same way the engine's
    /// SessionLog computes its FolderPath — needed by the fallback
    /// paths for the moments when no SessionLog exists to ask. (The
    /// Round 1 shell-local SessionLog carried this as a static; the
    /// engine's class does not, so it lives here now.)
    /// </summary>
    internal static string LogsFolderPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DayLink", "Logs");

    public static void Register(SessionLog log)
    {
        lock (Gate) _sessionLog = log;
    }

    /// <summary>An ordinary line to the session log, when one is reachable.</summary>
    public static void WriteInfo(string message)
    {
        try
        {
            lock (Gate) _sessionLog?.Write(message);
        }
        catch { /* a line that cannot be written is not worth a crash */ }
    }

    /// <summary>
    /// A non-fatal warning to the session log, when one is reachable;
    /// silently dropped when none is.
    /// </summary>
    public static void WriteWarning(string message)
    {
        try
        {
            lock (Gate) _sessionLog?.Write($"WARNING: {message}");
        }
        catch { /* a warning that cannot be written is not worth a crash */ }
    }

    public static void WriteFatal(string source, object? exceptionObject)
    {
        string detail = exceptionObject switch
        {
            Exception ex => ex.ToString(),
            null => "(no exception object)",
            var other => other.ToString() ?? "(unprintable exception object)",
        };
        string line = $"FATAL: {source}: {detail}";
        bool written = false;
        try
        {
            lock (Gate)
            {
                if (_sessionLog is { } log)
                {
                    log.Write(line);
                    written = true;
                }
            }
        }
        catch { /* fall through to the crash file */ }
        if (written) return;
        try
        {
            string folder = LogsFolderPath;
            Directory.CreateDirectory(folder);
            File.AppendAllText(
                Path.Combine(folder, "DayLink-crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {line}{Environment.NewLine}");
        }
        catch { /* the armor itself must never throw */ }
    }
}
