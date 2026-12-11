using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace DayLink.WinUI;

/// <summary>
/// Round 0 spike window: Mica backdrop (the Fluent base material —
/// FLUENT-EVALUATION.md section 2), the standard caption buttons the
/// stock Window provides, and one identifying text line. Nothing else;
/// the real shell is Round 1.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Title = "DayLink";
        SystemBackdrop = new MicaBackdrop();
        CrashLog.WriteInfo("MainWindow created; Mica backdrop requested.");
    }
}
