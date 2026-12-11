using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DayLink.WinUI;

public partial class App : Application
{
    /// <summary>Set by Program.Main from the startup failure trigger.</summary>
    internal static bool BreakStartup;

    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        // Policy (FLUENT-EVALUATION.md section 5): log synchronously and
        // let it die during startup — a dead app with a FATAL line beats
        // a zombie window. Handled is deliberately left false here;
        // positively-identified presentation-only exceptions may set it
        // in later rounds, never by default.
        CrashLog.WriteFatal("unhandled exception (Application.UnhandledException)", e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            if (BreakStartup)
            {
                // Deliberate startup XAML failure (the armor gate,
                // re-run on every shell round). Throws
                // XamlParseException; the catch below is the armor
                // path under test.
                StartupFailureTrigger.Trigger();
            }

            _window = new MainWindow();
            _window.Activate();
            CrashLog.WriteInfo("Startup: MainWindow activated.");
        }
        catch (Exception ex)
        {
            CrashLog.WriteFatal("startup failure in App.OnLaunched", ex);
            ShowFallbackWindow();
        }
    }

    /// <summary>
    /// The code-built fallback window: plain Window + TextBlock, no
    /// XAML anywhere in this path, so it cannot fail the same way the
    /// XAML path just did. It names the log folder so the failure is
    /// reportable instead of silent.
    /// </summary>
    private static void ShowFallbackWindow()
    {
        try
        {
            var window = new Window
            {
                Title = "DayLink — startup problem",
            };
            var panel = new StackPanel
            {
                Padding = new Thickness(24),
                Spacing = 8,
                MaxWidth = 520,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            panel.Children.Add(new TextBlock
            {
                Text = "DayLink hit a startup problem and could not open its main window.",
                FontSize = 16,
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(new TextBlock
            {
                Text = "The details were written to the session log in " + SessionLog.LogsFolderPath +
                       " — look for the newest DayLink-*.log file (or DayLink-crash.log) and send it over.",
                TextWrapping = TextWrapping.Wrap,
            });
            window.Content = panel;
            window.Activate();
        }
        catch (Exception ex)
        {
            CrashLog.WriteFatal("fallback window also failed", ex);
        }
    }
}
