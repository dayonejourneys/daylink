using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using DayLink.Windows;
using DayLink.Windows.Engine;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using WinRT.Interop;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;

namespace DayLink.WinUI;

/// <summary>
/// Round 2: the Round 1 Fluent shell wired to the real engine
/// (FLUENT-EVALUATION.md section 7). The engine is the DayLink.Engine
/// class library — byte-identical copies of the WinForms project's
/// Engine/*.cs + GaSecret.cs — and this window's behavior is a port
/// of the WinForms MainForm, which is the SPEC: every rule below was
/// re-derived from its source, not from the checklist's memory of it.
///
/// The RefreshUi rules, as re-derived (MainForm.RefreshUi and the
/// state handler it hangs off):
///
///   * sessionLive: set when the engine state becomes Connecting or
///     Streaming, and at launch when the setup check finds a goggles
///     serial; kept through Stop; cleared only on the
///     Rebooting -&gt; Disconnected transition. (Round 2 keeps the
///     flag and its transitions; its consumer — the About dialog's
///     Disconnect &amp; Reboot enable — lands in Round 3.)
///   * stream_start analytics fires on the transition INTO Streaming.
///   * busy = EnablingAdb | WaitingReplug | StartingMods |
///     Connecting | Rebooting.
///   * Connect enabled = (Disconnected | Failed) AND (full screen OR
///     a window pick exists). Stop enabled = Streaming OR busy.
///   * Headline = the engine's Detail, verbatim; its style follows
///     the S4 test (the Mac's): length &gt; 60 OR contains ". " →
///     body style, else subtitle style.
///   * The bridge-warning banner shows exactly while the engine's
///     BridgeWarning is set.
///   * The pill follows the S2 mapping (below) — the Mac's seven
///     words for the engine's eight states.
///   * The sleep hold (SetThreadExecutionState, system + display) is
///     held only while Streaming and released in every other state,
///     driven from RefreshUi.
///   * The window's minimum height grows by the banner row's height
///     while any banner is open (the WinForms minimum-size rule).
///   * If the beta has expired, ApplyBetaEnded runs after the enable
///     logic and overrides the headline and Connect.
///
/// Round 2 wiring fixes the evaluation prescribed (section 6): P7 —
/// the frame-rate radios disable while Connecting or Streaming (the
/// WinForms app never disables them); P8 — the frame-rate warning
/// line (the Mac's frameRateWarning, verbatim) under the Connect
/// row. Everything Round 1 established stays: pinned dark, Nunito,
/// the Chrome frame, the armor, the layout audit, 16 px padding,
/// checks collapsed at launch.
///
/// The app is pinned dark in App.xaml (Brock, Dec 11, 2026), so the
/// stock frame and every control render dark regardless of the
/// Windows theme.
///
/// Round 3, the picker half (Brock's field report, Dec 12, 2026):
/// tapping the App Window tile now opens the app chooser, as on
/// the Mac — a ContentDialog carrying the Mac picker's rules
/// (select-then-OK: a tap selects a pending pick, OK commits,
/// Cancel discards, Return = OK, Escape = Cancel, double-click a
/// row commits it, the list refreshes every second so a quit app
/// disappears, and a vanished pending pick falls back to the
/// committed pick or disables OK). Only the Mac's BEHAVIOR was
/// ported: the dialog follows this app's pinned dark Fluent theme,
/// not the Mac sheet's light palette. The same round retires the
/// P5 divergence at Brock's word: Full Screen is the source at
/// every launch, as on the Mac — the saved mode is no longer
/// restored (a saved app pick still is, as a candidate).
///
/// The goggles-connection setup (Brock's decision, Dec 12, 2026 —
/// DRIVER-INSTALL-RESEARCH.md section 4.1): on a Windows machine
/// where nothing has yet given DayLink permission to talk to the
/// goggles, toolya's first step fails in exactly two shapes — the
/// goggles answer nothing ("silent on every DUML pipe") or are
/// invisible to it ("goggles not found (VID 0x2ca3…") — both seen
/// in the Dec 12, 2026 field logs. The app layer watches the
/// engine's log for those two lines; when a Connect then lands on
/// Failed AND the goggles are verifiably plugged into this
/// computer AND their pre-setup interface is not already served by
/// WinUSB, it offers the one-time setup: a plain explanation
/// (DriverSetup.cs carries the exact words), one Windows prompt,
/// and the app relaunches ITSELF elevated with --driver-setup to
/// do the work (DriverSetupMode.cs — there is no separate helper;
/// Brock's call, Dec 12, 2026). The engine library is untouched —
/// detection rides the state and log lines the app already
/// receives.
///
/// Round 4 (the Dec 12, 2026 parity review, items 1-3): committed
/// source picks now reach the capture — the Full Screen tile and
/// the chooser's commits funnel into the engine's SwitchSourceAsync
/// while a session is live (the Mac's applySourcePick), so a window
/// pick switches the running stream instead of waiting for the
/// next Connect; and the status card gains the Mac's Connect setup
/// presentation — while a Connect is in its setup phases, the
/// setup card (logo, "Setting up your goggles", a progress bar
/// stepped from the engine's states, the phase as caption)
/// replaces the card's ordinary rows, exactly the Mac's rule, and
/// clears on any terminal state.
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
    // Round 2: the floor is a field, not a constant — an open banner
    // raises it by the banner row's measured height (UpdateMinimumSize).
    private const double DesignWidth = 880;
    private const double DesignHeight = 944;
    private const double MinWidthDip = 560;
    private const double BaseMinHeightDip = 908;
    private double _minHeightDip = BaseMinHeightDip;

    private bool _initialSizeApplied;
    private bool _clampingToMinimum;
    private DispatcherQueueTimer? _settleTimer;

    // --- Engine wiring state (the MainForm port) ---
    private readonly SessionLog _sessionLog;
    private readonly GogglesEngine _engine;
    private EngineState _state = EngineState.Disconnected;
    private bool _sessionLive;
    private bool _uiReady;
    private bool _loadingSettings = true;
    private bool _shutdownStarted;
    private bool _appMode;
    private string _appName = "";
    private bool _pickerOpen;
    // The Connect setup card (Round 4): _inSetup while a Connect is
    // in its setup phases; _setupProgress only ever rises within
    // one setup (the Mac's setupPhase takes the max); the ordinary
    // status card height is remembered so the window's minimum
    // floor can grow by the setup card's extra while it shows —
    // the banner row's rule, applied to the card.
    private bool _inSetup;
    private double _setupProgress;
    private double _statusCardOrdinaryHeight;
    // The driver-shaped Connect failure, as seen in the engine's
    // log this attempt (set on engine threads, consumed on the UI
    // thread at the Failed transition): toolya found the goggles
    // silent, or could not see them at all.
    private volatile bool _toolyaUsbFailureSeen;
    private bool _driverOfferOpen;
#if DAYLINK_DJI
    // The alternate build's Virtual Flight session (Goggles 2 /
    // Integra), when one is running. _vfActive is what RefreshUi
    // reads to take its headline and goggles line from the VF
    // session instead of the Goggles 3 engine; it is set when a VF
    // Connect starts and cleared when the session lands back on
    // Disconnected (see OnVfState). The mainline build compiles
    // none of this — the VF path exists only in the alternate
    // build (Brock's two-build-line decision, Dec 14, 2026).
    private Vf.VfSession? _vf;
    private bool _vfActive;
