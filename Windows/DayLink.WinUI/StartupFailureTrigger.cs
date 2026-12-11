using Microsoft.UI.Xaml.Markup;

namespace DayLink.WinUI;

/// <summary>
/// Armor gate instrument — SHELL BUILDS ONLY, never ships in a
/// release build. (Round 0's spike carried it as SpikeFailureTrigger;
/// renamed for the shell era, mechanism unchanged.)
///
/// The field gate for every shell round must prove that a build whose
/// startup XAML fails leaves a FATAL artifact in the session log
/// instead of dying silently (the Dec 10, 2026 failure shape this
/// whole armor exists to retire). This trigger simulates that class
/// on demand.
///
/// Armed by either:
///   * command-line argument:  --break-startup
///   * marker file:            BREAK-STARTUP.txt beside the exe
///     (in the install folder, %LOCALAPPDATA%\DayLink-WinUI-Round1)
///
/// When armed, App.OnLaunched calls Trigger() before creating the main
/// window: a XamlReader.Load of markup naming a type that does not
/// exist, which throws XamlParseException — the same exception family
/// as a real startup XAML parse failure. App.OnLaunched's catch writes
/// the FATAL line and shows the code-built fallback window.
/// </summary>
internal static class StartupFailureTrigger
{
    public const string MarkerFileName = "BREAK-STARTUP.txt";

    public static bool IsArmed(string[] args)
    {
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--break-startup", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        try
        {
            return File.Exists(Path.Combine(AppContext.BaseDirectory, MarkerFileName));
        }
        catch
        {
            return false;
        }
    }

    public static void Trigger()
    {
        const string brokenXaml =
            "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
            "<DayLink.DoesNotExist /></Grid>";
        _ = XamlReader.Load(brokenXaml);
    }
}
