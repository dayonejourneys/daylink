using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Interop;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;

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
/// Brock's Round 1 verdict (Dec 11, 2026, the shell screenshot beside
/// a Chrome window): the overall look is approved, and the frame
/// should move toward Chrome — a black title bar, softer rounder
/// corners, a softer rounder font. ApplyChromeFrame below colors the
/// STANDARD title bar (no content extension this round — that stays
/// deferred, on record in README-Round1.md) and requests the roundest
/// corner preference the OS hands a standard window; the font is
/// declarative (App.xaml). Every step is guarded: a frame the OS
/// refuses to restyle stays a standard frame, never a failed window.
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
    // Layout numbers (DIP; scaled to physical pixels at apply time).
    // Width is the evaluation's: default 880, minimum 560. Height
    // grew with the console floor (Dec 11, 2026): with the checks
    // Expander expanded and the console row guaranteed its 196
    // minimum, the shell's content floor measures ~880 DIP (header
    // ~56, status card ~256, source card ~202, stats ~63, console
    // 196, footer ~15, row spacing 60, root padding 32), plus ~26
    // when the status headline wraps at minimum width. The minimum
    // height is that floor rounded up — Brock's standing rule is
    // that the window's minimum tracks its content — and the default
    // adds working room above it, the console well taking the extra.
    private const double DesignWidth = 880;
    private const double DesignHeight = 944;
    private const double MinWidthDip = 560;
    private const double MinHeightDip = 908;

    private bool _initialSizeApplied;
    private bool _clampingToMinimum;
    private DispatcherQueueTimer? _settleTimer;

    public MainWindow()
    {
        InitializeComponent();
        Title = "DayLink";
        SystemBackdrop = new MicaBackdrop();
        ApplyChromeFrame();
        LoadLogo();
        LogFontDeployment();
        SizeChanged += OnSizeChanged;
        CrashLog.WriteInfo("MainWindow created; Mica backdrop requested; theme pinned Dark (App.xaml RequestedTheme).");
    }

    // DWM window corner preference (dwmapi): attribute 33,
    // DWMWCP_ROUND = 2 — the roundest of the standard preferences
    // (0 default, 1 do-not-round, 2 round, 3 round-small). Plain
    // DllImport marshaling of an int: no unsafe code (the
    // AllowUnsafeBlocks comment in the csproj stands — that flag
    // covers the SDK's generated code only, and this is not it).
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>
    /// Brock's Chrome direction (Dec 11, 2026), the low-risk half:
    /// the standard title bar, colored — not replaced. The colors are
    /// Chrome's dark frame palette: near-black bar (#202124, Chrome's
    /// dark frame gray), white title and caption glyphs, transparent
    /// button rests, gray hover/pressed steps; the inactive set keeps
    /// the same near-black with dimmed text so the bar never flashes
    /// light when the window loses focus. Two honest limits of the
    /// standard frame, recorded rather than hidden: the coloring API
    /// shades all three caption buttons uniformly (no per-button red
    /// close hover — that needs a self-drawn frame), and the corner
    /// radius is the OS's own (~8 px on Windows 11): DWMWCP_ROUND
    /// requests the roundest preference a standard window is offered,
    /// but Chrome's larger radius comes from Chrome drawing its own
    /// frame, which this round deliberately does not do. On Windows
    /// 11 the default is already round, so the call is an explicit
    /// request of a state that mostly already holds — it is made and
    /// logged anyway, so the log says what was asked and answered.
    /// Fully guarded, in pieces: a refused color set or corner call
    /// logs a WARNING and the standard frame stands.
    /// </summary>
    private void ApplyChromeFrame()
    {
        try
        {
            var titleBar = AppWindow.TitleBar;
            if (titleBar is not null)
            {
                var frameBlack = Color.FromArgb(0xFF, 0x20, 0x21, 0x24);
                var white = Colors.White;
                var dimmed = Color.FromArgb(0xFF, 0x9A, 0xA0, 0xA6);
                var transparent = Color.FromArgb(0x00, 0x00, 0x00, 0x00);
                titleBar.BackgroundColor = frameBlack;
                titleBar.ForegroundColor = white;
                titleBar.ButtonBackgroundColor = transparent;
                titleBar.ButtonForegroundColor = white;
                titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0xFF, 0x3F, 0x40, 0x42);
                titleBar.ButtonHoverForegroundColor = white;
                titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0xFF, 0x51, 0x53, 0x56);
                titleBar.ButtonPressedForegroundColor = white;
                titleBar.InactiveBackgroundColor = frameBlack;
                titleBar.InactiveForegroundColor = dimmed;
                titleBar.ButtonInactiveBackgroundColor = transparent;
                titleBar.ButtonInactiveForegroundColor = dimmed;
                CrashLog.WriteInfo("Title bar colored Chrome-dark: background #202124, white glyphs, matching inactive set.");
            }
            else
            {
                CrashLog.WriteWarning("AppWindow.TitleBar was null; the standard frame stands uncolored.");
            }
        }
        catch (Exception ex)
        {
            CrashLog.WriteWarning("title bar coloring failed (standard frame stands): " + ex.Message);
        }

        try
        {
            int preference = DwmwcpRound;
            int hr = DwmSetWindowAttribute(
                WindowNative.GetWindowHandle(this),
                DwmwaWindowCornerPreference, ref preference, sizeof(int));
            CrashLog.WriteInfo(hr == 0
                ? "Window corner preference requested: DWMWCP_ROUND (the roundest standard preference; radius is the OS's)."
                : $"Window corner preference request answered 0x{hr:X8} (nonzero — the OS default stands).");
        }
        catch (Exception ex)
        {
            CrashLog.WriteWarning("window corner preference failed (OS default stands): " + ex.Message);
        }
    }

    /// <summary>
    /// The bundled-font deployment check: the three Nunito files must
    /// sit beside the exe (Assets\Fonts) for the App.xaml family
    /// string to resolve to Nunito rather than its Segoe UI fallback.
    /// The log line is the deployment half of the proof; Brock's
    /// screenshot is the rendering half. A missing file is a WARNING,
    /// never a startup failure — the fallback in the family string is
    /// exactly for this case.
    /// </summary>
    private void LogFontDeployment()
    {
        try
        {
            string fontsDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
            string[] files = { "Nunito-Regular.ttf", "Nunito-SemiBold.ttf", "Nunito-Bold.ttf" };
            var missing = files.Where(f => !File.Exists(Path.Combine(fontsDir, f))).ToList();
            CrashLog.WriteInfo(missing.Count == 0
                ? "App font deployed: Nunito Regular/SemiBold/Bold beside the exe (Assets\\Fonts)."
                : "App font INCOMPLETE beside the exe — missing " + string.Join(", ", missing) +
                  "; the family string falls back to Segoe UI for the missing weights.");
            if (missing.Count > 0)
                CrashLog.WriteWarning("Nunito deployment incomplete; see the font line above.");
        }
        catch (Exception ex)
        {
            CrashLog.WriteWarning("font deployment check failed: " + ex.Message);
        }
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

            // The console gets its own line (Dec 11, 2026): Brock's
            // first field screenshot showed the expanded checks
            // starving it to a strip, and the fix is a row minimum —
            // this number is how the next field log settles whether
            // the console actually holds its height at real sizes,
            // instead of anyone judging a strip from a photo.
            CrashLog.WriteInfo(
                $"  console: card {ConsoleCard.ActualHeight:F0} DIP high, well {ConsoleWell.ActualHeight:F0} DIP " +
                $"(row floor 196; the well at ~98 shows the five startup lines whole).");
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
