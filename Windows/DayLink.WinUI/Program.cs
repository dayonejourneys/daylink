using DayLink.Windows.Engine;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;

namespace DayLink.WinUI;

/// <summary>
/// Hand-written entry point (the project sets DISABLE_XAML_GENERATED_MAIN)
/// carrying the startup armor from FLUENT-EVALUATION.md section 5, in
/// this order:
///
///   0. The goggles-connection setup modes (--driver-setup and its
///      --driver-check / --driver-remove siblings, DriverSetupMode)
///      claim the process before anything else — before the mutex
///      (the running app holds it, and the app's elevated relaunch
///      of itself must not be turned away by it), before the
///      session log, before WinUI. A claimed process does the
///      mode's work and exits with the mode's code; no window
///      ever opens.
///   1. The single-instance Mutex — the same pattern as the shipping
///      WinForms app (field, Dec 4, 2026). The shell builds use their
///      own mutex name so they can be field-tested beside the shipping
///      app (and beside the Round 0 spike); the production WinUI port
///      restores the verbatim "DayLink.SingleInstance" at Round 5.
///   2. The SessionLog is created and CrashLog registered BEFORE
///      Application.Start — strictly stronger than the WinForms order
///      (registration was the form constructor's first act). The log
///      header is on disk before the framework initializes, closing the
///      widest remaining silent-death window.
///   3. AppDomain.UnhandledException and
///      TaskScheduler.UnobservedTaskException route to CrashLog.
///      (Application.UnhandledException is subscribed in the App
///      constructor — it exists only once the Application object does;
///      its policy is log synchronously and let it die during startup.)
///   4. Application.Start.
/// </summary>
public static class Program
{
    /// <summary>
    /// The one session log for the process — the ENGINE's SessionLog
    /// (DayLink.Engine), created in Main before Application.Start and
    /// handed to the window, which writes the engine's Log event
    /// lines into it (GogglesEngine takes no constructor arguments
    /// and never holds the log — the same arrangement as WinForms).
    /// Round 1 had a shell-local SessionLog class; it is deleted —
    /// its own header comment said to swap in the engine's at wiring
    /// time, and the engine's header ("DayLink for Windows 0.9
    /// Preview — session log") is the shipping app's.
    /// </summary>
    internal static SessionLog? SessionLog { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // Step 0 (see the class comment): a driver-setup mode
        // claims this process outright and returns its own code.
        if (DriverSetupMode.TryRun(args, out int driverExit))
        {
            return driverExit;
        }

        using var singleInstance = new Mutex(true, "DayLink.WinUIRound2.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            return 0;
        }

        SessionLog? log = null;
        try
        {
            log = new SessionLog();
            SessionLog = log;
            CrashLog.Register(log);
            log.Write("Startup: Program.Main — session log created and CrashLog registered before Application.Start.");
        }
        catch (Exception ex)
        {
            CrashLog.WriteFatal("session log creation failed in Program.Main", ex);
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.WriteFatal("unhandled exception (AppDomain)", e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.WriteFatal("unobserved task exception", e.Exception);
            e.SetObserved();
        };

        App.BreakStartup = StartupFailureTrigger.IsArmed(args);
        if (App.BreakStartup)
        {
            log?.Write("WARNING: startup failure trigger is ARMED for this launch — a deliberate startup XAML failure follows in App.OnLaunched.");
        }

        ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }
}