#endif
    private List<AppWindowInfo> _detectedApps = new();
    private int _displayHz;
    private string _analyticsId = "";
    private readonly string _sessionId =
        ((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(CultureInfo.InvariantCulture);
    private string _updateUrl = "https://daylink.brockbrown.org/buy/";
    private string? _updateMessage;
    private string? _lastStatsLine;
    // The S4 headline styles, resolved once in the constructor
    // (ResolveHeadlineStyles): a resource lookup on the RefreshUi
    // path must never be able to take the window down — a style
    // that fails to resolve leaves the headline in its current
    // style, with a WARNING in the session log.
    private Style? _headlineBodyStyle;
    private Style? _headlineSubtitleStyle;
    private readonly List<(string Stamp, string Line)> _consoleRows = new();

    private const string Edition = "Preview";
    private static readonly DateTime BetaEnd = new(2027, 1, 1);
    // A5: the Mac's rule carries its edition guard
    // (dayLinkBetaExpired = dayLinkEdition == "Preview" && Date()
    // >= dayLinkBetaEnd) — the cutoff applies to Preview builds,
    // not to any build that happens to ship this code.
    private static bool BetaExpired => Edition == "Preview" && DateTime.Now >= BetaEnd;

    public MainWindow()
    {
        var log = Program.SessionLog;
        if (log is null)
        {
            // Program.Main creates the log before Application.Start;
            // this is only reachable if that creation itself failed,
            // in which case a fresh log here still beats none.
            log = new SessionLog();
            CrashLog.Register(log);
        }
        _sessionLog = log;
        _engine = new GogglesEngine();

        InitializeComponent();
        Title = "DayLink";
        SystemBackdrop = new MicaBackdrop();
        ApplyChromeFrame();
        LoadLogo();
        LogFontDeployment();
        SizeChanged += OnSizeChanged;
        Closed += OnWindowClosed;
        CrashLog.WriteInfo("MainWindow created; Mica backdrop requested; theme pinned Dark (App.xaml RequestedTheme).");

        ResolveHeadlineStyles();

        _uiReady = true;
        WireEngine();

        // The constructor sequence, in the WinForms order: present
        // the disconnected state, note the beta if it has ended, then
        // settings, analytics, display rate, the startup checks and
        // the update check.
        RefreshUi();
        if (BetaExpired)
            FormLog("Beta build expired: this beta ended on January 1, 2027. Get the current version at https://getdaylink.com");
        LoadSettings();
        EnsureAnalyticsId();
        GaEvent("app_launch");
        InitDisplayRate();
        RefreshUi();
        _ = RefreshSetupAsync();
        _ = CheckForUpdateAsync();
    }

    // ------------------------------------------------------------------
    // Engine events
    // ------------------------------------------------------------------

    /// <summary>
    /// The engine's three events, with the WinForms invariants kept:
    /// a log line's timestamp is captured at event time, the FILE is
    /// written first, and only then is the console row posted — even
    /// a UI crash keeps the log. Engine events arrive on engine
    /// threads; everything visual marshals to the UI thread.
    /// </summary>
    private void WireEngine()
    {
        _engine.Log += line =>
        {
            var stamp = DateTime.Now;
            _sessionLog.Write(line);
            // The two driver-shaped toolya outcomes (Dec 12, 2026
            // field logs): the goggles enumerated but answered
            // nothing, or toolya could not see them at all. Both
            // are what a missing WinUSB binding looks like from
            // inside toolya — and both are told apart from a
            // genuine not-plugged-in at the Failed transition,
            // where the app checks this machine's USB for itself
            // (MaybeOfferDriverSetup).
            if (line.Contains("silent on every DUML pipe", StringComparison.OrdinalIgnoreCase)
                || line.Contains("goggles not found (VID 0x2ca3", StringComparison.OrdinalIgnoreCase))
                _toolyaUsbFailureSeen = true;
            RunOnUi(() => AddLogRow(stamp, line));
        };
        _engine.StateChanged += () =>
        {
            // StateChanged is a bare Action (no payload): the state is
            // read from the engine, captured here at event time so the
            // transition bookkeeping in OnEngineState sees every step,
            // exactly as the WinForms host reads _engine.State.
            var state = _engine.State;
            RunOnUi(() => OnEngineState(state));
        };
        _engine.StatsUpdated += stats => RunOnUi(() => OnStats(stats));
    }

    private void RunOnUi(Action action)
    {
        var dq = DispatcherQueue;
        if (dq is null || dq.HasThreadAccess) action();
        else if (!dq.TryEnqueue(() => action()))
            _sessionLog.Write("WARNING: a UI update was dropped — the UI queue is unavailable.");
    }

    private void OnEngineState(EngineState state)
    {
        var prevState = _state;
        _state = state;
        if (state is EngineState.Connecting or EngineState.Streaming) _sessionLive = true;
        if (prevState == EngineState.Rebooting && state == EngineState.Disconnected) _sessionLive = false;
        if (state == EngineState.Streaming && prevState != EngineState.Streaming) GaEvent("stream_start");
        RefreshUi();
        if (state == EngineState.Failed && _toolyaUsbFailureSeen)
        {
            _toolyaUsbFailureSeen = false;
            if (!BetaExpired) _ = MaybeOfferDriverSetupAsync();
        }
    }

    private void OnStats(StreamStats stats)
    {
        StatShownValue.Text = FormattableString.Invariant($"{stats.ShownFps:F0} fps");
        StatUniqueValue.Text = stats.UniqueFps is double unique
            ? FormattableString.Invariant($"{unique:F0} fps") : "—";
        StatRttValue.Text = FormattableString.Invariant($"{stats.RttMedianMs:F0} ms");
        StatDecodeValue.Text = FormattableString.Invariant($"{stats.DecodeMs:F1} ms");
        StatQueueValue.Text = FormattableString.Invariant($"{stats.Queue} · drop {stats.Drop}");
        _lastStatsLine = FormattableString.Invariant(
            $"Last stats: shown {stats.ShownFps:F0} fps · round trip {stats.RttMedianMs:F0} ms · decode {stats.DecodeMs:F1} ms · queue {stats.Queue} · drop {stats.Drop}");
    }

    /// <summary>
    /// Resolve the two S4 headline styles once, here in the
    /// constructor, instead of looking them up on every RefreshUi.
    /// TryGetValue + an is-check: if a key is ever missing (a theme
    /// change, a dictionary edit), the field stays null, RefreshUi
    /// leaves the headline in whatever style it already has, and
    /// the miss is a WARNING in the session log — never the
    /// startup exception the raw indexer + cast could hide.
    /// </summary>
    private void ResolveHeadlineStyles()
    {
        var resources = Application.Current.Resources;
        if (resources.TryGetValue("BodyTextBlockStyle", out var body) && body is Style bodyStyle)
            _headlineBodyStyle = bodyStyle;
        else
            _sessionLog.Write("WARNING: BodyTextBlockStyle was not found in the application resources; long status headlines keep the headline's default style.");
        if (resources.TryGetValue("SubtitleTextBlockStyle", out var subtitle) && subtitle is Style subtitleStyle)
            _headlineSubtitleStyle = subtitleStyle;
        else
            _sessionLog.Write("WARNING: SubtitleTextBlockStyle was not found in the application resources; short status headlines keep the headline's default style.");
    }

    // ------------------------------------------------------------------
    // RefreshUi — the re-derived rules (see the class comment)
    // ------------------------------------------------------------------

    /// <summary>
    /// The status detail the window presents: the Goggles 3
    /// engine's, or — in the alternate build only, while a Virtual
    /// Flight session is the live one — the VF session's. In the
    /// mainline build this is exactly _engine.Detail.
    /// </summary>
    private string ActiveDetail()
    {
#if DAYLINK_DJI
        if (_vfActive && _vf is not null) return _vf.Detail;
#endif
        return _engine.Detail;
    }

    private void RefreshUi()
    {
        if (!_uiReady) return;
        var state = _state;
        string pick = _appMode ? _appName : "";

        PillText.Text = PillWord(state);
        PillDot.Fill = PillBrush(state);

        string detail = ActiveDetail();
        HeadlineText.Text = detail;
        // S4 (the Mac's test, verbatim): a long or multi-sentence
        // detail reads at body size, a short one at subtitle size.
        // The styles were resolved once in the constructor; a style
        // that failed to resolve leaves the headline as it is.
        var headlineStyle = detail.Length > 60 || detail.Contains(". ")
            ? _headlineBodyStyle : _headlineSubtitleStyle;
        if (headlineStyle is not null) HeadlineText.Style = headlineStyle;

        WarningBanner.IsOpen = _engine.BridgeWarning;
        UpdateBannerRowVisibility();

        // The engine's Serial is null until the goggles are first
        // seen (and Firmware is null until the Connect handshake):
        // both are string? by declaration, and RefreshUi runs before
        // either exists — the constructor's first call is the proof
        // (field log DayLink-2026-12-11-154011.log, the NRE at the
        // old line 248). Read them through ?? "" everywhere.
        string serial = _engine.Serial ?? "";
        bool hasSerial = serial.Length > 0;
        SerialLine.Visibility = hasSerial ? Visibility.Visible : Visibility.Collapsed;
        if (hasSerial)
            SerialLine.Text = $"Goggles serial {serial} · 1920×1080 · {SelectedFps()} fps · {_engine.BitrateMbit} Mbit/s";
#if DAYLINK_DJI
        // The VF path has no serial to show — its identity answer
        // names the model, not a serial — so while a VF session is
        // live the line carries the model and the session's own
        // numbers instead.
        if (_vfActive && _vf is not null)
        {
            SerialLine.Visibility = Visibility.Visible;
            SerialLine.Text = $"{_vf.ModelDisplay} · 1920×1080 · {_vf.FrameRate} fps · {_vf.BitrateMbit} Mbit/s";
        }
#endif

        bool busy = state is EngineState.EnablingAdb or EngineState.WaitingReplug
            or EngineState.StartingMods or EngineState.Connecting or EngineState.Rebooting;
        ConnectButton.IsEnabled = (state is EngineState.Disconnected or EngineState.Failed)
            && (!_appMode || pick.Length > 0);
        StopButton.IsEnabled = state == EngineState.Streaming || busy;

        // P7 (the evaluation's wiring fix): the frame-rate choice is
        // read at Connect and must not move mid-flight.
        bool fpsEnabled = state is not (EngineState.Connecting or EngineState.Streaming);
        Fps60Radio.IsEnabled = Fps100Radio.IsEnabled = Fps120Radio.IsEnabled = fpsEnabled;

        UpdateSimHint();
        UpdateSetupCard(state);

        string? warning = FrameRateWarning();
        FrameRateWarningText.Text = warning ?? "";
        FrameRateWarningText.Visibility = warning is null ? Visibility.Collapsed : Visibility.Visible;

        // The banner row's height is only true after a layout pass;
        // recompute the minimum at low priority, and again in the
        // resize-settle audit.
        DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, UpdateMinimumSize);
        UpdateAwakeHold();

        if (BetaExpired) ApplyBetaEnded();
    }

    // ------------------------------------------------------------------
    // The Connect setup card (Round 4; the Mac's connectSetupView)
    // ------------------------------------------------------------------

    /// <summary>
    /// The setup card's driver, called from RefreshUi on every
    /// state change. Shown exactly while a Connect is in its setup
    /// phases — the engine's EnablingAdb, WaitingReplug,
    /// StartingMods and Connecting states — and cleared on any
    /// terminal state, the Mac's rule (setStatus clears
    /// inConnectSetup on any terminal status). The bar is stepped
    /// from the engine's states, mirroring the Mac's setupPhase
    /// values: EnablingAdb 0.05 "Looking for your goggles…",
    /// WaitingReplug 0.05 "Still looking for the goggles…",
    /// StartingMods 0.35 "Setting up DayLink on the goggles…" on a
    /// first install or 0.8 "Goggles already set up." when the mods
    /// only need starting, Connecting 0.9 "Starting the stream…".
    /// The install/start distinction rides the engine's Detail,
    /// which is where the engine itself makes it. Progress takes
    /// the max within one setup (the Mac's setupPhase rule), so a
    /// state that revisits an earlier step never moves the bar
    /// backwards; entering setup afresh resets it.
    /// </summary>
    private void UpdateSetupCard(EngineState state)
    {
        bool show = state is EngineState.EnablingAdb or EngineState.WaitingReplug
            or EngineState.StartingMods or EngineState.Connecting;
        if (show)
        {
            if (!_inSetup) { _inSetup = true; _setupProgress = 0; }
            var (text, progress) = state switch
            {
                EngineState.EnablingAdb => ("Looking for your goggles…", 0.05),
                EngineState.WaitingReplug => ("Still looking for the goggles…", 0.05),
                EngineState.StartingMods => _engine.Detail.StartsWith("Setting up DayLink", StringComparison.Ordinal)
                    ? ("Setting up DayLink on the goggles…", 0.35)
                    : ("Goggles already set up.", 0.8),
                _ => ("Starting the stream…", 0.9),
            };
            _setupProgress = Math.Max(_setupProgress, progress);
            SetupPhaseText.Text = text;
            SetupProgressBar.Value = _setupProgress;
        }
        else
        {
            _inSetup = false;
            _setupProgress = 0;
            // The card's ordinary height, remembered while it is
            // what's showing: UpdateMinimumSize grows the floor by
            // the setup card's extra over this, the banner rule.
            if (StatusCard.ActualHeight > 0) _statusCardOrdinaryHeight = StatusCard.ActualHeight;
        }
        SetupPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        var ordinary = show ? Visibility.Collapsed : Visibility.Visible;
        StatusHeadlineGrid.Visibility = ordinary;
        StatusDivider.Visibility = ordinary;
        ChecksExpander.Visibility = ordinary;
        if (show) DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, UpdateMinimumSize);
    }

    /// <summary>
    /// The S2 fix: the Mac's seven pill words (LinkStatus in
    /// GogglesLinkApp.swift) mapped from the engine's eight states.
    /// The Mac sets .connecting at "Checking whether the goggles are
    /// in adb mode" and keeps it through the mods phase ("Found your
    /// goggles — continuing setup"), flips to .needReplug only for
    /// the wait-for-the-goggles step, and sets .starting when the
    /// stream itself launches — hence EnablingAdb and StartingMods
    /// both read "Connecting", and the engine's Connecting (bridge +
    /// stream start) reads "Starting stream". Dot colors are the
    /// Mac's: good green streaming, gold for every in-progress state,
    /// bad red for the error, faint when idle — the same scheme the
    /// WinForms pill used.
    /// </summary>
    private static string PillWord(EngineState state) => state switch
    {
        EngineState.Disconnected => "Disconnected",
        EngineState.EnablingAdb => "Connecting",
        EngineState.WaitingReplug => "Replug USB",
        EngineState.StartingMods => "Connecting",
        EngineState.Connecting => "Starting stream",
        EngineState.Streaming => "Streaming",
        EngineState.Rebooting => "Rebooting",
        EngineState.Failed => "Needs attention",
        _ => "…",
    };

    private Brush PillBrush(EngineState state) => (Brush)Application.Current.Resources[state switch
    {
        EngineState.Streaming => "StatusGoodBrush",
        EngineState.Failed => "StatusBadBrush",
        EngineState.Disconnected => "TextFaintBrush",
        _ => "BrandGoldBrush",
    }];

    /// <summary>
    /// A5: the ended state in the Mac's presentation — an error
    /// status (the pill reads "Needs attention", the dot the bad
    /// red) carrying the Mac's detail sentence, the dedicated
    /// ended banner (never the update banner), and Connect off.
    /// Runs at the end of RefreshUi and on a Connect attempt, so
    /// the presentation holds in every state the window passes
    /// through.
    /// </summary>
    private void ApplyBetaEnded()
    {
        HeadlineText.Text = "This beta build has ended. Get the current version at getdaylink.com.";
        PillText.Text = "Needs attention";
        PillDot.Fill = (Brush)Application.Current.Resources["StatusBadBrush"];
        _updateUrl = "https://getdaylink.com";
        BetaBanner.IsOpen = true;
        UpdateBannerRowVisibility();
        ConnectButton.IsEnabled = false;
        DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, UpdateMinimumSize);
    }

    /// <summary>
    /// The banner row reserves space only while a banner is open —
    /// the WinForms rule: a banner shows exactly while its
    /// condition holds, and a hidden banner takes no room. The
    /// row's StackPanel counts its spacing for the closed InfoBars
    /// too, so at launch, with all three banners closed, the row
    /// still measured 16 DIP and the minimum-height floor grew by
    /// that much for nothing (field log
    /// DayLink-2026-12-11-154011.log). Collapsing the row itself
    /// whenever nothing is open makes the reservation exactly zero,
    /// whatever the panel does inside; the per-InfoBar margins in
    /// the XAML keep the open-state heights exact as well.
    /// </summary>
    private void UpdateBannerRowVisibility()
    {
        BannerRow.Visibility = WarningBanner.IsOpen || UpdateBanner.IsOpen || BetaBanner.IsOpen
            ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The banner-aware minimum (the WinForms rule: the minimum size
    /// is recomputed when banner visibility changes). Measured, not
    /// estimated — the InfoBars' real height at the current width.
    /// If the window is sitting at the old floor when a banner opens,
    /// it grows to the new floor, as the WinForms form did.
    /// </summary>
    private void UpdateMinimumSize()
    {
        try
        {
            // The setup card's extra over the status card's ordinary
            // height joins the banner row's extra (Round 4): while
            // the setup presentation replaces the card's rows, the
            // floor grows by the difference, so the taller card can
            // never squeeze the console below its own floor either.
            double setupExtra = _inSetup && _statusCardOrdinaryHeight > 0
                ? Math.Max(0, StatusCard.ActualHeight - _statusCardOrdinaryHeight)
                : 0;
            _minHeightDip = BaseMinHeightDip + BannerRow.ActualHeight + setupExtra;
            if (_initialSizeApplied && !_clampingToMinimum)
            {
                double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
                int minHeight = (int)Math.Round(_minHeightDip * scale);
                if (AppWindow.Size.Height < minHeight)
                {
                    _clampingToMinimum = true;
                    try { AppWindow.Resize(new SizeInt32(AppWindow.Size.Width, minHeight)); }
                    finally { _clampingToMinimum = false; }
                }
            }
        }
        catch { /* a stale floor is a smaller window, not a crash */ }
    }

    // The awake hold: while the goggles are the display, the PC must
    // not sleep or blank its own screen mid-stream. Ported from the
    // WinForms UpdateAwakeHold, driven from RefreshUi.
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private void UpdateAwakeHold()
    {
        try
        {
            if (_state == EngineState.Streaming)
                SetThreadExecutionState(EsContinuous | EsSystemRequired | EsDisplayRequired);
            else
                SetThreadExecutionState(EsContinuous);
        }
        catch { /* best-effort: a failed hold changes nothing else */ }
    }

    // ------------------------------------------------------------------
    // Startup checks (the WinForms RefreshSetupAsync port)
    // ------------------------------------------------------------------

    private enum CheckVisual { Pass, Warn, Fail, Neutral }

    private async Task RefreshSetupAsync()
    {
        SetReadyCheck(CheckVisual.Neutral, "Checking this PC…");
        var check = await _engine.CheckSetupAsync();

        // The four startup-check lines go to the session FILE only
        // (the WinForms rule: the console receives engine Log lines
        // and form-originated lines; these are neither).
        _sessionLog.Write("Startup check — this PC:");
        _sessionLog.Write($"  tools: toolya {(check.Toolya ? "found" : "MISSING")}, adb {(check.Adb ? "found" : "MISSING")}, ffmpeg {(check.Ffmpeg ? "found" : "MISSING")}");
        _sessionLog.Write(check.GogglesSerial is { Length: > 0 } s
            ? $"  goggles: serial {s}"
            : "  goggles: not seen over adb (normal until the first Connect sets them up)");
        _sessionLog.Write($"  display: {(_displayHz > 0 ? $"{_displayHz} Hz main display" : "refresh rate not read")}");
        if (check.GogglesSerial is { Length: > 0 }) _sessionLive = true;

        RunOnUi(() => ApplySetupResults(check));
    }

    private void ApplySetupResults(GogglesEngine.SetupCheck check)
    {
        SetCheckRow(CheckToolyaBadge, CheckToolyaGlyph, CheckToolyaValue,
            check.Toolya ? CheckVisual.Pass : CheckVisual.Fail,
            check.Toolya ? "Installed" : "Missing — reinstall DayLink");
        SetCheckRow(CheckAdbBadge, CheckAdbGlyph, CheckAdbValue,
            check.Adb ? CheckVisual.Pass : CheckVisual.Fail,
            check.Adb ? "Installed" : "Missing — reinstall DayLink");
        SetCheckRow(CheckFfmpegBadge, CheckFfmpegGlyph, CheckFfmpegValue,
            check.Ffmpeg ? CheckVisual.Pass : CheckVisual.Fail,
            check.Ffmpeg ? "Installed" : "Missing — reinstall DayLink");
        // The streaming core is built into the app: the WinForms
        // check tests the running exe's own presence on disk, and
        // here the window running at all is the same proof.
        SetCheckRow(CheckCoreBadge, CheckCoreGlyph, CheckCoreValue,
            CheckVisual.Pass, "Built into the app");
        SetDisplayRow();

        if (check.Toolya && check.Adb && check.Ffmpeg)
        {
            SetReadyCheck(CheckVisual.Pass, "Ready — streaming tools installed, streaming core built in");
        }
        else
        {
            var missing = new List<string>();
            if (!check.Toolya) missing.Add("toolya");
            if (!check.Adb) missing.Add("adb");
            if (!check.Ffmpeg) missing.Add("ffmpeg");
            SetReadyCheck(CheckVisual.Warn,
                $"Not ready — streaming tools missing ({string.Join(", ", missing)}). Run the installer again to put it right.");
        }
        RefreshUi();
    }

    private void SetReadyCheck(CheckVisual visual, string text)
    {
        CheckReadyValue.Text = text;
        var white = new SolidColorBrush(Colors.White);
        switch (visual)
        {
            case CheckVisual.Pass:
                CheckReadyBadgeCircle.Background = (Brush)Application.Current.Resources["StatusGoodBrush"];
                CheckReadyBadge.Text = "✓";
                CheckReadyBadge.Foreground = white;
                CheckReadyValue.Foreground = (Brush)Application.Current.Resources["StatusGoodBrush"];
                break;
            case CheckVisual.Warn:
                CheckReadyBadgeCircle.Background = (Brush)Application.Current.Resources["BrandGoldBrush"];
                CheckReadyBadge.Text = "⚠";
                CheckReadyBadge.Foreground = (Brush)Application.Current.Resources["BrandNavyBrush"];
                CheckReadyValue.Foreground = (Brush)Application.Current.Resources["BrandGoldBrush"];
                break;
            default:
                CheckReadyBadgeCircle.Background = (Brush)Application.Current.Resources["TextFaintBrush"];
                CheckReadyBadge.Text = "…";
                CheckReadyBadge.Foreground = white;
                CheckReadyValue.ClearValue(TextBlock.ForegroundProperty);
                break;
        }
    }

    private void SetCheckRow(Border badge, FontIcon glyph, TextBlock value, CheckVisual visual, string valueText)
    {
        value.Text = valueText;
        var brush = (Brush)Application.Current.Resources[visual switch
        {
            CheckVisual.Pass => "StatusGoodBrush",
            CheckVisual.Fail => "StatusBadBrush",
            CheckVisual.Warn => "BrandGoldBrush",
            _ => "TextFaintBrush",
        }];
        badge.Background = brush;
        glyph.Glyph = visual switch
        {
            CheckVisual.Pass => "\uE73E",
            CheckVisual.Fail => "\uE711",
            CheckVisual.Warn => "\uE7BA",
            _ => "\uE73E",
        };
        glyph.Foreground = visual == CheckVisual.Warn
            ? (Brush)Application.Current.Resources["BrandNavyBrush"]
            : new SolidColorBrush(Colors.White);
        value.Foreground = brush;
    }

    private void SetDisplayRow()
    {
        if (_displayHz > 0)
            SetCheckRow(CheckDisplayBadge, CheckDisplayGlyph, CheckDisplayValue, CheckVisual.Pass, $"{_displayHz} Hz");
        else
            SetCheckRow(CheckDisplayBadge, CheckDisplayGlyph, CheckDisplayValue, CheckVisual.Warn, "Not read");
    }

    private void OnRecheckClicked(object sender, RoutedEventArgs e) => _ = RefreshSetupAsync();

    // ------------------------------------------------------------------
    // Connect / Stop / source tiles / frame rate
    // ------------------------------------------------------------------

    private async void OnConnectClicked(object sender, RoutedEventArgs e)
    {
        if (BetaExpired)
        {
            ApplyBetaEnded();
            FormLog("Connect blocked: this beta build ended on January 1, 2027.");
            return;
        }
        _toolyaUsbFailureSeen = false;
#if DAYLINK_DJI
        // The alternate build's detection order (DESIGN.md
        // section 2): the Virtual Flight probe first — it claims
        // the device only when the identity answer names a
        // Goggles 2 or Integra — and the Goggles 3 flow for
        // everything else, exactly as the mainline build runs it.
        if (await TryStartVfAsync()) return;
#endif
        await _engine.ConnectAsync(_appMode, SelectedAppName(), SelectedFps());
    }

    private async void OnStopClicked(object sender, RoutedEventArgs e)
    {
#if DAYLINK_DJI
        if (_vfActive && _vf is not null) { await _vf.StopAsync(); return; }
#endif
        await _engine.StopAsync();
    }

    /// <summary>
    /// The one-time goggles-connection setup offer, reached only
    /// from a driver-shaped Connect failure (see the class comment
    /// and the log watch in WireEngine). Two read-only checks keep
    /// the offer honest: the goggles must be plugged into THIS
    /// computer (otherwise the failure is a cable or power problem
    /// and the engine's own words stand), and their pre-setup
    /// interface must not already be served by WinUSB (otherwise
    /// the failure has another cause and the setup could not fix
    /// it). The flow is the research's Evols pattern in-app:
    /// detect, explain in plain words, one consented elevation,
    /// then Connect again. If the setup run fails, the manual way —
    /// the Zadig steps — is written to the console.
    /// </summary>
    private async Task MaybeOfferDriverSetupAsync()
    {
        if (_driverOfferOpen) return;
        try
        {
            if (!DriverSetupHelper.DriverPayloadPresent)
            {
                // A packaging bug, not a user problem: the offer
                // would be a dead button, so the session log gets
                // the warning and the user keeps the engine's words.
                _sessionLog.Write("WARNING: this install is missing the engine\\driver package (DayLinkGoggles.inf, DayLinkGoggles.cat, DayLinkDriverCert.cer), so the goggles-connection setup cannot be offered.");
                return;
            }
            if (!GogglesUsb.IsGogglesPresent()) return;
            if (GogglesUsb.IsWinUsbBound()) return;

            _driverOfferOpen = true;
            var offer = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                Title = "Before you connect",
                PrimaryButtonText = "Set it up",
                CloseButtonText = "Not now",
                DefaultButton = ContentDialogButton.Primary,
                Content = new TextBlock
                {
                    Text = DriverSetupCopy.BeforeSetup,
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            if (await offer.ShowAsync() != ContentDialogResult.Primary) return;

            // Beat 2 lands in the console BEFORE the elevated run
            // starts, so it is the last thing read before the
            // Windows prompt appears (the prompt covers the
            // screen while it is up).
            FormLog(DriverSetupCopy.DuringPrompt);
            var (outcome, resultLines) = await DriverSetupHelper.RunAsync();
            if (resultLines.Count > 0)
            {
                FormLog("Goggles connection setup — the elevated run's report:");
                foreach (var line in resultLines) FormLog(line);
            }

            switch (outcome)
            {
                case DriverSetupOutcome.AlreadyBound:
                case DriverSetupOutcome.Installed:
                    var done = new ContentDialog
                    {
                        XamlRoot = RootGrid.XamlRoot,
                        Title = "One-time setup",
                        PrimaryButtonText = "Connect now",
                        CloseButtonText = "Later",
                        DefaultButton = ContentDialogButton.Primary,
                        Content = new TextBlock
                        {
                            Text = DriverSetupCopy.AfterSuccess,
                            TextWrapping = TextWrapping.Wrap,
                        },
                    };
                    if (await done.ShowAsync() == ContentDialogResult.Primary)
                    {
                        _toolyaUsbFailureSeen = false;
                        await _engine.ConnectAsync(_appMode, SelectedAppName(), SelectedFps());
                    }
                    break;
                case DriverSetupOutcome.Declined:
                    FormLog(DriverSetupCopy.Declined);
                    break;
                default: // Failed, Missing
                    foreach (var line in DriverSetupCopy.ManualFallback) FormLog(line);
                    break;
            }
        }
        catch (Exception ex)
        {
            FormLog($"WARNING: the goggles connection setup could not run ({ex.Message}).");
        }
        finally { _driverOfferOpen = false; }
    }

#if DAYLINK_DJI
    // ------------------------------------------------------------------
    // Virtual Flight Connect (alternate build only): the probe, the
    // session wiring, and the driver offer for this path
    // ------------------------------------------------------------------

    /// <summary>
    /// The alternate build's Connect-time detection (DESIGN.md
    /// section 2): probe for a Goggles 2 / Integra first. Returns
    /// true when the attempt was handled here — a VF session
    /// started, or the driver offer ran — and false when nothing
    /// was claimed, in which case the caller runs the Goggles 3
    /// flow unchanged. The probe claims a device ONLY when its
    /// identity answer names ZV900 or ZV901, so a Goggles 3 (which
    /// answers the same identity request with its own model
    /// string) is released untouched and the Goggles 3 flow takes
    /// it, exactly as designed.
    /// </summary>
    private async Task<bool> TryStartVfAsync()
    {
        var probe = await Task.Run(() => Vf.WinUsbVfTransport.Probe());
        switch (probe.Outcome)
        {
            case Vf.WinUsbVfTransport.VfProbeOutcome.Found:
                return StartVfSession(probe);
            case Vf.WinUsbVfTransport.VfProbeOutcome.CouldNotOpen:
                _sessionLog.Write($"Virtual Flight check: {probe.Detail}");
                // The shape of a missing WinUSB binding on this
                // path: a family device is plugged in, no interface
                // path opens, and MI_04 is not WinUSB-bound. The
                // one-time setup installs exactly that binding —
                // the same offer the Goggles 3 path makes, for the
                // same reason.
                if (GogglesUsb.IsGogglesPresent() && !GogglesUsb.IsWinUsbBound()
                    && DriverSetupHelper.DriverPayloadPresent)
                {
                    await OfferDriverSetupForVfAsync();
                    return true;
                }
                return false;
            default: // NotFound
                if (probe.SawFamilyDevice)
                    _sessionLog.Write($"Virtual Flight check: {probe.Detail}");
                return false;
        }
    }

    /// <summary>
    /// Wire a claimed device into a session and start it. The
    /// session's log lines follow the engine Log handler's
    /// invariant (file first, then the console row); its state
    /// changes ride the same OnEngineState path as the engine's,
    /// so RefreshUi, the pill, the setup card and the stream_start
    /// ping all behave identically for both paths.
    /// </summary>
    private bool StartVfSession(Vf.WinUsbVfTransport.VfProbeResult probe)
    {
        var session = new Vf.VfSession();
        session.Log += line =>
        {
            var stamp = DateTime.Now;
            _sessionLog.Write(line);
            RunOnUi(() => AddLogRow(stamp, line));
        };
        session.StateChanged += () => RunOnUi(OnVfState);
        _vf = session;
        _vfActive = true;
        FormLog($"Virtual Flight: {probe.Identity} — connecting on the Goggles 2 / Integra path.");
        if (!session.Start(probe.Model, probe.Identity, _appMode, SelectedAppName(), SelectedFps()))
        {
            // Claimed by the probe, gone by the open: fall back to
            // the Goggles 3 flow, whose own words cover absence.
            _vfActive = false;
            _vf = null;
            return false;
        }
        return true;
    }

    /// <summary>
    /// A VF state change, mapped onto the engine's state words for
    /// the shared OnEngineState path: the handshake and the
    /// Virtual-Flight-not-open wait both present as Connecting
    /// (the headline carries the difference, in the VF session's
    /// own Detail). _vfActive clears only after the Disconnected
    /// refresh has run, so the final state presents the VF
    /// session's resting words, not the engine's.
    /// </summary>
    private void OnVfState()
    {
        var session = _vf;
        if (session is null) return;
        var mapped = session.State switch
        {
            Vf.VfSessionState.Connecting or Vf.VfSessionState.WaitingForVf => EngineState.Connecting,
            Vf.VfSessionState.Streaming => EngineState.Streaming,
            Vf.VfSessionState.Failed => EngineState.Failed,
            _ => EngineState.Disconnected,
        };
        OnEngineState(mapped);
        if (mapped == EngineState.Disconnected) _vfActive = false;
    }

    /// <summary>
    /// The one-time goggles-connection setup offer for the Virtual
    /// Flight path — MaybeOfferDriverSetupAsync's flow with the
    /// same approved copy (it never names a path; the setup is the
    /// same binding), except the reconnect retries the VF probe
    /// instead of the Goggles 3 Connect. Reached only from
    /// TryStartVfAsync's CouldNotOpen case, whose read-only gates
    /// (device present, MI_04 not already WinUSB-bound, driver
    /// package in this install) have already passed.
    /// </summary>
    private async Task OfferDriverSetupForVfAsync()
    {
        if (_driverOfferOpen) return;
        try
        {
            _driverOfferOpen = true;
            var offer = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                Title = "Before you connect",
                PrimaryButtonText = "Set it up",
                CloseButtonText = "Not now",
                DefaultButton = ContentDialogButton.Primary,
                Content = new TextBlock
                {
                    Text = DriverSetupCopy.BeforeSetup,
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            if (await offer.ShowAsync() != ContentDialogResult.Primary) return;

            FormLog(DriverSetupCopy.DuringPrompt);
            var (outcome, resultLines) = await DriverSetupHelper.RunAsync();
            if (resultLines.Count > 0)
            {
                FormLog("Goggles connection setup — the elevated run's report:");
                foreach (var line in resultLines) FormLog(line);
            }

            switch (outcome)
            {
                case DriverSetupOutcome.AlreadyBound:
                case DriverSetupOutcome.Installed:
                    var done = new ContentDialog
                    {
                        XamlRoot = RootGrid.XamlRoot,
                        Title = "One-time setup",
                        PrimaryButtonText = "Connect now",
                        CloseButtonText = "Later",
                        DefaultButton = ContentDialogButton.Primary,
                        Content = new TextBlock
                        {
                            Text = DriverSetupCopy.AfterSuccess,
                            TextWrapping = TextWrapping.Wrap,
                        },
                    };
                    if (await done.ShowAsync() == ContentDialogResult.Primary)
                    {
                        // The retry re-probes from scratch: after
                        // a driver install the device must
                        // re-enumerate under the new binding (the
                        // Dec 12, 2026 driver proof — a replug is
                        // the cure when it has not yet).
                        var probe = await Task.Run(() => Vf.WinUsbVfTransport.Probe());
                        if (probe.Outcome == Vf.WinUsbVfTransport.VfProbeOutcome.Found)
                            StartVfSession(probe);
                        else
                            FormLog("The goggles still aren't answering. Unplug the cable, plug it back in, then tap Connect.");
                    }
                    break;
                case DriverSetupOutcome.Declined:
                    FormLog(DriverSetupCopy.Declined);
                    break;
                default: // Failed, Missing
                    foreach (var line in DriverSetupCopy.ManualFallback) FormLog(line);
                    break;
            }
        }
        catch (Exception ex)
        {
            FormLog($"WARNING: the goggles connection setup could not run ({ex.Message}).");
        }
        finally { _driverOfferOpen = false; }
    }
#endif

    private string SelectedAppName() => _appMode ? _appName : "";

    private int SelectedFps() => Fps120Radio.IsChecked == true ? 120 : Fps100Radio.IsChecked == true ? 100 : 60;

    private void OnFullScreenTileChecked(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        SetAppMode(false);
        RequestLiveSourceSwitch();
    }

    private void OnAppTileChecked(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        SetAppMode(true);
        OpenAppPicker();
    }

    /// <summary>
    /// The re-tap path: a RadioButton that is already checked does
    /// not fire Checked again, so a user whose App Window tile is
    /// already selected (the state Brock hit on Dec 12, 2026 —
    /// App Window selected, no pick, Connect disabled, and no way
    /// to reach a chooser) gets the chooser from the tile's Click,
    /// which fires on every activation. The picker's own open
    /// guard makes the Checked-then-Click pair on a first tap
    /// open it exactly once.
    /// </summary>
    private void OnAppTileClicked(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        if (AppTileRadio.IsChecked == true) OpenAppPicker();
    }

    /// <summary>
    /// The WinForms SetAppMode: entering App Window mode runs the
    /// running-app scan (which is also where a saved pick whose
    /// app has quit is cleared — see RefreshDetectedApps), and the
    /// tile handlers open the chooser so a pick can always be made
    /// or changed. Until a pick is committed there is no pick, the
    /// sim hint asks for a window, and RefreshUi's enable rule
    /// keeps Connect disabled — the app-mode session simply cannot
    /// start pickless, exactly as in the WinForms app when its
    /// picker is cancelled with no prior pick. A pick saved from
    /// an earlier session is restored by LoadSettings while its
    /// window is open; the tile still opens the chooser, with that
    /// pick pre-selected.
    /// </summary>
    private void SetAppMode(bool appMode)
    {
        if (appMode == _appMode) { UpdateAppTileSubtitle(); return; }
        _appMode = appMode;
        UpdateAppTileSubtitle();
        if (appMode) RefreshDetectedApps();
        SaveSettings();
        UpdateSimHint();
        RefreshUi();
    }

    private void UpdateAppTileSubtitle()
        => AppTileSubtitle.Text = _appName.Length > 0 ? _appName : "Choose window";

    private void UpdateSimHint()
    {
        string hint = "";
        if (_appMode && _appName.Length == 0)
            hint = "Choose a window to send, then tap Connect.";
        else if (_appMode && _appName.Length > 0 && _detectedApps.Count > 0
                 && !_detectedApps.Any(a => a.Title == _appName))
            hint = $"{_appName} isn't running right now — open it before you connect, or pick it from the running apps list.";
        SimHintText.Text = hint;
        SimHintText.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFpsChecked(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _loadingSettings) return;
        SaveSettings();
        RefreshUi();
    }

    /// <summary>
    /// P8: the Mac's frameRateWarning, verbatim (GogglesLinkApp.swift):
    /// the 120 fps experiment note, else the display-ceiling note
    /// when the pick outruns the main display, else nothing.
    /// </summary>
    private string? FrameRateWarning()
    {
        int fps = SelectedFps();
        if (fps == 120)
            return "120 fps is beyond the goggles' 100 Hz panel, so frames will drop. It stays here as an experiment.";
        if (_displayHz > 0 && fps > _displayHz)
            return $"Your main display runs at {_displayHz} Hz, so above {_displayHz} fps most frames are repeats of the same picture. The stream cannot get smoother than the display feeding it.";
        return null;
    }

    // ------------------------------------------------------------------
    // The running-app scan (the WinForms RefreshDetectedApps port),
    // and the app chooser it feeds (Round 3).
    // ------------------------------------------------------------------

    private sealed record AppWindowInfo(string Title, string ProcessName);

    // The known sims (the Mac's list, the WinForms KnownSims):
    // matched against the running-app scan — the process name
    // equal to a sim name, or the window title starting with it —
    // and offered in the chooser as one-tap picks (the Mac's
    // detected-sim chips, which the WinUI chooser did not have).
    private static readonly string[] KnownSims =
        { "Uncrashed", "Liftoff", "Velocidrone", "DRL Simulator", "FPV.SkyDive", "TRYP FPV", "FPV Kamikaze Drone" };

    /// <summary>
    /// The scan, with the Mac's pick validation funneled through
    /// it (refreshDetectedApps in GogglesLinkApp.swift): every
    /// scan — entering App Window mode, the chooser opening, its
    /// one-second refresh — checks the remembered pick. If the
    /// picked app is not running, the pick is cleared, out loud
    /// with the Mac's line, and the tile falls back to its
    /// invitation; if it is running, the pick stands. (Round 2
    /// cleared silently; the Mac says it, and the session log is
    /// where a vanished pick gets explained.)
    /// </summary>
    private void RefreshDetectedApps()
    {
        _detectedApps = GetOpenWindows();
        if (_appName.Length > 0 && !_detectedApps.Any(a => a.Title == _appName))
        {
            FormLog($"Saved app pick cleared — {_appName} is not running.");
            _appName = "";
            SaveSettings();
        }
        UpdateAppTileSubtitle();
        UpdateSimHint();
    }

    private static List<AppWindowInfo> GetOpenWindows()
    {
        var apps = new List<AppWindowInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.MainWindowHandle == IntPtr.Zero) continue;
                string title = p.MainWindowTitle?.Trim() ?? "";
                if (title.Length == 0 || !seen.Add(title)) continue;
                apps.Add(new AppWindowInfo(title, p.ProcessName));
            }
            catch { /* a process exiting mid-scan is not an error */ }
        }
        apps.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
        return apps;
    }

    private static bool IsWindowOpen(string title) => GetOpenWindows().Any(a => a.Title == title);

    // ------------------------------------------------------------------
    // The app chooser (Round 3): the Mac picker sheet's rules as a
    // ContentDialog. Select-then-OK, as the Mac settled it on
    // Dec 8, 2026: tapping the App Window tile asks which app; a
    // row tap only SELECTS a pending pick; OK commits it; Cancel
    // discards; Return = OK and Escape = Cancel (the dialog's own
    // keyboard handling — the primary button is its default, the
    // close button takes Escape); a double-click selects and
    // commits in one gesture. The dialog opens with the current
    // pick pre-selected, so OK without a tap is a no-op. While it
    // is open a one-second refresh keeps the list truthful: apps
    // that quit are removed, never greyed, and a pending selection
    // that disappears falls back to the committed pick, or to
    // nothing (OK disabled). The dialog cannot be dismissed by
    // tapping outside it (ContentDialog has no light-dismiss), so
    // an outside tap never commits or changes the pick. The engine
    // takes the picked app's largest window, so the choices are
    // apps — here, the window titles the scan reports, which is
    // what the Windows capture path consumes.
    //
    // Above the list sit the detected-sim chips (the Mac's one-tap
    // picks): the running apps a known sim claims, each a single
    // tap that commits and closes — the WinForms row's behavior,
    // carried into the chooser the WinUI had shipped without it.
    // ------------------------------------------------------------------

    private async void OpenAppPicker()
    {
        try { await ShowAppPickerAsync(); }
        catch (Exception ex)
        {
            // A chooser that fails to open must never take the
            // window down with it; App Window mode stands, pickless,
            // with the hint showing.
            FormLog($"WARNING: the app chooser could not open ({ex.Message}).");
        }
    }

    private async Task ShowAppPickerAsync()
    {
        if (_pickerOpen) return;
        _pickerOpen = true;
        DispatcherQueueTimer? timer = null;
        try
        {
            // The stale-pick caption is captured BEFORE the scan:
            // the scan clears a pick whose app has quit (and logs
            // the clearing), so after it there is nothing left to
            // caption. The Mac sheet carries the same line.
            string stalePick = _appName;
            RefreshDetectedApps();
            bool staleCleared = stalePick.Length > 0 && _appName.Length == 0;

            // The pending pick: the committed pick when it is
            // running (it survived the scan), else nothing.
            string? pending = _appName.Length > 0 ? _appName : null;

            var list = new ListView
            {
                SelectionMode = ListViewSelectionMode.Single,
                IsItemClickEnabled = false,
                MinWidth = 380,
                MaxHeight = 260,
            };
            var emptyText = new TextBlock
            {
                Text = "No app windows found. Open your sim or game, then try again.",
                TextWrapping = TextWrapping.Wrap,
                MinWidth = 380,
            };
            // The detected-sim chips (the Mac's one-tap picks):
            // a "Detected sims:" caption and a row of chips above
            // the list, rebuilt by BuildChips on every refresh and
            // collapsed entirely when no known sim is running.
            var simsLabel = new TextBlock
            {
                Text = "Detected sims:",
                Foreground = (Brush)Application.Current.Resources["TextFaintBrush"],
            };
            var simsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var simsScroller = new ScrollViewer
            {
                Content = simsPanel,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Enabled,
                VerticalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            var panel = new StackPanel { Spacing = 12 };
            if (staleCleared)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = $"Your saved pick, {stalePick}, is not running right now.",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (Brush)Application.Current.Resources["TextFaintBrush"],
                });
            }
            panel.Children.Add(simsLabel);
            panel.Children.Add(simsScroller);
            panel.Children.Add(list);
            panel.Children.Add(emptyText);

            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                Title = "Which app should DayLink send?",
                PrimaryButtonText = "OK",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                Content = panel,
            };

            void BuildRows()
            {
                list.Items.Clear();
                foreach (var app in _detectedApps)
                {
                    var name = new TextBlock { Text = app.Title, VerticalAlignment = VerticalAlignment.Center };
                    var current = new TextBlock
                    {
                        Text = "Current",
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = (Brush)Application.Current.Resources["TextFaintBrush"],
                    };
                    var grid = new Grid();
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(name, 0);
                    Grid.SetColumn(current, 1);
                    grid.Children.Add(name);
                    grid.Children.Add(current);
                    list.Items.Add(new ListViewItem { Content = grid, Tag = app.Title });
                }
            }

            // The chips mirror the WinForms row: the detected
            // apps a known sim claims (process name equal, or
            // title starting with the sim's name), each chip
            // labeled with the process name. A chip tap is a
            // committed pick in one tap — it commits the sim's
            // real window title through CommitAppPick (the same
            // updates a sheet commit makes, live switch included)
            // and closes the chooser.
            void BuildChips()
            {
                simsPanel.Children.Clear();
                var sims = _detectedApps.Where(a => KnownSims.Any(s =>
                    string.Equals(a.ProcessName, s, StringComparison.OrdinalIgnoreCase)
                    || a.Title.StartsWith(s, StringComparison.OrdinalIgnoreCase))).ToList();
                foreach (var sim in sims)
                {
                    var chip = new Button { Content = sim.ProcessName };
                    string title = sim.Title;
                    chip.Click += (_, _) =>
                    {
                        CommitAppPick(title);
                        dialog.Hide();
                    };
                    simsPanel.Children.Add(chip);
                }
                var vis = sims.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                simsLabel.Visibility = vis;
                simsScroller.Visibility = vis;
            }

            // The Mac's row treatment, in the dialog's own theme:
            // the pending selection is the list's selected row (the
            // Fluent selected treatment), and the committed pick,
            // when it is not the pending selection, carries only a
            // plain "Current" label.
            void UpdateCurrentLabels()
            {
                foreach (var obj in list.Items)
                {
                    if (obj is not ListViewItem item || item.Content is not Grid grid) continue;
                    string title = item.Tag as string ?? "";
                    bool showCurrent = title.Length > 0
                        && string.Equals(title, _appName, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(title, pending, StringComparison.OrdinalIgnoreCase);
                    if (grid.Children[1] is TextBlock label)
                        label.Visibility = showCurrent ? Visibility.Visible : Visibility.Collapsed;
                }
            }

            void SelectPending()
            {
                ListViewItem? match = null;
                foreach (var obj in list.Items)
                {
                    if (obj is ListViewItem item && string.Equals(item.Tag as string, pending, StringComparison.OrdinalIgnoreCase))
                    {
                        match = item;
                        break;
                    }
                }
                list.SelectedItem = match;
                dialog.IsPrimaryButtonEnabled = pending is not null;
                UpdateCurrentLabels();
            }

            void RefreshPicker()
            {
                // The funnel: rescan, with the pick validation (a
                // committed pick whose app quit is cleared, logged).
                RefreshDetectedApps();
                var titles = _detectedApps.Select(a => a.Title).ToList();
                var shown = list.Items.Cast<ListViewItem>().Select(i => i.Tag as string ?? "").ToList();
                if (!titles.SequenceEqual(shown, StringComparer.OrdinalIgnoreCase))
                {
                    BuildRows();
                    BuildChips();
                    // A pending selection that disappeared falls
                    // back to the committed pick, or to nothing.
                    if (pending is not null && !titles.Contains(pending, StringComparer.OrdinalIgnoreCase))
                        pending = _appName.Length > 0 && titles.Contains(_appName, StringComparer.OrdinalIgnoreCase)
                            ? _appName : null;
                    SelectPending();
                }
                else
                {
                    UpdateCurrentLabels();
                }
                bool hasApps = _detectedApps.Count > 0;
                list.Visibility = hasApps ? Visibility.Visible : Visibility.Collapsed;
                emptyText.Visibility = hasApps ? Visibility.Collapsed : Visibility.Visible;
            }

            list.SelectionChanged += (_, _) =>
            {
                pending = (list.SelectedItem as ListViewItem)?.Tag as string;
                dialog.IsPrimaryButtonEnabled = pending is not null;
                UpdateCurrentLabels();
            };
            list.DoubleTapped += (_, _) =>
            {
                // Double-click selects and confirms in one gesture.
                if ((list.SelectedItem as ListViewItem)?.Tag is string title)
                {
                    pending = title;
                    CommitAppPick(title);
                    dialog.Hide();
                }
            };
            dialog.Opened += (_, _) => list.Focus(FocusState.Programmatic);

            BuildRows();
            BuildChips();
            SelectPending();
            bool hasApps = _detectedApps.Count > 0;
            list.Visibility = hasApps ? Visibility.Visible : Visibility.Collapsed;
            emptyText.Visibility = hasApps ? Visibility.Collapsed : Visibility.Visible;

            timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(1);
            timer.IsRepeating = true;
            timer.Tick += (_, _) => RefreshPicker();
            timer.Start();

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary && pending is not null)
                CommitAppPick(pending);
        }
        finally
        {
            timer?.Stop();
            _pickerOpen = false;
        }
    }

    /// <summary>
    /// A committed pick (the Mac's applySourcePick, the app-mode
    /// half): the pick is saved, the tile names it, and RefreshUi
    /// re-derives Connect's enable state from it. While a session
    /// is live the commit also goes to the engine's switch — the
    /// pick is what a live session was missing until Round 4: it
    /// saved and repainted, and nothing anywhere applied it.
    /// </summary>
    private void CommitAppPick(string title)
    {
        _appName = title;
        SaveSettings();
        UpdateAppTileSubtitle();
        UpdateSimHint();
        RefreshUi();
        RequestLiveSourceSwitch();
    }

    /// <summary>
    /// The live half of every committed source pick (the Mac's
    /// applySourcePick funnel): the Full Screen tile commits on the
    /// tap itself; an app pick commits in CommitAppPick. While the
    /// engine is Connecting or Streaming the selection goes to
    /// SwitchSourceAsync, which compares it against the session's
    /// own source — a match is a logged no-op, a difference
    /// restarts only the stream. In every other state there is no
    /// session to switch, and the pick is the ordinary selection
    /// the next Connect reads.
    /// </summary>
    private void RequestLiveSourceSwitch()
    {
        if (_state is not (EngineState.Connecting or EngineState.Streaming)) return;
#if DAYLINK_DJI
        // A live VF session switches the same way (only the
        // capture restarts; the goggles stay connected) — the VF
        // session's own SwitchSource.
        if (_vfActive && _vf is not null)
        {
            _vf.SwitchSource(_appMode, _appMode ? _appName : "");
            return;
        }
#endif
        _ = _engine.SwitchSourceAsync(_appMode, _appMode ? _appName : "");
    }

    // ------------------------------------------------------------------
    // Console (the WinForms console port: FormLog, rows, Clear, Copy)
    // ------------------------------------------------------------------

    /// <summary>
    /// A window-originated log line: file first, then the console row
    /// (the same invariant the engine Log handler keeps). Called only
    /// from the UI thread.
    /// </summary>
    private void FormLog(string line)
    {
        _sessionLog.Write(line);
        AddLogRow(DateTime.Now, line);
    }

    private void AddLogRow(DateTime stamp, string line)
    {
        string stampText = stamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        _consoleRows.Add((stampText, line));

        var timeBrush = (Brush)Application.Current.Resources["ConsoleTimeBrush"];
        var bodyBrush = (Brush)Application.Current.Resources["ConsoleTextBrush"];
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        text.Inlines.Add(new Run { Text = stampText + "  ", Foreground = timeBrush });
        string tag = line.StartsWith("WARNING:", StringComparison.Ordinal) ? "WARNING:"
            : line.StartsWith("ERROR:", StringComparison.Ordinal) ? "ERROR:" : "";
        bool isError = tag == "ERROR:";
        if (tag.Length > 0)
        {
            text.Inlines.Add(new Run
            {
                Text = tag,
                Foreground = (Brush)Application.Current.Resources[isError ? "StatusBadBrush" : "BrandGoldBrush"],
            });
            text.Inlines.Add(new Run { Text = line.Substring(tag.Length), Foreground = bodyBrush });
        }
        else
        {
            text.Inlines.Add(new Run { Text = line, Foreground = bodyBrush });
        }

        UIElement content = text;
        if (isError)
        {
            // The WinForms ERROR tick: a 2 px bad-red bar at the row's
            // left edge. A Border in a two-column grid — layout, not
            // a drawn surface.
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var tick = new Border
            {
                Background = (Brush)Application.Current.Resources["StatusBadBrush"],
                Margin = new Thickness(0, 0, 6, 0),
            };
            Grid.SetColumn(tick, 0);
            Grid.SetColumn(text, 1);
            grid.Children.Add(tick);
            grid.Children.Add(text);
            content = grid;
        }

        ConsoleList.Items.Add(new ListViewItem { Content = content });
        while (ConsoleList.Items.Count > 400)
        {
            ConsoleList.Items.RemoveAt(0);
            _consoleRows.RemoveAt(0);
        }
        ConsoleCountText.Text = $"{ConsoleList.Items.Count} LINES";
        if (ConsoleList.Items.Count > 0)
            ConsoleList.ScrollIntoView(ConsoleList.Items[^1]);
    }

    private void OnClearConsoleClicked(object sender, RoutedEventArgs e)
    {
        ConsoleList.Items.Clear();
        _consoleRows.Clear();
        ConsoleCountText.Text = "0 LINES";
        FormLog("Console cleared — the session log file still holds the full session.");
    }

    private string ConsoleText()
    {
        var sb = new StringBuilder();
        foreach (var (stamp, line) in _consoleRows) sb.AppendLine($"{stamp} {line}");
        return sb.ToString();
    }

    private void OnCopyConsoleClicked(object sender, RoutedEventArgs e) => CopyTextToClipboard(ConsoleText());

    private void OnCopyDiagnosticsClicked(object sender, RoutedEventArgs e) => CopyTextToClipboard(DiagnosticsText());

    private void CopyTextToClipboard(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch (Exception ex)
        {
            FormLog($"WARNING: copy to clipboard failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>
    /// Copy diagnostics, ported line for line — including the
    /// "Session log: &lt;path&gt;" line, which stays by standing
    /// decision (divergence 61 removed the path from the console's
    /// ambient lines, never from diagnostics). L7: the composed
    /// text goes through the engine's redaction before it reaches
    /// the clipboard — the home path becomes "~" and the serial
    /// shows as "goggles-…XY" — and the session ID line (L6) ties
    /// the paste to its session log. The log file on disk keeps
    /// the full detail.
    /// </summary>
    private string DiagnosticsText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"DayLink for Windows {VersionText()} {Edition}");
        // Firmware and Serial are both string? on the engine (null
        // until the Connect handshake / the first detection), and
        // Copy diagnostics is reachable before either exists — the
        // same defect as the RefreshUi crash, on a quieter path.
        string firmware = _engine.Firmware ?? "";
        string gogglesSerial = _engine.Serial ?? "";
        sb.AppendLine(firmware.Length > 0 || gogglesSerial.Length > 0
            ? $"Goggles firmware: {(firmware.Length > 0 ? firmware : "not read yet")} · Serial: {(gogglesSerial.Length > 0 ? gogglesSerial : "not read yet")}"
            : "Goggles: not connected yet in this session");
        sb.AppendLine($"Settings: source {(_appMode ? $"App Window ({(_appName.Length > 0 ? _appName : "no window picked")})" : "Full Screen")}, {SelectedFps()} fps, {_engine.BitrateMbit} Mbit/s, display {_displayHz} Hz");
        sb.AppendLine(_lastStatsLine ?? "Stats: no stream yet in this session");
        sb.AppendLine(_updateMessage ?? "Update check: no newer version found in this session");
        sb.AppendLine($"Session: {_sessionLog.SessionId}");
        sb.AppendLine($"Session log: {_sessionLog.FilePath}");
        return SessionLog.RedactForExport(sb.ToString(), gogglesSerial.Length > 0 ? gogglesSerial : null);
    }

    private void OnOpenLogFolderClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", _sessionLog.FolderPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            FormLog($"WARNING: could not open the log folder ({ex.Message}). It is at {_sessionLog.FolderPath}");
        }
    }

    // ------------------------------------------------------------------
    // Settings, analytics, display rate, update check (MainForm ports)
    // ------------------------------------------------------------------

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DayLink", "settings.txt");

    private void LoadSettings()
    {
        _loadingSettings = true;
        try
        {
            if (!File.Exists(SettingsPath)) return;
            int? fpsIdx = null;
            string appName = "";
            foreach (var line in File.ReadAllLines(SettingsPath))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                if (key == "fps" && int.TryParse(value, out int fi)) fpsIdx = fi;
                else if (key == "appName") appName = value;
            }
            if (fpsIdx is 0 or 1 or 2)
            {
                if (fpsIdx == 0) Fps60Radio.IsChecked = true;
                else if (fpsIdx == 1) Fps100Radio.IsChecked = true;
                else Fps120Radio.IsChecked = true;
            }
            // A saved pick is a candidate only: it counts when its
            // window is open right now (the WinForms rule). It is
            // restored as the pick — the tile's subtitle names it,
            // and App Window mode can use it — but not as the mode.
            if (appName.Length > 0 && IsWindowOpen(appName)) _appName = appName;
            // P5, retired by Brock's word (Dec 12, 2026): the Mac
            // starts on Full Screen at every launch, and the WinUI
            // app now does the same — the saved appMode is no
            // longer read back, so the markup's Full Screen default
            // stands whatever the last session used. (SaveSettings
            // still writes appMode: settings.txt is shared with the
            // WinForms app, which still reads it.)
        }
        catch { /* a damaged settings file must never block startup */ }
        finally
        {
            _loadingSettings = false;
            UpdateAppTileSubtitle();
        }
    }

    private void SaveSettings()
    {
        if (_loadingSettings) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            int fpsIdx = Fps120Radio.IsChecked == true ? 2 : Fps100Radio.IsChecked == true ? 1 : 0;
            // appMode is still written (the file is shared with the
            // WinForms app, which restores it); the WinUI app no
            // longer reads it back — Full Screen at every launch
            // (P5 retired, Dec 12, 2026).
            var lines = new List<string> { $"fps={fpsIdx}", $"appMode={(_appMode ? 1 : 0)}" };
            if (_appName.Length > 0) lines.Add($"appName={_appName}");
            if (_analyticsId.Length > 0) lines.Add($"analyticsId={_analyticsId}");
            File.WriteAllLines(SettingsPath, lines);
        }
        catch { /* settings are a convenience, never a blocker */ }
    }

    private void EnsureAnalyticsId()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                foreach (var line in File.ReadAllLines(SettingsPath))
                {
                    if (line.StartsWith("analyticsId=", StringComparison.Ordinal))
                    {
                        _analyticsId = line.Substring("analyticsId=".Length).Trim();
                        if (_analyticsId.Length > 0) return;
                    }
                }
            }
        }
        catch { /* fall through and mint one */ }
        _analyticsId = Guid.NewGuid().ToString("N");
        SaveSettings();
    }

    /// <summary>
    /// One anonymous analytics ping (app_launch, stream_start),
    /// ported from the WinForms GaEvent: GA4 Measurement Protocol,
    /// the per-install random ID (no tester identity — Brock,
    /// Dec 9, 2026), fire-and-forget, every failure swallowed. Inert
    /// while the API secret is the empty committed stub; release
    /// builds fill GaSecret from the private file, never committed.
    /// </summary>
    private void GaEvent(string name)
    {
        try
        {
            string secret = GaSecret.Value;
            if (secret.Length == 0 || _analyticsId.Length == 0) return;
            string body = "{\"client_id\":\"" + _analyticsId + "\",\"events\":[{\"name\":\"" + name +
                "\",\"params\":{\"platform\":\"windows\",\"version\":\"" + VersionText() +
                "\",\"edition\":\"" + Edition + "\",\"session_id\":\"" + _sessionId +
                "\",\"engagement_time_msec\":1}}]}";
            _ = Task.Run(async () =>
            {
                try
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                    using var content = new StringContent(body, Encoding.UTF8, "application/json");
                    await http.PostAsync(
                        $"https://www.google-analytics.com/mp/collect?measurement_id=G-WCRHWPP6Y3&api_secret={secret}",
                        content);
                }
                catch { /* analytics never surfaces */ }
            });
        }
        catch { /* analytics never surfaces */ }
    }

    private static string VersionText()
        => Assembly.GetExecutingAssembly()
               .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.9";

    // The main display's refresh rate (the WinForms InitDisplayRate
    // port): feeds the display check row and the P8 warning, and —
    // only when no settings file exists yet — leaves the 60 fps
    // default in place for a 60–99 Hz display (60 is already the
    // default selection; the rule is recorded so the port is exact).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

    private void InitDisplayRate()
    {
        try
        {
            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (EnumDisplaySettings(null, -1, ref dm) && dm.dmDisplayFrequency > 1)
                _displayHz = dm.dmDisplayFrequency;
        }
        catch { _displayHz = 0; }
        if (!File.Exists(SettingsPath) && _displayHz >= 60 && _displayHz < 100)
            Fps60Radio.IsChecked = true;
        SetDisplayRow();
    }

    private async Task CheckForUpdateAsync()
    {
        if (string.Equals(Edition, "Preview", StringComparison.OrdinalIgnoreCase))
        {
            FormLog("Update check skipped — Preview build.");
            return;
        }
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            string json = await http.GetStringAsync("https://daylink.brockbrown.org/version.json");
            string latest = ExtractJsonString(json, "version") ?? "";
            string url = ExtractJsonString(json, "url") ?? "";
            if (latest.Length == 0)
            {
                FormLog("Update check: the update server answered without a version; will try again next launch.");
                return;
            }
            if (!IsNewerVersion(latest, VersionText()))
            {
                FormLog($"Update check: DayLink is up to date (version {VersionText()}).");
                return;
            }
            if (url.Length > 0)
            {
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                    && IsAllowedUpdateHost(uri.Host))
                    _updateUrl = url;
                else
                    FormLog($"Update check: the update server named an unexpected address ({url}); the update button keeps the known address.");
            }
            _updateMessage = $"DayLink {latest} is available — get the update";
            FormLog(_updateMessage + ".");
            if (BetaExpired) return;
            UpdateBanner.Message = _updateMessage;
            UpdateBanner.IsOpen = true;
            UpdateBannerRowVisibility();
            UpdateMinimumSize();
        }
        catch
        {
            FormLog("Update check: could not reach the update server; will try again next launch.");
        }
    }

    private void OnUpdateBannerAction(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(_updateUrl) { UseShellExecute = true });
        }
        catch { /* a browser that will not open is not worth a crash */ }
    }

    private static bool IsAllowedUpdateHost(string host)
        => host.Equals("daylink.brockbrown.org", StringComparison.OrdinalIgnoreCase)
           || host.Equals("getdaylink.com", StringComparison.OrdinalIgnoreCase)
           || host.Equals("www.getdaylink.com", StringComparison.OrdinalIgnoreCase)
           || host.Equals("payhip.com", StringComparison.OrdinalIgnoreCase)
           || host.EndsWith(".payhip.com", StringComparison.OrdinalIgnoreCase);

    private static string? ExtractJsonString(string json, string key)
    {
        string needle = $"\"{key}\"";
        int i = json.IndexOf(needle, StringComparison.Ordinal);
        if (i < 0) return null;
        int colon = json.IndexOf(':', i + needle.Length);
        if (colon < 0) return null;
        int open = json.IndexOf('"', colon + 1);
        if (open < 0) return null;
        var sb = new StringBuilder();
        for (int j = open + 1; j < json.Length; j++)
        {
            char c = json[j];
            if (c == '\\' && j + 1 < json.Length) { sb.Append(json[j + 1]); j++; continue; }
            if (c == '"') return sb.ToString();
            sb.Append(c);
        }
        return null;
    }

    private static bool IsNewerVersion(string candidate, string current)
    {
        var a = candidate.Split('.');
        var b = current.Split('.');
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            int ai = i < a.Length && int.TryParse(a[i], out int x) ? x : 0;
            int bi = i < b.Length && int.TryParse(b[i], out int y) ? y : 0;
            if (ai != bi) return ai > bi;
        }
        return false;
    }

    // ------------------------------------------------------------------
    // About (placeholder until Round 3) and window close
    // ------------------------------------------------------------------

    private void OnAboutClicked(object sender, RoutedEventArgs e)
        => _sessionLog.Write("About clicked — the About dialog lands in Round 3; nothing to show yet.");

    /// <summary>
    /// The minimal safe close (Round 2): the engine's ShutdownAsync —
    /// cancels an in-flight Connect, kills the tool processes it
    /// started (the ToolRunner job object is the force-quit
    /// backstop), tears the session down and stops the adb server,
    /// so closing the window never orphans engine processes. The
    /// polished cancelable quit flow (defer the close, confirm
    /// mid-stream) is Round 4; this is the floor it builds on.
    /// ShutdownAsync never throws by contract; the guard keeps the
    /// close itself unblockable regardless.
    /// </summary>
    private async void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (_shutdownStarted) return;
        _shutdownStarted = true;
