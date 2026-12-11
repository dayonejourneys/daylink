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
        Write($"App: DayLink for Windows {version} Preview");
        Write("Streaming core: DayLink StreamCore");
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
