namespace DayLink.Windows;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Single-instance guard (field, Dec 4, 2026): two Windows
        // copies were seen running side by side in Brock's VM logs,
        // both able to drive adb and the goggles. The Mac build
        // sweeps duplicate copies on launch; this is the Windows
        // equivalent. The first instance holds the named mutex for
        // its whole run; a second copy finds it held and closes
        // quietly, before any window or session log is created.
        using var singleInstance = new Mutex(true, "DayLink.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