#if DAYLINK_DJI
        try { if (_vf is not null) await _vf.ShutdownAsync(); }
        catch { /* the close must not hang on the teardown */ }
#endif
        try { await _engine.ShutdownAsync(); }
        catch { /* the close must not hang on the teardown */ }
    }

    // ------------------------------------------------------------------
    // The Chrome frame, fonts, logo (Round 1, unchanged)
    // ------------------------------------------------------------------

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
    /// frame, which this app deliberately does not do. On Windows 11
    /// the default is already round, so the call is an explicit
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
                // The setup card shows the same brand logo (the
                // Mac's connectSetupView leads with it).
                SetupLogoImage.Source = new BitmapImage(new Uri(path));
            }
            else
            {
                LogoImage.Visibility = Visibility.Collapsed;
                SetupLogoImage.Visibility = Visibility.Collapsed;
                CrashLog.WriteWarning("header logo asset missing beside the exe: " + path);
            }
        }
        catch (Exception ex)
        {
            LogoImage.Visibility = Visibility.Collapsed;
            SetupLogoImage.Visibility = Visibility.Collapsed;
            CrashLog.WriteWarning("header logo failed to load: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------
    // Sizing and the layout audit (Round 1, carried; the audit gains
    // the banner row, the live minimum, and the engine state line)
    // ------------------------------------------------------------------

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
                int minHeight = (int)Math.Round(_minHeightDip * scale);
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
            UpdateMinimumSize();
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
                ("bannerRow", BannerRow),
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
            // this number is how a field log settles whether the
            // console actually holds its height at real sizes,
            // instead of anyone judging a strip from a photo.
            CrashLog.WriteInfo(
                $"  console: card {ConsoleCard.ActualHeight:F0} DIP high, well {ConsoleWell.ActualHeight:F0} DIP " +
                $"(row floor 196).");

            // Round 2: the wiring state rides the audit, so a field
            // log shows the engine state and the live minimum floor
            // beside the layout it produced.
            CrashLog.WriteInfo(
                $"  engine: state {_state}, sessionLive {_sessionLive}, " +
                $"minimum height floor {_minHeightDip:F0} DIP (base {BaseMinHeightDip:F0} + banner row {BannerRow.ActualHeight:F0}).");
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
