using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;

namespace DayLink.WinUI;

/// <summary>
/// Round 1 shell window (FLUENT-EVALUATION.md section 7): the full
/// Fluent layout — Mica backdrop, stock caption buttons, header,
/// status/checks card, source tiles, frame-rate radios, five stat
/// tiles, console card, footer — with no engine wiring. Controls are
/// inert except window behaviors: resize, the checks Expander, tile
/// and frame-rate selection. The app is pinned dark in App.xaml
/// (Brock, Dec 11, 2026), so the stock frame and every control render
/// dark regardless of the Windows theme.
///
/// Carries the layout audit forward (the evaluation's section 3 keeps
/// it, and the reason stands: Dec 5's field failure was "exists in
/// code, never painted," and XAML produces the same failure shape).
/// On load and on resize-settle it writes the window size, the four
/// padding measurements against the 16 px invariant, and per-element
/// bounds with clipped/overflow flags to the session log. The audit
/// itself is fully guarded — it must never be able to hurt the window
/// it measures.
/// </summary>
public sealed partial class MainWindow : Window
{
    // The evaluation's layout numbers: default ~880x760, minimum
    // 560x640 (DIP; scaled to physical pixels at apply time).
    private const double DesignWidth = 880;
    private const double DesignHeight = 760;
    private const double MinWidthDip = 560;
    private const double MinHeightDip = 640;

    private bool _initialSizeApplied;
    private bool _clampingToMinimum;
    private DispatcherQueueTimer? _settleTimer;

    public MainWindow()
    {
        InitializeComponent();
        Title = "DayLink";
        SystemBackdrop = new MicaBackdrop();
        LoadLogo();
        SizeChanged += OnSizeChanged;
        CrashLog.WriteInfo("MainWindow created; Mica backdrop requested; theme pinned Dark (App.xaml RequestedTheme).");
    }

    /// <summary>
    /// The header logo, loaded from the file deployed beside the exe
    /// (Assets\DayOneJourneysLogo.png, carried by the csproj Content
    /// item) rather than through the resource index — one less thing
    /// the startup path depends on. A missing or unreadable asset
    /// collapses the image and logs a WARNING; the wordmark still
    /// reads, and the window is never held hostage by a picture.
    /// </summary>
    private void LoadLogo()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "DayOneJourneysLogo.png");
            if (File.Exists(path))
            {
                LogoImage.Source = new BitmapImage(new Uri(path));
            }
            else
            {
                LogoImage.Visibility = Visibility.Collapsed;
                CrashLog.WriteWarning("header logo asset missing beside the exe: " + path);
            }
        }
        catch (Exception ex)
        {
            LogoImage.Visibility = Visibility.Collapsed;
            CrashLog.WriteWarning("header logo failed to load: " + ex.Message);
        }
    }

    private void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialSizeApplied) return;
        _initialSizeApplied = true;
        try
        {
            double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
            var size = new SizeInt32(
                (int)Math.Round(DesignWidth * scale),
                (int)Math.Round(DesignHeight * scale));
            AppWindow.Resize(size);
            var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            AppWindow.Move(new PointInt32(
                workArea.X + (workArea.Width - size.Width) / 2,
                workArea.Y + (workArea.Height - size.Height) / 2));
        }
        catch (Exception ex)
        {
            CrashLog.WriteWarning("initial window sizing failed: " + ex.Message);
        }
        WriteLayoutAudit("load");
    }

    private void OnSizeChanged(object sender, WindowSizeChangedEventArgs args)
    {
        // The sane minimum (evaluation section 2): WinUI has no
        // minimum-size property on Window, so an undersized drag is
        // answered by resizing back to the floor. The guard keeps the
        // resize we issue ourselves from re-entering this handler.
        if (!_clampingToMinimum && _initialSizeApplied)
        {
            try
            {
                double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
                int minWidth = (int)Math.Round(MinWidthDip * scale);
                int minHeight = (int)Math.Round(MinHeightDip * scale);
                var size = AppWindow.Size;
                int width = Math.Max(size.Width, minWidth);
                int height = Math.Max(size.Height, minHeight);
                if (width != size.Width || height != size.Height)
                {
                    _clampingToMinimum = true;
                    try { AppWindow.Resize(new SizeInt32(width, height)); }
                    finally { _clampingToMinimum = false; }
                }
            }
            catch { /* a failed clamp is a smaller window, not a crash */ }
        }

        // Resize-settle: audit once the drag goes quiet, not per move.
        if (_initialSizeApplied)
        {
            _settleTimer ??= CreateSettleTimer();
            _settleTimer.Stop();
            _settleTimer.Start();
        }
    }

    private DispatcherQueueTimer CreateSettleTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(450);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => WriteLayoutAudit("resize-settle");
        return timer;
    }

    private void WriteLayoutAudit(string when)
    {
        try
        {
            var root = RootGrid;
            double rootWidth = root.ActualWidth;
            double rootHeight = root.ActualHeight;
            double scale = root.XamlRoot?.RasterizationScale ?? 1.0;
            CrashLog.WriteInfo(
                $"Layout audit ({when}): app window {AppWindow.Size.Width}x{AppWindow.Size.Height} px; " +
                $"root {rootWidth:F0}x{rootHeight:F0} DIP; rasterization scale {scale:F2}.");

            var header = BoundsIn(HeaderPanel);
            var footer = BoundsIn(FooterText);
            CrashLog.WriteInfo(
                $"  padding: left {header.Left:F1}, top {header.Top:F1}, " +
                $"right {rootWidth - header.Right:F1}, bottom {rootHeight - footer.Bottom:F1} " +
                "(invariant: 16 on all four sides at every size).");

            var elements = new (string Name, FrameworkElement Element)[]
            {
                ("header", HeaderPanel),
                ("statusCard", StatusCard),
                ("sourceCard", SourceCard),
                ("statsRow", StatsRow),
                ("consoleCard", ConsoleCard),
                ("footer", FooterText),
                ("connect", ConnectButton),
                ("tiles", TilesGrid),
            };
            var clipped = new List<string>();
            foreach (var (name, element) in elements)
            {
                var b = BoundsIn(element);
                bool overflow = b.Left < -0.6 || b.Top < -0.6 ||
                                b.Right > rootWidth + 0.6 || b.Bottom > rootHeight + 0.6;
                if (overflow) clipped.Add(name);
                CrashLog.WriteInfo(
                    $"  {name}: {b.Width:F0}x{b.Height:F0} at ({b.Left:F0},{b.Top:F0})" +
                    (overflow ? " — CLIPPED/OVERFLOW" : ""));
            }
            CrashLog.WriteInfo(clipped.Count == 0
                ? "  clipped/overflow: none"
                : $"  clipped/overflow: {string.Join(", ", clipped)}");
        }
        catch (Exception ex)
        {
            CrashLog.WriteWarning($"layout audit ({when}) failed: {ex.Message}");
        }
    }

    private Rect BoundsIn(FrameworkElement element)
        => element.TransformToVisual(RootGrid)
                  .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
}
