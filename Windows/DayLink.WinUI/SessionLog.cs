using System.Reflection;
using System.Runtime.InteropServices;

namespace DayLink.WinUI;

/// <summary>
/// Troubleshooting log on disk — a self-contained port of the shipping
/// app's Engine/SessionLog for the Round 0 spike (the spike references
/// nothing from the engine yet; the production port will use the engine
/// library's copy). Same on-disk behavior exactly: one file per session
/// in %LOCALAPPDATA%\DayLink\Logs, AutoFlush so a crash loses nothing,
/// every line timestamped, a context header at the top, and the folder
/// pruned to the newest 20 sessions.
/// </summary>
public sealed class SessionLog : IDisposable
{
    public string FilePath { get; }
    public string FolderPath { get; }
    private readonly StreamWriter _writer;
    private readonly object _gate = new();

    public static string LogsFolderPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DayLink", "Logs");

    public SessionLog()
    {
        FolderPath = LogsFolderPath;
        Directory.CreateDirectory(FolderPath);
        FilePath = Path.Combine(FolderPath, "DayLink-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss") + ".log");
        _writer = new StreamWriter(new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            AutoFlush = true,
        };
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0";
        Write("DayLink session log");
        Write($"App: DayLink for Windows {version}");
        Write("Windows App SDK: 2.7.2 (pinned PackageReference Microsoft.WindowsAppSDK)");
        Write($"Windows: {Environment.OSVersion.VersionString} ({RuntimeInformation.OSArchitecture})");
        Write($"Runtime: {RuntimeInformation.FrameworkDescription}");
        Write("---");
        Prune();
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
