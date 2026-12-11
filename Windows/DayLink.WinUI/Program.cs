using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;

namespace DayLink.WinUI;

/// <summary>
/// Hand-written entry point (the project sets DISABLE_XAML_GENERATED_MAIN)
/// carrying the startup armor from FLUENT-EVALUATION.md section 5, in
/// this order:
///
///   1. The single-instance Mutex — the same pattern as the shipping
///      WinForms app (field, Dec 4, 2026). The spike uses its own mutex
///      name so it can be field-tested beside the shipping app; the
///      production WinUI port restores the verbatim
///      "DayLink.SingleInstance".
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
    [STAThread]
    public static void Main(string[] args)
    {
        using var singleInstance = new Mutex(true, "DayLink.WinUISpike.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            return;
        }

        SessionLog? log = null;
        try
        {
            log = new SessionLog();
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

        App.BreakStartup = SpikeFailureTrigger.IsArmed(args);
        if (App.BreakStartup)
        {
            log?.Write("WARNING: spike failure trigger is ARMED for this launch — a deliberate startup XAML failure follows in App.OnLaunched.");
        }

        ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }
}
