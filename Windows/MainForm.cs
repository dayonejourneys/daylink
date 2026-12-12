using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DayLink.Windows.Engine;

namespace DayLink.Windows;

/// <summary>
/// DayLink for Windows — the same screen as the Mac app, element for
/// element (parity pass, Dec 5, 2026): header with the DayOneJourneys
/// logo, status card with the one-line headline and a single Ready row,
/// "What to send" card with the two source tiles and the Connect row
/// (with the segmented frame-rate control) inside it, five stat tiles
/// (Shown, Unique, Round trip, Decode, Queue), session log card, and
/// the footer line. Disconnect &amp; Reboot lives in About →
/// Troubleshooting, as on the Mac (moved there Dec 3, 2026); the main
/// window's action row is Connect + Stop only.
///
/// Traditional native layout (Dec 4, 2026): a root TableLayoutPanel,
/// cards as flat opaque panels with bold title labels, standard
/// controls throughout — no custom painting, no transparent
/// backgrounds, no gradient. The earlier Mac-style painted skin
/// smeared and ghosted on window resize in the field; Brock's call
/// was to go traditional, and he was right.
///
/// Visual parity fix (Dec 5, 2026): the first parity build's cards
/// were nested AutoSize TableLayoutPanels, and in the field build
/// their later rows never painted — the Ready row, the whole
/// Connect row and the log foot row were missing from the running
/// window and the tagline fell out of the layout, even though every
/// control existed in code. The cards are now plain Panels of a
/// fixed, summed height with every child at an explicit position
/// (right-side children right-anchored, dividers and the log list
/// stretch-anchored), so the layout is arithmetic, not negotiation
/// between nested preferred-size engines. A one-time audit of every
/// key control's bounds is written to the session log at first
/// Shown (see DumpLayoutAudit) so the next field run proves the
/// layout from the app's own numbers.
///
/// GUI redesign (Dec 9, 2026, design/gui-redesign/SPEC.md): the same
/// window in the new materials — black backdrop, opaque charcoal
/// cards with hairline borders, the website's yellow and blue as the
/// only accents, the selected tile's soft gold glow, the Connect
/// gradient, and the session log as a console with timestamped,
/// severity-tagged rows and Clear/Copy controls. Layout, order,
/// wording, and every behavior are unchanged; only presentation
/// moved. WinForms has no backdrop blur, so the panels are opaque —
/// the spec's stated Windows approximation (SPEC §7).
/// </summary>
public sealed class MainForm : Form
{
    private static readonly Color Bg = Palette.NavyFallback;
    private static readonly Color Card = Palette.Panel;
    private static readonly Color Accent = Palette.Accent;
    private static readonly Color AccentText = Palette.AccentText;
    private static readonly Color Muted = Palette.Muted;
    private static readonly Color Warn = Palette.Warn;

    private readonly GogglesEngine _engine = new();

    private readonly TableLayoutPanel _pill = new();
    private readonly Label _pillDot = new();
    private readonly Label _pillText = new();
    private readonly Button _aboutBtn = new();
    private readonly Label _statusGlyph = new();
    private readonly Label _heroTitle = new();
    private readonly Panel _readyBadge = new();
    private readonly Label _readyDot = new();
    private readonly Label _readyText = new();
    private readonly Panel _warning = new();
    // Source selection (element parity with the Mac, Dec 5, 2026): two
    // flat tiles, not radio buttons. _appMode is the state the old
    // _srcApp radio held; every reader goes through it now.
    private bool _appMode;
    private readonly Panel _tileFull = new();
    private readonly Panel _tileFullInner = new();
    private readonly Label _tileFullIcon = new();
    private readonly Label _tileFullTitle = new();
    private readonly Label _tileFullSub = new();
    private readonly Panel _tileFullBadge = new();
    private readonly Label _tileFullCheck = new();
    private readonly Panel _tileApp = new();
    private readonly Panel _tileAppInner = new();
    private readonly Label _tileAppIcon = new();
    private readonly Label _tileAppTitle = new();
    private readonly Label _tileAppSub = new();
    private readonly Panel _tileAppBadge = new();
    private readonly Label _tileAppCheck = new();
    private readonly ComboBox _appsBox = new(); // the one app picker: a dropdown of what is open
    // The picker's resting state, shown until the user picks a
    // window that is actually open. It rides as an item in the box
    // (a DropDownList box cannot show free text), and
    // SelectedAppName reads it as "nothing picked".
    private const string ChooseWindowPrompt = "Choose window";
    // Last session's pick, from settings: a candidate only. A scan
    // restores it as the selection solely while that window is
    // actually open; it is never added to the list on its own.
    private string _savedAppName = "";
    private readonly FlowLayoutPanel _simRow = new();
    // Frame rate as a segmented control (Mac parity): three standard
    // RadioButtons with Appearance=Button in one group.
    private readonly RadioButton _fps60 = new();
    private readonly RadioButton _fps100 = new();
    private readonly RadioButton _fps120 = new();
    private int _displayHz; // main display refresh rate; 0 = not reported
    private readonly Label _simHint = new();
    private bool _hasSavedFps;
    private bool _loadingSettings;
    private bool _awakeHeld;
    // The Mac app's sessionLive rule, tracked here from engine state:
    // the goggles are in a live modded session — set when a session is
    // found (launch check, or a Connect reaching the bridge), kept
    // through Stop, cleared only when a reboot back to stock is
    // confirmed. It gates Disconnect & Reboot in About → Troubleshooting.
    private bool _sessionLive;
    private EngineState _prevState = EngineState.Disconnected;
    // Quiet usage analytics (owner, Dec 5, 2026): a fire-and-forget
    // GA4 Measurement Protocol ping on launch and on stream start,
    // into the same property as the website, so Mac and Windows use
    // shows up side by side. No personal data — a random per-install
    // id, platform, version, edition. Inert until the API secret is
    // provisioned (GaSecret); every failure is swallowed.
    private string? _analyticsId;
    private readonly long _gaSessionId = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static readonly HttpClient GaHttp = new() { Timeout = TimeSpan.FromSeconds(5) };
    private const string GaMeasurementId = "G-WCRHWPP6Y3";
    private List<(string Proc, string Title)> _lastWindows = new();
    private readonly GradientButton _connect = new();
    private GlowCardPanel? _sourceCard;
    private TableLayoutPanel? _tilesStrip;
    private readonly Button _clearLog = new();
    private readonly Button _copyLog = new();

    // One console row: the line exactly as it lands in the session log
    // file, plus the moment it was written — the console renders its
    // HH:mm:ss prefix from this stamp (SPEC §5); the file keeps its
    // own full format, untouched.
    private sealed class LogRow
    {
        public required DateTime Time;
        public required string Text;
    }
    private readonly Button _stop = new();
    private readonly Label _statShown = new();
    // Unique: the encoder's genuinely-new-frame rate, as on the Mac.
    // Wired Dec 5, 2026: ffmpeg reports its CFR duplicate count in
    // -progress blocks on stderr; FfmpegSender parses the dup counter
    // silently and GogglesEngine differences it against the client's
    // sent-AU counter per stats interval (Unique = sent - dup).
    // Bridge acks are never used for this — they count repeats like
    // new frames. Shows "—" until real progress data has arrived.
    private readonly Label _statUnique = new();
    private readonly Label _statRtt = new();
    private readonly Label _statDecode = new();
    private readonly Label _statQueue = new();
    private readonly ListBox _log = new();
    private readonly Label _logPath = new();
    private readonly SessionLog _sessionLog = new();
    private readonly Label _logCount = new();
    private readonly LinkLabel _updateBanner = new();
    private string? _updateVersion;
    private string _updateUrl = "https://daylink.brockbrown.org/buy/";

    public MainForm()
    {
        Text = "DayLink";
        ClientSize = new Size(880, 980);
        MinimumSize = new Size(896, 856);
        BackColor = Bg;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10);
        DoubleBuffered = true; // the source card's glow repaints its background; keep it flicker-free

        // Root layout: one column of cards. Every row is AutoSize except
        // the session log, which takes whatever height is left — so at
        // any window size at or above the minimum, every control is
        // fully visible and only the log list flexes.
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Bg,
            Padding = new Padding(16),
            ColumnCount = 1,
            RowCount = 8,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // session log
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // footer
        Controls.Add(root);

        root.Controls.Add(BuildHeader(), 0, 0);
        _updateBanner.Visible = false;
        _updateBanner.AutoSize = true;
        _updateBanner.Font = new Font("Segoe UI", 10);
        _updateBanner.LinkColor = Palette.NavyLabel;
        _updateBanner.Margin = new Padding(0, 0, 0, 10);
        _updateBanner.LinkClicked += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(_updateUrl) { UseShellExecute = true }); }
            catch { /* a browser that will not open is not worth an error dialog */ }
        };
        _updateBanner.BackColor = Card;
        _updateBanner.Padding = new Padding(12, 8, 12, 8);
        root.Controls.Add(_updateBanner, 0, 1);
        root.Controls.Add(BuildTopCard(), 0, 2);

        // The window-notice card (SPEC §6): the surface token with the
        // stand-out role in gold, replacing the old system-amber fill.
        _warning.BackColor = Card;
        _warning.Height = 52;
        _warning.Margin = new Padding(0, 0, 0, 10);
        _warning.Padding = new Padding(12, 8, 12, 8);
        _warning.Visible = false;
        var warningText = new Label
        {
            Text = "⚠  The goggles have no display surface yet (fb_shared missing). Disconnect & Reboot (About → Troubleshooting), then Connect again, usually clears it.",
            ForeColor = Warn, BackColor = Card, Dock = DockStyle.Fill,
        };
        _warning.Controls.Add(warningText);
        root.Controls.Add(_warning, 0, 3);

        root.Controls.Add(BuildSource(), 0, 4);
        root.Controls.Add(BuildStats(), 0, 5);
        root.Controls.Add(BuildLog(), 0, 6);

        var footer = new Label
        {
            Text = $"DayLink {VersionText()} {Edition} · A DayOneJourneys project · Weather grounds the flight. It does not have to ground you.",
            ForeColor = Palette.Faint, BackColor = Bg, Font = new Font("Segoe UI", 8), AutoSize = true,
            Margin = new Padding(0, 2, 0, 0),
        };
        root.Controls.Add(footer, 0, 7);

        _engine.StateChanged += () => Ui(RefreshUi);
        _engine.Log += line =>
        {
            var t = DateTime.Now; // the stamp the file is about to write; the console's prefix renders from it
            _sessionLog.Write(line); // file first: even a UI crash keeps the log
            Ui(() => AddLogRow(t, line));
        };
        _sessionLog.Write($"Session log file: {_sessionLog.FilePath}");
        _engine.StatsUpdated += s => Ui(() =>
        {
            _statShown.Text = $"{s.ShownFps:F0} fps";
            _statUnique.Text = s.UniqueFps is { } u ? $"{u:F0} fps" : "—";
            _statRtt.Text = $"{s.RttMedianMs:F0} ms";
            _statDecode.Text = $"{s.DecodeMs:F1} ms";
            _statQueue.Text = $"{s.Queue} · drop {s.Drop}";
        });

        RefreshUi();
        if (BetaExpired) FormLog("Beta build expired: this beta ended on January 1, 2027. Get the current version at https://getdaylink.com");
        LoadSettings();
        EnsureAnalyticsId();
        GaEvent("app_launch");
        InitDisplayRate();
        _ = RefreshSetupAsync();
        _ = CheckForUpdateAsync();
        Shown += (_, _) => DumpLayoutAudit();
    }

    private void Ui(Action a) { if (InvokeRequired) BeginInvoke(a); else a(); }

    // A card: a flat opaque panel in the lighter navy with a fixed
    // height that is the exact sum of its rows (each Build* method
    // lays its children out at explicit positions inside it, 12px
    // card padding included in the arithmetic). The root's AutoSize
    // row takes the panel's height as its preferred size, so a card
    // always gets exactly the height its contents were placed in —
    // the nested-AutoSize-table construction this replaces lost
    // whole rows in the field (see the class summary).
    private static Panel CardPanel(int height)
    {
        // The width is set explicitly (the content width at the
        // default window size) so right-anchored children compute
        // their anchor distances against the real card width from
        // the start; Dock=Fill then stretches the card with the
        // window and the anchors hold their distances.
        return new Panel
        {
            BackColor = Card,
            Margin = new Padding(0, 0, 0, 10),
            Dock = DockStyle.Fill,
            Size = new Size(848, height),
        };
    }

    // One-time layout proof, written to the session log file when the
    // window first shows: every key control's bounds and visibility,
    // straight from the running app, so a field run either confirms
    // the layout arithmetic below or shows exactly which control is
    // out of place.
    private void DumpLayoutAudit()
    {
        var rows = new (string Name, Control C)[]
        {
            ("pill", _pill), ("about(info)", _aboutBtn),
            ("statusGlyph", _statusGlyph), ("heroTitle", _heroTitle),
            ("readyBadge", _readyBadge), ("readyText", _readyText),
            ("tileFull", _tileFull), ("tileApp", _tileApp),
            ("appsBox", _appsBox), ("simRow", _simRow), ("simHint", _simHint),
            ("connect", _connect), ("stop", _stop),
            ("fps60", _fps60), ("fps100", _fps100), ("fps120", _fps120),
            ("statShown", _statShown), ("statUnique", _statUnique), ("statRtt", _statRtt),
            ("statDecode", _statDecode), ("statQueue", _statQueue),
            ("logList", _log), ("logCount", _logCount), ("logPath", _logPath),
            ("clearLog", _clearLog), ("copyLog", _copyLog),
        };
        _sessionLog.Write($"Layout audit at {ClientSize.Width}x{ClientSize.Height} client:");
        foreach (var (name, c) in rows)
            _sessionLog.Write($"  {name}: bounds {c.Bounds}, visible {c.Visible}, parent {(c.Parent?.GetType().Name ?? "-")}");
    }

    // A standard flat button in the brand colors: solid opaque fill,
    // 1px border in the given color (or none), native rendering and
    // native disabled greying — no custom paint.
    private static Button FlatButton(Color fill, Color fore, Color? border)
    {
        var b = new Button
        {
            FlatStyle = FlatStyle.Flat,
            BackColor = fill,
            ForeColor = fore,
        };
        if (border is { } bc) { b.FlatAppearance.BorderColor = bc; b.FlatAppearance.BorderSize = 1; }
        else b.FlatAppearance.BorderSize = 0;
        return b;
    }

    // The header, at explicit positions in a 64px panel (visual
    // parity fix): logo at the left; DAYLINK + PREVIEW badge and the
    // one-line subtitle under it; the status pill and a compact
    // round info button at the right, like the Mac's ⓘ. The old
    // header was a 4-column table whose Percent title column squeezed
    // the subtitle into wrapping onto two lines; here the subtitle is
    // an unconstrained AutoSize label, so it cannot wrap.
    private Control BuildHeader()
    {
        var p = new Panel
        {
            BackColor = Bg,
            Margin = new Padding(0, 0, 0, 10),
            Dock = DockStyle.Fill,
            Size = new Size(848, 64),
        };

        var logo = new PictureBox { Width = 52, Height = 52, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Bg, Location = new Point(0, 6) };
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("DayLink.Windows.assets.DayOneJourneysLogo.png"))
            if (s != null) logo.Image = Image.FromStream(s);
        p.Controls.Add(logo);

        var title = new Label { Text = "DAYLINK", Font = new Font("Segoe UI", 19, FontStyle.Bold), ForeColor = Color.White, BackColor = Bg, AutoSize = true, Location = new Point(62, 2) };
        p.Controls.Add(title);
        var badge = new Label
        {
            Text = "PREVIEW", Font = new Font("Segoe UI", 8, FontStyle.Bold), ForeColor = Color.White,
            BackColor = Palette.Gold, AutoSize = true, Padding = new Padding(6, 2, 6, 2),
            Location = new Point(62 + title.GetPreferredSize(Size.Empty).Width + 10, 10),
        };
        p.Controls.Add(badge);
        var sub = new Label { Text = "DayOneJourneys · PC screen to DJI Goggles 3", ForeColor = Muted, BackColor = Bg, AutoSize = true, Location = new Point(64, 40) };
        p.Controls.Add(sub);

        // The info button: the Mac's small round (i) at the far right,
        // in place of the wide "About" rectangle. The click still
        // opens the same About window.
        _aboutBtn.Text = "ⓘ";
        _aboutBtn.Font = new Font("Segoe UI Symbol", 13);
        _aboutBtn.ForeColor = Muted;
        _aboutBtn.FlatStyle = FlatStyle.Flat;
        _aboutBtn.BackColor = Palette.GhostFill;
        _aboutBtn.FlatAppearance.BorderColor = Palette.PanelBorder;
        _aboutBtn.FlatAppearance.BorderSize = 1;
        _aboutBtn.Size = new Size(30, 30);
        _aboutBtn.Location = new Point(818, 15);
        _aboutBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _aboutBtn.Click += (_, _) => { using var dlg = new AboutForm(_engine, () => _sessionLive); dlg.ShowDialog(this); };
        p.Controls.Add(_aboutBtn);

        // The status pill: a flat panel in the card color holding the
        // dot and the state word; the table sizes it to its text, so
        // there is no measuring code to keep in sync. It is placed by
        // its measured width so its right edge sits 8px left of the
        // info button, and right-anchored from there.
        _pill.BackColor = Card;
        _pill.ColumnCount = 2;
        _pill.RowCount = 1;
        _pill.AutoSize = true;
        _pill.Padding = new Padding(12, 6, 12, 6);
        _pill.Margin = new Padding(0);
        _pill.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _pill.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _pill.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _pill.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _pillDot.Text = "●";
        _pillDot.Font = new Font("Segoe UI", 9);
        _pillDot.ForeColor = Muted;
        _pillDot.BackColor = Card;
        _pillDot.AutoSize = true;
        _pillDot.Margin = new Padding(0, 0, 6, 0);
        _pillText.Text = "Disconnected";
        _pillText.Font = new Font("Segoe UI", 10, FontStyle.Bold);
        _pillText.ForeColor = Color.White;
        _pillText.BackColor = Card;
        _pillText.AutoSize = true;
        _pillText.Margin = new Padding(0);
        _pill.Controls.Add(_pillDot, 0, 0);
        _pill.Controls.Add(_pillText, 1, 0);
        _pill.Location = new Point(810 - _pill.GetPreferredSize(Size.Empty).Width, 15);
        p.Controls.Add(_pill);
        return p;
    }

    // The status card, in the Mac app's shape (parity pass, Dec 5,
    // 2026): a status glyph and the one-line headline, a divider, then
    // ONE status row — a colored check and the Ready line the setup
    // checks feed, with Recheck at the row's right. The numbered quick
    // steps, the separate checklist rows, the firmware row and the
    // cable-guidance paragraph the Windows card used to carry are gone
    // from the window, as on the Mac; the checks themselves still run
    // (RefreshSetupAsync) and still write their full results to the
    // session log, and the firmware policy is still enforced by the
    // engine at Connect.
    // The status card at explicit positions (visual parity fix).
    // Height 109 = 12 padding + 40 headline + 8 + 1 divider + 8 +
    // 28 Ready row + 12 padding. The Ready row is present from the
    // first paint in its "Checking this PC…" state: a small filled
    // badge (the Mac's colored circle check, as a flat panel with a
    // white glyph), the Ready line, and Recheck at the right.
    private Control BuildTopCard()
    {
        var p = CardPanel(109);

        _statusGlyph.Font = new Font("Segoe UI Symbol", 16);
        _statusGlyph.ForeColor = Palette.AccentBright;
        _statusGlyph.BackColor = Card;
        _statusGlyph.TextAlign = ContentAlignment.MiddleCenter;
        _statusGlyph.Size = new Size(36, 36);
        _statusGlyph.Location = new Point(12, 14);
        _statusGlyph.Text = "○";
        p.Controls.Add(_statusGlyph);
        _heroTitle.Font = new Font("Segoe UI", 13, FontStyle.Bold);
        _heroTitle.ForeColor = Color.White;
        _heroTitle.BackColor = Card;
        _heroTitle.AutoSize = false;
        _heroTitle.Size = new Size(778, 40);
        _heroTitle.Location = new Point(58, 12);
        _heroTitle.TextAlign = ContentAlignment.MiddleLeft;
        _heroTitle.AutoEllipsis = true;
        _heroTitle.Text = _engine.Detail;
        p.Controls.Add(_heroTitle);

        var divider = new Panel { Height = 1, BackColor = Palette.Hairline, Location = new Point(12, 60), Size = new Size(824, 1), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        p.Controls.Add(divider);

        _readyBadge.BackColor = Palette.PanelBorder;
        _readyBadge.Size = new Size(20, 20);
        _readyBadge.Location = new Point(12, 73);
        _readyDot.Text = "…";
        _readyDot.Font = new Font("Segoe UI", 10, FontStyle.Bold);
        _readyDot.ForeColor = Color.White;
        _readyDot.BackColor = Palette.PanelBorder;
        _readyDot.TextAlign = ContentAlignment.MiddleCenter;
        _readyDot.Dock = DockStyle.Fill;
        _readyBadge.Controls.Add(_readyDot);
        p.Controls.Add(_readyBadge);
        _readyText.Text = "Checking this PC…";
        _readyText.ForeColor = Muted;
        _readyText.BackColor = Card;
        _readyText.AutoSize = false;
        _readyText.Size = new Size(704, 28);
        _readyText.Location = new Point(40, 69);
        _readyText.TextAlign = ContentAlignment.MiddleLeft;
        _readyText.AutoEllipsis = true;
        p.Controls.Add(_readyText);
        var recheck = FlatButton(Palette.GhostFill, AccentText, Palette.PanelBorder);
        recheck.Text = "Recheck";
        recheck.Size = new Size(84, 28);
        recheck.Location = new Point(752, 69);
        recheck.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        recheck.Click += async (_, _) => await RefreshSetupAsync();
        p.Controls.Add(recheck);
        return p;
    }

    private async Task RefreshSetupAsync()
    {
        GogglesEngine.SetupCheck c;
        try { c = await _engine.CheckSetupAsync(); }
        catch { return; }
        // The log opens with the state of this PC, same as the Mac: what is
        // installed, what the goggles look like, what the display can feed.
        _sessionLog.Write("Startup check — this PC:");
        _sessionLog.Write($"  Streaming tools: toolya {(c.Toolya ? "installed" : "MISSING")}, adb {(c.Adb ? "installed" : "MISSING")}, ffmpeg {(c.Ffmpeg ? "installed" : "MISSING")}");
        _sessionLog.Write($"  Goggles in adb: {c.GogglesSerial ?? "not yet — normal before the first Connect"}");
        _sessionLog.Write($"  Main display: {(_displayHz > 0 ? _displayHz + " Hz" : "not reported")}");
        Ui(() =>
        {
            // The window shows one Ready line (the Mac's shape); the
            // per-check detail lives in the session log written above.
            var missing = new List<string>();
            if (!c.Toolya) missing.Add("toolya");
            if (!c.Adb) missing.Add("adb");
            if (!c.Ffmpeg) missing.Add("ffmpeg");
            if (missing.Count == 0)
            {
                _readyDot.Text = "✓";
                _readyBadge.BackColor = Palette.Good;
                _readyDot.BackColor = Palette.Good;
                _readyText.Text = "Ready — streaming tools installed, streaming core built in";
                _readyText.ForeColor = Color.White;
            }
            else
            {
                _readyDot.Text = "⚠";
                _readyBadge.BackColor = Warn;
                _readyDot.BackColor = Warn;
                _readyText.Text = $"Not ready — streaming tools missing ({string.Join(", ", missing)}). Run the installer again to put it right.";
                _readyText.ForeColor = Warn;
            }
            if (c.GogglesSerial != null)
            {
                // Goggles already in adb means a live modded session from
                // earlier — the Mac sets sessionLive on the same finding
                // at launch, which keeps Disconnect & Reboot (About →
                // Troubleshooting) available.
                _sessionLive = true;
            }
        });
    }

    // Main display refresh rate via EnumDisplaySettings: the source display
    // is the ceiling for new frames, exactly like ScreenCaptureKit on the Mac.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public ushort dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmDisplayWidth, dmDisplayHeight, dmDisplayFlags, dmDisplayFrequency;
    }

    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

    private void InitDisplayRate()
    {
        var dm = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
        if (EnumDisplaySettings(null, -1, ref dm) && dm.dmDisplayFrequency > 1)
            _displayHz = (int)dm.dmDisplayFrequency;
        // Start the picker at a rate the display can actually feed.
        if (!_hasSavedFps && _displayHz >= 60 && _displayHz < 100) _fps60.Checked = true;
    }

    // One source tile in the Mac's shape, built traditionally: an outer
    // panel whose 2px padding shows as the tile's border frame (the
    // gold core stroke when selected — the card paints the soft halo
    // behind it, SPEC §2.3 — hairline when not) around a flat inner panel.
    // Inside, at explicit positions (visual parity fix): an MDL2 glyph
    // icon at the left (monitor for Full Screen, window for App
    // Window), the title and subtitle beside it, and — on the
    // selected tile — a filled accent badge with a white check at the
    // right center, the Mac's blue filled circle check as standard
    // controls allow. No painting — the "border" is just the outer
    // panel's opaque background showing around the inner one.
    private Panel BuildTile(Panel outer, Panel inner, Label icon, Label title, Label sub, Panel badge, Label check,
        string titleText, string subText, string iconGlyph, bool appTile)
    {
        outer.BackColor = Palette.PanelBorder;
        outer.Padding = new Padding(2);
        outer.Margin = appTile ? new Padding(6, 0, 0, 0) : new Padding(0, 0, 6, 0);
        outer.Dock = DockStyle.Fill;
        outer.Size = new Size(406, 64);
        inner.BackColor = Palette.TileOff;
        inner.Dock = DockStyle.Fill;
        inner.Margin = new Padding(0);
        // Explicit default size (the tile's size at the default
        // window width) so the right-anchored check badge computes
        // its anchor distance against the real inner width.
        inner.Size = new Size(402, 60);
        icon.Text = iconGlyph;
        icon.Font = new Font("Segoe MDL2 Assets", 16);
        icon.ForeColor = Palette.AccentBright;
        icon.BackColor = Palette.TileOff;
        icon.TextAlign = ContentAlignment.MiddleCenter;
        icon.Size = new Size(26, 26);
        icon.Location = new Point(12, 17);
        inner.Controls.Add(icon);
        title.Text = titleText;
        title.Font = new Font("Segoe UI", 11, FontStyle.Bold);
        title.ForeColor = Color.White;
        title.BackColor = Palette.TileOff;
        title.AutoSize = true;
        title.Location = new Point(48, 8);
        inner.Controls.Add(title);
        sub.Text = subText;
        sub.Font = new Font("Segoe UI", 9);
        sub.ForeColor = Muted;
        sub.BackColor = Palette.TileOff;
        sub.AutoSize = true;
        sub.Location = new Point(48, 34);
        inner.Controls.Add(sub);
        badge.BackColor = Palette.Gold;
        badge.Size = new Size(22, 22);
        badge.Location = new Point(368, 19);
        badge.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        badge.Visible = false;
        check.Text = "✓";
        check.Font = new Font("Segoe UI", 11, FontStyle.Bold);
        check.ForeColor = Palette.Navy;
        check.BackColor = Palette.Gold;
        check.TextAlign = ContentAlignment.MiddleCenter;
        check.Dock = DockStyle.Fill;
        badge.Controls.Add(check);
        inner.Controls.Add(badge);
        outer.Controls.Add(inner);
        EventHandler onClick = (_, _) => SetAppMode(appTile);
        WireTileClick(outer, onClick);
        return outer;
    }

    private static void WireTileClick(Control c, EventHandler onClick)
    {
        c.Click += onClick;
        foreach (Control child in c.Controls) WireTileClick(child, onClick);
    }

    // The tile visuals for the current selection (SPEC §2.3): the
    // selected tile gets the gold core stroke, the lighter tonal fill,
    // a gold icon, and its gold check badge; the card repaints the
    // soft halo behind it. The unselected tile is hairline and quiet.
    private void UpdateTiles()
    {
        StyleTile(_tileFull, _tileFullInner, _tileFullIcon, _tileFullBadge, _tileFullCheck, !_appMode);
        StyleTile(_tileApp, _tileAppInner, _tileAppIcon, _tileAppBadge, _tileAppCheck, _appMode);
        _sourceCard?.Invalidate();
    }

    private static void StyleTile(Panel outer, Panel inner, Label icon, Panel badge, Label check, bool selected)
    {
        var fill = selected ? Palette.TileOn : Palette.TileOff;
        outer.BackColor = selected ? Palette.GoldStroke : Palette.PanelBorder;
        inner.BackColor = fill;
        foreach (Control c in inner.Controls) SetSurface(c, fill);
        // SetSurface repaints every descendant's background with the
        // tile fill; the icon's color and the badge's gold are set
        // after it so they survive the repaint.
        icon.ForeColor = selected ? Palette.Gold : Palette.NavyLabel;
        badge.BackColor = Palette.Gold;
        check.BackColor = Palette.Gold;
        badge.Visible = selected;
    }

    private static void SetSurface(Control c, Color fill)
    {
        c.BackColor = fill;
        foreach (Control child in c.Controls) SetSurface(child, fill);
    }

    // Source selection state, with the side effects the old radio
    // buttons' CheckedChanged carried: the app picker enables in App
    // Window mode, switching to it rescans the running apps, and every
    // change saves settings and refreshes the sim hint.
    private void SetAppMode(bool app)
    {
        if (_appMode == app) { UpdateTiles(); return; }
        _appMode = app;
        UpdateTiles();
        _appsBox.Enabled = app;
        if (app) RefreshDetectedApps();
        SaveSettings();
        UpdateSimHint();
        RefreshUi();
    }

    // The App Window tile's subtitle is the currently picked app's name,
    // as on the Mac; with nothing picked it falls back to the generic
    // line.
    private void UpdateAppTileSubtitle()
    {
        var name = SelectedAppName();
        _tileAppSub.Text = name.Length > 0 ? name : "Send one app, like a sim";
    }

    // The "What to send" card at explicit positions (visual parity
    // fix). Height 290 = 12 padding + 26 caption + 64 tiles + 25 app
    // picker + 30 sim chips + 20 hint + 1 divider + 40 connect row +
    // 18 caption + 12 padding, with the gaps between them. In the
    // first parity build everything below the tiles sat in rows of a
    // nested AutoSize table and never painted in the field; here
    // every element is a direct child of the card at a summed offset.
    private Control BuildSource()
    {
        // The source card is the glow card (SPEC §2.3): its background
        // paint lays the selected tile's gold halo down before the
        // tiles strip paints over it. Same fixed-height arithmetic as
        // every other card.
        var p = new GlowCardPanel
        {
            BackColor = Card,
            Margin = new Padding(0, 0, 0, 10),
            Dock = DockStyle.Fill,
            Size = new Size(848, 290),
        };
        _sourceCard = p;
        p.GlowTarget = () =>
        {
            if (_tilesStrip is not { } strip) return null;
            var b = (_appMode ? _tileApp : _tileFull).Bounds;
            return new Rectangle(strip.Left + b.Left, strip.Top + b.Top, b.Width, b.Height);
        };
        var cap = new Label { Text = "What to send", Font = new Font("Segoe UI", 12, FontStyle.Bold), ForeColor = Color.White, BackColor = Card, AutoSize = true, Location = new Point(12, 12) };
        p.Controls.Add(cap);

        // The two source tiles, side by side, Mac order: Full Screen,
        // then App Window (whose subtitle is the picked app's name).
        // The strip is a single-row table — the one table shape that
        // rendered reliably in every field build — so the tiles split
        // the card width evenly at any window size. Its background is
        // transparent so the card's glow shows in the gaps around the
        // selected tile (the halo's spill, SPEC §2.3).
        var tiles = new TableLayoutPanel { BackColor = Color.Transparent, ColumnCount = 2, RowCount = 1, Location = new Point(12, 42), Size = new Size(824, 64), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0), Padding = new Padding(0) };
        _tilesStrip = tiles;
        tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        tiles.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        tiles.Controls.Add(BuildTile(_tileFull, _tileFullInner, _tileFullIcon, _tileFullTitle, _tileFullSub, _tileFullBadge, _tileFullCheck,
            "Full Screen", "Mirror the whole display", "\uE7F4", appTile: false), 0, 0);
        tiles.Controls.Add(BuildTile(_tileApp, _tileAppInner, _tileAppIcon, _tileAppTitle, _tileAppSub, _tileAppBadge, _tileAppCheck,
            "App Window", "Send one app, like a sim", "\uE78B", appTile: true), 1, 0);
        p.Controls.Add(tiles);
        UpdateTiles();

        _appsBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _appsBox.FlatStyle = FlatStyle.Flat;
        _appsBox.BackColor = Palette.SurfaceRaised;
        _appsBox.ForeColor = Color.White;
        _appsBox.Location = new Point(12, 112);
        _appsBox.Size = new Size(782, 25);
        _appsBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _appsBox.Enabled = false;
        _appsBox.SelectedIndexChanged += (_, _) => { SaveSettings(); UpdateSimHint(); UpdateAppTileSubtitle(); RefreshUi(); };
        // Opening the box rescans, so the list shows the windows
        // that are open right now, not the ones from the last scan.
        _appsBox.DropDown += (_, _) => RefreshDetectedApps();
        p.Controls.Add(_appsBox);
        var refresh = FlatButton(Palette.GhostFill, Color.White, Palette.PanelBorder);
        refresh.Text = "↻";
        refresh.Size = new Size(34, 25);
        refresh.Location = new Point(802, 112);
        refresh.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        refresh.Click += (_, _) => RefreshDetectedApps();
        p.Controls.Add(refresh);

        _simRow.Location = new Point(12, 143);
        _simRow.Size = new Size(824, 30);
        _simRow.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _simRow.BackColor = Card;
        _simRow.FlowDirection = FlowDirection.LeftToRight;
        _simRow.WrapContents = false;
        _simRow.Margin = new Padding(0);
        p.Controls.Add(_simRow);

        _simHint.ForeColor = Warn;
        _simHint.BackColor = Card;
        _simHint.AutoSize = true;
        _simHint.MaximumSize = new Size(824, 0);
        _simHint.Location = new Point(12, 177);
        p.Controls.Add(_simHint);

        var divider = new Panel { Height = 1, BackColor = Palette.Hairline, Location = new Point(12, 205), Size = new Size(824, 1), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        p.Controls.Add(divider);

        // The connect row lives at the bottom of this card, as on the Mac:
        // Connect (prominent) and Stop at the left, then the Frame rate
        // label and segmented control toward the right (right-anchored,
        // so the group keeps its Mac arrangement at any window width).
        // Disconnect & Reboot is not here — it sits in About →
        // Troubleshooting, where the Mac put it on Dec 3, 2026.
        // Connect is the gradient button (SPEC §2.2): the logo blue
        // into navy, painted by GradientButton; everything else about
        // it — size, place, click — is as shipped.
        _connect.Text = "▶  Connect";
        _connect.Font = new Font("Segoe UI", 11, FontStyle.Bold);
        _connect.Size = new Size(170, 40);
        _connect.Location = new Point(12, 214);
        _connect.Click += async (_, _) =>
        {
            if (BetaExpired)
            {
                ApplyBetaEnded();
                FormLog("Connect blocked: this beta build ended on January 1, 2027.");
                return;
            }
            await _engine.ConnectAsync(_appMode, SelectedAppName(), SelectedFps());
        };
        p.Controls.Add(_connect);

        _stop.Text = "■  Stop";
        _stop.Font = new Font("Segoe UI", 11);
        _stop.FlatStyle = FlatStyle.Flat;
        _stop.BackColor = Palette.GhostFill;
        _stop.ForeColor = Color.White;
        _stop.FlatAppearance.BorderColor = Palette.PanelBorder;
        _stop.FlatAppearance.BorderSize = 1;
        _stop.Size = new Size(110, 40);
        _stop.Location = new Point(194, 214);
        _stop.Click += async (_, _) => await _engine.StopAsync();
        p.Controls.Add(_stop);

        // The frame-rate picker as a segmented control (Mac parity):
        // three standard RadioButtons with Appearance=Button sharing
        // this card as their parent, so Windows itself keeps exactly
        // one selected; the checked segment takes the accent fill.
        // They feed the same frame-rate setting the old ComboBox fed.
        ConfigureFpsSegment(_fps60, "60 fps");
        ConfigureFpsSegment(_fps100, "100 fps");
        ConfigureFpsSegment(_fps120, "120 fps");
        _fps60.Location = new Point(584, 218);
        _fps100.Location = new Point(668, 218);
        _fps120.Location = new Point(752, 218);
        foreach (var seg in new[] { _fps60, _fps100, _fps120 })
        {
            seg.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            seg.CheckedChanged += (_, _) => { if (seg.Checked) SaveSettings(); };
            p.Controls.Add(seg);
        }
        _fps60.Checked = true; // the default rate (Dec 9, 2026): 60, matching the Mac — the old 100 default is gone; a saved setting or the display-rate rule can still override it below
        var fpsCap = new Label { Text = "Frame rate", ForeColor = Color.White, BackColor = Card, Font = new Font("Segoe UI", 10, FontStyle.Bold), AutoSize = true, Location = new Point(498, 224), Anchor = AnchorStyles.Top | AnchorStyles.Right };
        p.Controls.Add(fpsCap);

        // The Mac's caption, directly under the action row. (The
        // Windows-only bitrate and frame-rate warning paragraphs that
        // used to sit here are gone — the Mac shows neither.)
        var note = new Label
        {
            Text = "Stop ends the stream only.",
            ForeColor = Muted, BackColor = Card, AutoSize = true, Location = new Point(12, 260),
        };
        p.Controls.Add(note);
        return p;
    }

    private static void ConfigureFpsSegment(RadioButton seg, string text)
    {
        seg.Text = text;
        seg.Appearance = Appearance.Button;
        seg.FlatStyle = FlatStyle.Flat;
        seg.BackColor = Palette.TileOff;
        seg.ForeColor = Color.White;
        seg.Font = new Font("Segoe UI", 10);
        seg.FlatAppearance.BorderColor = Palette.PanelBorder;
        seg.FlatAppearance.BorderSize = 1;
        seg.FlatAppearance.CheckedBackColor = Accent;
        seg.Size = new Size(84, 32);
        seg.Margin = new Padding(0);
        seg.TextAlign = ContentAlignment.MiddleCenter;
    }

    // Edition designation (owner, Dec 3, 2026): this build is a
    // Preview edition, version 0.9 — the same identity as the Mac
    // app. Preview builds skip the release-channel update check
    // (see CheckForUpdateAsync).
    private const string Edition = "Preview";

    private static string VersionText() =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.9";

    // A form-originated line that lands in the session log file and the
    // on-screen log alike, the way the Mac app's lines do.
    private void FormLog(string line)
    {
        _sessionLog.Write(line);
        var t = DateTime.Now;
        Ui(() => AddLogRow(t, line));
    }

    // One row into the console (SPEC §5): the line as written, capped
    // at 400 with the oldest dropped (the file is never trimmed),
    // auto-scrolled to the newest, and the header count kept current.
    private void AddLogRow(DateTime t, string line)
    {
        _log.Items.Add(new LogRow { Time = t, Text = line });
        while (_log.Items.Count > 400) _log.Items.RemoveAt(0); // cap, same as the Mac app
        _log.TopIndex = _log.Items.Count - 1;
        _logCount.Text = $"{_log.Items.Count} LINES";
    }

    // Console rows are owner-drawn (SPEC §5): an HH:mm:ss prefix in
    // text-faint, the line in console text, a WARNING: tag in gold and
    // an ERROR: tag in the site's bad red with a 2px tick at the row's
    // left edge — a failure is findable at a glance without turning
    // the console red. Body text stays the console color in all cases.
    private void DrawLogRow(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _log.Items.Count) return;
        var row = (LogRow)_log.Items[e.Index];
        var g = e.Graphics;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using (var bg = new SolidBrush(selected ? Palette.SurfaceRaised : Palette.ConsoleWell))
            g.FillRectangle(bg, e.Bounds);
        bool isError = row.Text.StartsWith("ERROR:", StringComparison.Ordinal);
        bool isWarn = !isError && row.Text.StartsWith("WARNING:", StringComparison.Ordinal);
        if (isError)
        {
            using var tick = new SolidBrush(Palette.Bad);
            g.FillRectangle(tick, e.Bounds.X, e.Bounds.Y, 2, e.Bounds.Height);
        }
        var font = _log.Font;
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        int x = e.Bounds.X + 6;
        var prefix = $"{row.Time:HH:mm:ss}  ";
        TextRenderer.DrawText(g, prefix, font,
            new Rectangle(x, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height), Palette.ConsoleFaint, flags);
        int bodyX = x + TextRenderer.MeasureText(g, "00:00:00  ", font, Size.Empty, TextFormatFlags.NoPadding).Width;
        int tagLen = isError ? "ERROR:".Length : isWarn ? "WARNING:".Length : 0;
        if (tagLen > 0 && row.Text.Length > tagLen)
        {
            var tag = row.Text.Substring(0, tagLen);
            TextRenderer.DrawText(g, tag, font,
                new Rectangle(bodyX, e.Bounds.Y, e.Bounds.Width - bodyX - 2, e.Bounds.Height),
                isError ? Palette.Bad : Palette.Gold, flags);
            int tagW = TextRenderer.MeasureText(g, tag, font, Size.Empty, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(g, row.Text.Substring(tagLen), font,
                new Rectangle(bodyX + tagW, e.Bounds.Y, e.Bounds.Width - bodyX - tagW - 2, e.Bounds.Height),
                Palette.ConsoleText, flags);
        }
        else
        {
            TextRenderer.DrawText(g, row.Text, font,
                new Rectangle(bodyX, e.Bounds.Y, e.Bounds.Width - bodyX - 2, e.Bounds.Height),
                Palette.ConsoleText, flags);
        }
    }

    // One quiet check per launch against the version note on the DayLink
    // site — the same check the Mac app runs. A newer build shows one
    // link line under the header; anything else is one log line.
    private async Task CheckForUpdateAsync()
    {
        // Preview builds skip the release-channel check, same as
        // the Mac app: at 0.9 the check would offer the channel's
        // 1.0 as an "update" to a build that is deliberately ahead
        // of it in development and behind it in number.
        if (Edition == "Preview")
        {
            FormLog("Update check skipped — Preview build.");
            return;
        }
        var current = VersionText();
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"DayLink {current}");
            var json = await http.GetStringAsync("https://daylink.brockbrown.org/version.json");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var latest = root.GetProperty("version").GetString() ?? "";
            if (root.TryGetProperty("url", out var u) && u.GetString() is { Length: > 0 } url)
            {
                // Same rule as the Mac app: the destination is checked before
                // it is ever opened — https only, and only the DayLink site
                // or the Payhip store. Anything else is ignored, and logged.
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
                    (uri.Host == "daylink.brockbrown.org" || uri.Host == "getdaylink.com" || uri.Host == "www.getdaylink.com" || uri.Host == "payhip.com" || uri.Host.EndsWith(".payhip.com")))
                    _updateUrl = url;
                else
                    FormLog($"Update check: the update note named an unexpected address ({url}); ignoring it.");
            }
            if (IsNewer(latest, current))
            {
                _updateVersion = latest;
                FormLog($"Update check: DayLink {latest} is available (you run {current}).");
                Ui(() =>
                {
                    _updateBanner.Text = $"DayLink {latest} is available — get the update";
                    _updateBanner.Visible = true;
                });
            }
            else FormLog($"Update check: DayLink is up to date (version {current}).");
        }
        catch
        {
            FormLog("Update check: could not reach the update server; will try again next launch.");
        }
    }

    private static bool IsNewer(string candidate, string current)
    {
        int[] Parts(string s) => s.Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        var a = Parts(candidate); var b = Parts(current);
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            int x = i < a.Length ? a[i] : 0, y = i < b.Length ? b[i] : 0;
            if (x != y) return x > y;
        }
        return false;
    }

    // Last session's settings (source, sim name, frame rate), kept in a
    // plain key=value file next to the logs. A convenience only: any
    // failure just falls back to the defaults.
    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DayLink", "settings.txt");

    private void LoadSettings()
    {
        _loadingSettings = true;
        try
        {
            if (File.Exists(SettingsPath))
            {
                foreach (var line in File.ReadAllLines(SettingsPath))
                {
                    var kv = line.Split('=', 2);
                    if (kv.Length != 2) continue;
                    switch (kv[0])
                    {
                        case "fps":
                            if (int.TryParse(kv[1], out var i) && i >= 0 && i <= 2)
                            {
                                if (i == 0) _fps60.Checked = true;
                                else if (i == 2) _fps120.Checked = true;
                                else _fps100.Checked = true;
                                _hasSavedFps = true;
                            }
                            break;
                        case "appMode":
                            if (kv[1] == "1") SetAppMode(true);
                            break;
                        case "appName":
                            // Candidate only: RefreshDetectedApps
                            // selects the saved pick when that window
                            // is actually open, and not before. The
                            // box never carries a window that is not
                            // running (Dec 9, 2026).
                            if (kv[1].Length > 0) _savedAppName = kv[1];
                            break;
                        case "analyticsId":
                            if (kv[1].Length > 0) _analyticsId = kv[1];
                            break;
                    }
                }
            }
        }
        catch { /* defaults are fine */ }
        _loadingSettings = false;
        // No forced pick (Dec 9, 2026): nothing is seeded or
        // pre-selected here — the old code invented "Uncrashed"
        // and selected it even when it was not running. The
        // picker holds only windows that are actually open, over
        // its "Choose window" resting state. One rescan now that
        // the saved pick is known, so the restore above can land.
        if (_appMode) RefreshDetectedApps();
    }

    private void SaveSettings()
    {
        if (_loadingSettings) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllLines(SettingsPath, new[]
            {
                $"fps={FpsIndex()}",
                $"appMode={(_appMode ? 1 : 0)}",
                $"appName={SelectedAppName()}",
                $"analyticsId={_analyticsId ?? ""}",
            });
        }
        catch { /* convenience only */ }
    }

    // One-glance support summary for the Copy diagnostics button: the
    // session header facts (version, firmware, settings) plus the last
    // stats — the same composition as the Mac app's Copy diagnostics.
    // L7: the composed text goes through the engine's redaction
    // before it reaches the clipboard (home path → "~", serial →
    // "goggles-…XY"), and the session ID line (L6) ties the paste
    // to its session log — the Mac's §12 rule, same as the WinUI.
    private string DiagnosticsText() =>
        SessionLog.RedactForExport(
            $"DayLink {VersionText()} {Edition} · {Environment.OSVersion.VersionString}\r\n" +
            $"Goggles firmware: {_engine.Firmware ?? "not detected yet"} · Serial: {_engine.Serial ?? "-"}\r\n" +
            $"Settings: source {(_appMode ? $"app window ({SelectedAppName()})" : "full screen")}, {SelectedFps()} fps, {SelectedFps() * 2 / 5} Mbit/s, display {_displayHz} Hz\r\n" +
            $"Last stats: shown {_statShown.Text}, unique {_statUnique.Text}, round trip {_statRtt.Text}, decode {_statDecode.Text}, queue {_statQueue.Text}\r\n" +
            $"Update: {(_updateVersion != null ? $"DayLink {_updateVersion} available" : "none seen at last check")}\r\n" +
            $"Session: {_sessionLog.SessionId}\r\n" +
            $"Session log: {_sessionLog.FilePath}",
            _engine.Serial);

    // Speak up when App Window mode names a sim that is not running, instead
    // of letting Connect fail quietly. Uses the most recent scan.
    private void UpdateSimHint()
    {
        var name = SelectedAppName();
        bool running = name.Length > 0 && _lastWindows.Any(w =>
            w.Title.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            w.Proc.Equals(name, StringComparison.OrdinalIgnoreCase));
        _simHint.Text = _appMode && name.Length == 0
            ? "Choose a window to send, then tap Connect."
            : _appMode && name.Length > 0 && _lastWindows.Count > 0 && !running
            ? $"{name} isn't running right now — open it before you connect, or pick it from the running apps list."
            : "";
    }

    // Hold off display and system sleep while streaming; a sleep mid-flight
    // kills the stream. Driven from RefreshUi on every state change.
    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private void UpdateAwakeHold()
    {
        bool streaming = _engine.State == EngineState.Streaming;
        if (streaming == _awakeHeld) return;
        _awakeHeld = streaming;
        const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001, ES_DISPLAY_REQUIRED = 0x00000002;
        SetThreadExecutionState(streaming ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED : ES_CONTINUOUS);
    }

    private string SelectedAppName()
    {
        var s = _appsBox.SelectedItem?.ToString() ?? "";
        return s == ChooseWindowPrompt ? "" : s;
    }

    private int SelectedFps() => _fps60.Checked ? 60 : _fps120.Checked ? 120 : 100;

    // The settings-file index for the segmented control, in the same
    // 0/1/2 = 60/100/120 shape the old ComboBox wrote.
    private int FpsIndex() => _fps60.Checked ? 0 : _fps120.Checked ? 2 : 1;

    private static readonly string[] KnownSims =
        { "Uncrashed", "Liftoff", "Velocidrone", "DRL Simulator", "FPV.SkyDive", "TRYP FPV", "FPV Kamikaze Drone" };

    // On-demand scan only (no polling): one-tap sources from running apps.
    // gdigrab captures by window title, so a chip fills the box with the
    // sim's real window title.
    private void RefreshDetectedApps()
    {
        var windows = new List<(string Proc, string Title)>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.MainWindowHandle == IntPtr.Zero) continue;
                var title = proc.MainWindowTitle;
                if (!string.IsNullOrWhiteSpace(title)) windows.Add((proc.ProcessName, title));
            }
            catch { /* process exited mid-scan */ }
            finally { proc.Dispose(); }
        }
        // The box lists only windows that are actually open, over
        // the "Choose window" resting state (Dec 9, 2026). A pick
        // survives the rescan only while its window is still open;
        // the saved pick is restored on the same condition. A
        // closed app leaves the list and the box falls back to the
        // prompt — nothing is ever added or pre-selected for a
        // window that is not running.
        var keep = SelectedAppName();
        if (keep.Length == 0) keep = _savedAppName;
        _appsBox.Items.Clear();
        _appsBox.Items.Add(ChooseWindowPrompt);
        foreach (var w in windows.OrderBy(w => w.Title)) _appsBox.Items.Add(w.Title);
        if (keep.Length > 0 && _appsBox.Items.Contains(keep)) _appsBox.SelectedItem = keep;
        else _appsBox.SelectedIndex = 0;
        _simRow.Controls.Clear();
        _lastWindows = windows;
        UpdateSimHint();
        var sims = windows.Where(w => KnownSims.Any(s =>
            w.Proc.Equals(s, StringComparison.OrdinalIgnoreCase) ||
            w.Title.StartsWith(s, StringComparison.OrdinalIgnoreCase))).ToList();
        if (sims.Count == 0) return;
        _simRow.Controls.Add(new Label { Text = "Detected sims:", ForeColor = Muted, BackColor = Card, AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        foreach (var w in sims)
        {
            var b = FlatButton(Palette.TileOff, Color.White, Palette.PanelBorder);
            b.Text = w.Proc;
            b.AutoSize = true;
            b.Padding = new Padding(8, 2, 8, 2);
            b.Margin = new Padding(0, 3, 6, 3);
            var title = w.Title;
            b.Click += (_, _) =>
            {
                var idx = _appsBox.Items.IndexOf(title);
                if (idx >= 0) _appsBox.SelectedIndex = idx;
            };
            _simRow.Controls.Add(b);
        }
    }

    private Control BuildStats()
    {
        var p = new TableLayoutPanel
        {
            BackColor = Bg,
            Margin = new Padding(0, 0, 0, 10),
            ColumnCount = 5,
            RowCount = 1,
            Dock = DockStyle.Fill,
        };
        for (int i = 0; i < 5; i++) p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        p.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
        // The Mac's five tiles, in the Mac's order, each with the
        // Mac's small icon beside its caption (visual parity fix):
        // gauge, sparkles, swap arrows, chip, tray — Segoe UI Symbol
        // glyphs, the same standard font the status glyph uses (the
        // Segoe MDL2 codepoints for several of these are not stable
        // across Windows builds; these glyphs are). Unique is the
        // encoder's new-frame rate (ffmpeg's dup counter differenced
        // against sent AUs — see the note at _statUnique in the field
        // block); it stands at "—" like the others do when idle, and
        // until the first honest interval has been sampled.
        var tiles = new (string Cap, string Glyph, Label Val)[]
        {
            ("Shown", "⏱", _statShown), ("Unique", "✦", _statUnique), ("Round trip", "⇄", _statRtt), ("Decode", "⚙", _statDecode), ("Queue", "☰", _statQueue),
        };
        for (int i = 0; i < tiles.Length; i++)
        {
            var tile = new Panel { BackColor = Card, Dock = DockStyle.Fill, Margin = new Padding(0, 0, i < 4 ? 12 : 0, 0) };
            tiles[i].Val.Text = "—";
            tiles[i].Val.Font = new Font("Consolas", 14, FontStyle.Bold);
            tiles[i].Val.ForeColor = Color.White;
            tiles[i].Val.BackColor = Card;
            tiles[i].Val.TextAlign = ContentAlignment.MiddleCenter;
            tiles[i].Val.Dock = DockStyle.Fill;
            tile.Controls.Add(tiles[i].Val);
            // The caption row: icon + caption centered as a group —
            // a one-row table whose two Percent columns split the
            // leftover space equally on either side of the pair.
            var head = new TableLayoutPanel { BackColor = Card, ColumnCount = 4, RowCount = 1, Dock = DockStyle.Top, Height = 30, Margin = new Padding(0), Padding = new Padding(0) };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            head.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var iconL = new Label
            {
                Text = tiles[i].Glyph, ForeColor = Muted, BackColor = Card, Font = new Font("Segoe UI Symbol", 10),
                AutoSize = true, Margin = new Padding(0, 6, 4, 0),
            };
            var capL = new Label
            {
                Text = tiles[i].Cap, ForeColor = Muted, BackColor = Card, Font = new Font("Segoe UI", 9),
                AutoSize = true, Margin = new Padding(0, 7, 0, 0),
            };
            head.Controls.Add(iconL, 1, 0);
            head.Controls.Add(capL, 2, 0);
            tile.Controls.Add(head);
            p.Controls.Add(tile, i, 0);
        }
        return p;
    }

    // The session log card — the console (SPEC §5): title at the left
    // of the header row; at the right, the line count as a micro-label
    // with Clear beside it and the Copy icon button beside Clear, per
    // the approved mockup. The list below is owner-drawn (timestamp
    // prefixes, severity tags — see DrawLogRow) inside a hairline
    // frame, and the footer — Saved-as line plus Copy diagnostics and
    // Open log folder — sits inside the card at its bottom, as on the
    // Mac. Construction (visual parity fix): the title is at a fixed
    // position, the header cluster is right-anchored (the count grows
    // leftward as it climbs), the list is anchored on all four sides
    // so it alone flexes when the window resizes, and the footer is a
    // bottom-anchored strip of the card with its buttons
    // right-anchored inside it.
    private Control BuildLog()
    {
        var p = new Panel
        {
            BackColor = Card,
            Margin = new Padding(0, 0, 0, 10),
            Dock = DockStyle.Fill,
            Size = new Size(848, 349),
        };
        var cap = new Label { Text = "Session log", Font = new Font("Segoe UI", 12, FontStyle.Bold), ForeColor = Color.White, BackColor = Card, AutoSize = true, Location = new Point(12, 10) };
        p.Controls.Add(cap);

        // Header cluster, right-anchored at the card's inner right
        // edge (836 at the default width): Copy (icon, 30 wide) at
        // the far right, Clear (58) left of it, the count left of
        // Clear with its right edge at 734.
        _copyLog.Text = "\uE8C8"; // MDL2 Copy glyph
        _copyLog.Font = new Font("Segoe MDL2 Assets", 10);
        _copyLog.FlatStyle = FlatStyle.Flat;
        _copyLog.BackColor = Palette.GhostFill;
        _copyLog.ForeColor = AccentText;
        _copyLog.FlatAppearance.BorderColor = Palette.PanelBorder;
        _copyLog.FlatAppearance.BorderSize = 1;
        _copyLog.Size = new Size(30, 24);
        _copyLog.Location = new Point(806, 9);
        _copyLog.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _copyLog.Click += (_, _) =>
        {
            // Copy (SPEC §5): the console's held lines, with their
            // HH:mm:ss prefixes — distinct from Copy diagnostics in
            // the footer, which keeps its shipped meaning.
            try
            {
                var sb = new StringBuilder();
                foreach (var item in _log.Items)
                {
                    var r = (LogRow)item;
                    sb.AppendLine($"{r.Time:HH:mm:ss} {r.Text}");
                }
                if (sb.Length > 0) Clipboard.SetText(sb.ToString());
            }
            catch { /* a busy clipboard is not worth surfacing */ }
        };
        p.Controls.Add(_copyLog);
        _clearLog.Text = "Clear";
        _clearLog.Font = new Font("Segoe UI", 9);
        _clearLog.FlatStyle = FlatStyle.Flat;
        _clearLog.BackColor = Palette.GhostFill;
        _clearLog.ForeColor = Color.White;
        _clearLog.FlatAppearance.BorderColor = Palette.PanelBorder;
        _clearLog.FlatAppearance.BorderSize = 1;
        _clearLog.Size = new Size(58, 24);
        _clearLog.Location = new Point(742, 9);
        _clearLog.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _clearLog.Click += (_, _) =>
        {
            // Clear (SPEC §5): empties the console view only — the
            // session log file is untouched — and the clear itself is
            // written through the log stream, so the file records it
            // and the console is never silently empty.
            _log.Items.Clear();
            FormLog("Console cleared — the session log file still holds the full session.");
        };
        p.Controls.Add(_clearLog);
        var tip = new ToolTip();
        tip.SetToolTip(_copyLog, "Copy the log lines");
        tip.SetToolTip(_clearLog, "Clear the on-screen log — the file keeps everything");

        _logCount.Text = "0 LINES";
        _logCount.Font = new Font("Consolas", 9);
        _logCount.ForeColor = Palette.MicroLabel;
        _logCount.BackColor = Card;
        _logCount.AutoSize = true;
        _logCount.Location = new Point(734 - _logCount.GetPreferredSize(Size.Empty).Width, 14);
        _logCount.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        p.Controls.Add(_logCount);

        // The console well: the darkest surface in the window
        // (console-well #0B1526, SPEC §5), framed by a 1px hairline
        // panel the list fills exactly — same footprint as the old
        // bordered list (12,42 at 824x261).
        var wellFrame = new Panel
        {
            BackColor = Palette.Hairline,
            Padding = new Padding(1),
            Location = new Point(11, 41),
            Size = new Size(826, 263),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
        };
        _log.BackColor = Palette.LogBg;
        _log.ForeColor = Palette.ConsoleText;
        _log.BorderStyle = BorderStyle.None;
        _log.Font = new Font("Consolas", 9);
        _log.DrawMode = DrawMode.OwnerDrawFixed;
        _log.ItemHeight = 15;
        _log.IntegralHeight = false;
        _log.Dock = DockStyle.Fill;
        _log.DrawItem += DrawLogRow;
        wellFrame.Controls.Add(_log);
        p.Controls.Add(wellFrame);

        var foot = new Panel { BackColor = Card, Location = new Point(0, 303), Size = new Size(848, 46), Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
        _logPath.Text = $"Saved as {Path.GetFileName(_sessionLog.FilePath)} in {_sessionLog.FolderPath}";
        _logPath.ForeColor = Palette.TextFaint; // the console footer line is text-faint (SPEC §5)
        _logPath.BackColor = Card;
        _logPath.AutoSize = true;
        _logPath.MaximumSize = new Size(566, 0);
        _logPath.Location = new Point(12, 5);
        foot.Controls.Add(_logPath);
        var copyDiag = FlatButton(Palette.GhostFill, AccentText, Palette.PanelBorder);
        copyDiag.Text = "Copy diagnostics";
        copyDiag.Size = new Size(124, 30);
        copyDiag.Location = new Point(586, 8);
        copyDiag.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        copyDiag.Click += (_, _) => { try { Clipboard.SetText(DiagnosticsText()); } catch { /* a busy clipboard is not worth surfacing */ } };
        foot.Controls.Add(copyDiag);
        var openLogs = FlatButton(Palette.GhostFill, AccentText, Palette.PanelBorder);
        openLogs.Text = "Open log folder";
        openLogs.Size = new Size(118, 30);
        openLogs.Location = new Point(718, 8);
        openLogs.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        openLogs.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("explorer.exe", _sessionLog.FolderPath) { UseShellExecute = true }); } catch { /* a failed Explorer open is not worth surfacing */ } };
        foot.Controls.Add(openLogs);
        p.Controls.Add(foot);
        return p;
    }

    // Beta cutoff (owner, Dec 5, 2026): while DayLink is in beta,
    // these builds stop working on January 1, 2027 and point the
    // user at the website for the current version. RefreshUi applies
    // it on every state change and the Connect handler checks it
    // again, so a window left open across the cutoff cannot start a
    // new stream; a stream already running is left to finish.
    private static readonly DateTime BetaEnd = new(2027, 1, 1);
    // A5: the Mac's edition guard (dayLinkBetaExpired) — the
    // cutoff applies to Preview builds only.
    private static bool BetaExpired => Edition == "Preview" && DateTime.Now >= BetaEnd;

    private void ApplyBetaEnded()
    {
        _heroTitle.Text = "This beta build has ended. Get the current version at getdaylink.com.";
        _updateUrl = "https://getdaylink.com";
        _updateBanner.Text = "The DayLink beta ended on January 1, 2027 — get the current version at getdaylink.com";
        // The ended banner takes the gold treatment (SPEC §6): the
        // surface is already the card token; its action reads in gold
        // in place of the old system orange.
        _updateBanner.LinkColor = Palette.Gold;
        _updateBanner.Visible = true;
        _connect.Enabled = false;
    }

    private void EnsureAnalyticsId()
    {
        if (!string.IsNullOrEmpty(_analyticsId)) return;
        _analyticsId = Guid.NewGuid().ToString("N");
        SaveSettings();
    }

    private void GaEvent(string name)
    {
        if (GaSecret.Value.Length == 0 || _analyticsId is not { Length: > 0 } id) return;
        var pars = new Dictionary<string, object>
        {
            ["platform"] = "windows",
            ["version"] = VersionText(),
            ["edition"] = Edition,
            ["session_id"] = _gaSessionId,
            ["engagement_time_msec"] = 1,
        };
        var body = new
        {
            client_id = id,
            events = new[]
            {
                new
                {
                    name,
                    @params = pars,
                },
            },
        };
        _ = Task.Run(async () =>
        {
            try
            {
                var url = $"https://www.google-analytics.com/mp/collect?measurement_id={GaMeasurementId}&api_secret={GaSecret.Value}";
                using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                using var resp = await GaHttp.PostAsync(url, content);
            }
            catch { /* analytics never surfaces an error */ }
        });
    }

    private void RefreshUi()
    {
        var s = _engine.State;
        // sessionLive (the Mac rule): a Connect that reaches the bridge
        // means the goggles are in a live modded session; the flag then
        // survives Stop and clears only when a reboot back to stock is
        // confirmed — the engine lands in Disconnected from Rebooting
        // only on that path (a failed reboot lands in Failed instead).
        if (s is EngineState.Connecting or EngineState.Streaming) _sessionLive = true;
        if (s == EngineState.Streaming && _prevState != EngineState.Streaming) GaEvent("stream_start");
        if (_prevState == EngineState.Rebooting && s == EngineState.Disconnected) _sessionLive = false;
        _prevState = s;

        // S2: the Mac's seven pill words (LinkStatus in
        // GogglesLinkApp.swift) mapped from the engine's eight
        // states — the Mac reads .connecting through the adb and
        // mods phases ("Checking whether the goggles are in adb
        // mode", "Found your goggles — continuing setup"), flips
        // to .needReplug only for the wait-for-the-goggles step,
        // and sets .starting when the stream itself launches.
        _pillText.Text = s switch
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
        // Status colors are the spec's functional set (§2.5, §6):
        // streaming green (the website's own), failed the site's bad
        // red, every in-progress state gold — the brand's progress
        // color, replacing the old system orange — and disconnected
        // quiet in text-faint.
        _pillDot.ForeColor = s switch
        {
            EngineState.Streaming => Palette.Good,
            EngineState.Failed => Palette.Bad,
            EngineState.Disconnected => Palette.TextFaint,
            _ => Palette.Gold,
        };
        _statusGlyph.Text = s switch
        {
            EngineState.Streaming => "▶",
            EngineState.Failed => "⚠",
            EngineState.Rebooting => "⏻",
            EngineState.Disconnected => "○",
            _ => "…",
        };
        _statusGlyph.ForeColor = s switch
        {
            EngineState.Streaming => Palette.Good,
            EngineState.Failed => Palette.Bad,
            EngineState.Disconnected => Palette.TextFaint,
            _ => Palette.Gold,
        };
        // The headline is the engine's one-line detail, as on the Mac —
        // disconnected it reads "Goggles not connected. Plug in, power
        // on, tap Connect." The firmware verdict the old card showed in
        // its own row is the engine's business now: it is enforced at
        // Connect and its outcome lands in the detail and the log.
        _heroTitle.Text = _engine.Detail;
        _warning.Visible = _engine.BridgeWarning;
        bool busy = s is EngineState.EnablingAdb or EngineState.WaitingReplug or EngineState.StartingMods or EngineState.Connecting or EngineState.Rebooting;
        // App Window mode needs a real pick: while the box shows
        // only its "Choose window" resting state, Connect stays
        // disabled rather than aiming the stream at a window that
        // does not exist (Dec 9, 2026).
        _connect.Enabled = (s is EngineState.Disconnected or EngineState.Failed)
            && (!_appMode || SelectedAppName().Length > 0);
        _stop.Enabled = s == EngineState.Streaming || busy;
        // P7: the frame-rate choice is read at Connect and must
        // not move mid-flight — the Mac's picker disables while
        // the stream is starting or streaming, and nowhere else.
        _fps60.Enabled = _fps100.Enabled = _fps120.Enabled =
            s is not (EngineState.Connecting or EngineState.Streaming);
        if (BetaExpired) ApplyBetaEnded();
        UpdateAwakeHold();
    }

    private bool _shutdownDone;

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        // Quit is a full engine shutdown from ANY state (Dec 9,
        // 2026, Windows audit Finding 4): the old handler stopped
        // only Streaming/Connecting sessions, so closing during
        // setup left toolya working on the goggles with the app
        // gone, and being async void it let the process exit before
        // the cleanup it did start had finished. Now the first
        // close is deferred until ShutdownAsync has torn the
        // session down (it cancels an in-flight Connect, kills its
        // tool processes, stops the bridge and the adb server);
        // the second close, below, is the real one. The job object
        // in ToolRunner covers what no handler can: force-quit.
        if (!_shutdownDone)
        {
            e.Cancel = true;
            try { await _engine.ShutdownAsync(); } catch { }
            _shutdownDone = true;
            Close();
            return;
        }
        base.OnFormClosing(e);
    }
}
