using System.Diagnostics;
using System.Reflection;
using DayLink.Windows.Engine;

namespace DayLink.Windows;

/// <summary>
/// About dialog, opened from the small About button at the top right of
/// the header — the Windows twin of the Mac app's About sheet: logo
/// header, gold Preview note, the open source acknowledgments, and a
/// Troubleshooting section holding Disconnect &amp; Reboot (the Mac app
/// moved it here from the main window on Dec 3, 2026; the main window's
/// action row is Connect + Stop only). Traditional flat styling, like
/// the main window: standard controls, opaque colors. Since the Dec 9,
/// 2026 GUI redesign (design/gui-redesign/SPEC.md §7) the dialog takes
/// the same surface and accent tokens as the main window, with no
/// layout change, so the app reads as one shell.
///
/// toolya's NOTICE file requires its attribution line to be preserved
/// (AGPL section 7(b)), so that line is the link text on the toolya row.
/// </summary>
public sealed class AboutForm : Form
{
    private static readonly Color Muted = Palette.Muted;
    private static readonly Color LinkBlue = Palette.AccentBright;
    private static readonly Color Surface = Palette.SurfaceCard;

    private readonly GogglesEngine _engine;
    private readonly Func<bool> _sessionLive;
    private readonly Button _rebootBtn = new();

    public AboutForm(GogglesEngine engine, Func<bool> sessionLive)
    {
        _engine = engine;
        _sessionLive = sessionLive;

        Text = "About DayLink";
        ClientSize = new Size(520, 736);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = Surface;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10);

        var logo = new PictureBox { Width = 44, Height = 44, SizeMode = PictureBoxSizeMode.Zoom, Left = 20, Top = 18, BackColor = Surface };
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("DayLink.Windows.assets.DayOneJourneysLogo.png"))
            if (s != null) logo.Image = Image.FromStream(s);
        Controls.Add(logo);

        Controls.Add(new Label { Text = "DayLink", Font = new Font("Segoe UI", 15, FontStyle.Bold), AutoSize = true, Left = 74, Top = 16, BackColor = Surface });
        Controls.Add(new Label
        {
            Text = $"Version {VersionText()} Preview · A DayOneJourneys project",
            ForeColor = Muted, AutoSize = true, Left = 76, Top = 46, BackColor = Surface,
        });
        Controls.Add(new Label
        {
            Text = "Weather grounds the flight. It does not have to ground you.",
            Font = new Font("Segoe UI", 10, FontStyle.Italic), AutoSize = true, Left = 20, Top = 82, BackColor = Surface,
        });
        Controls.Add(new Label
        {
            Text = "Preview edition — still in testing, not a commercial release.",
            ForeColor = Palette.Gold, AutoSize = true, Left = 20, Top = 108, BackColor = Surface,
        });

        Controls.Add(new Label { Text = "Open Source Acknowledgments", Font = new Font("Segoe UI", 11, FontStyle.Bold), AutoSize = true, Left = 20, Top = 140, BackColor = Surface });
        Controls.Add(new Label
        {
            Text = "DayLink's streaming solution comes from dji-goggles3-pc-display by suhocki — his Mac sender is the foundation DayLink builds on directly — together with the goggles-side projects below. We are grateful to their developers.",
            ForeColor = Muted, AutoSize = true, MaximumSize = new Size(480, 0), Left = 20, Top = 168, BackColor = Surface,
        });

        AddRow(224, "dji-goggles3-pc-display", "Created by suhocki · MIT", "Project", "https://github.com/suhocki/dji-goggles3-pc-display");
        AddRow(270, "natartos", "© grom-labs · AGPL-3.0", "Source", "https://github.com/grom-labs/natartos");
        AddRow(316, "Eyepiece bridge", "© zuim · AGPL-3.0", "Source", "https://github.com/grom-labs/natartos");
        AddRow(362, "toolya", "© grom-labs · AGPL-3.0", "toolya — https://toolya.dev", "https://toolya.dev");
        AddRow(408, "adb — Android Debug Bridge", "© Google LLC · Android Open Source Project", "Android tools", "https://developer.android.com/tools/adb");

        Controls.Add(new Label
        {
            Text = "Full license texts ship inside the app; the StreamCore source is available as described in the app's source availability note.",
            ForeColor = Muted, AutoSize = true, MaximumSize = new Size(480, 0), Left = 20, Top = 462, BackColor = Surface,
        });
        Controls.Add(new Label
        {
            Text = "DayLink is an independent product and is not affiliated with or endorsed by DJI.",
            ForeColor = Muted, AutoSize = true, MaximumSize = new Size(480, 0), Left = 20, Top = 506, BackColor = Surface,
        });

        // Troubleshooting — the Mac About sheet's home for Disconnect &
        // Reboot since Dec 3, 2026. Same explanation, same button text,
        // same availability rule: enabled while the goggles are in a
        // live modded session (even after Stop), disabled while the
        // engine is mid-transition, gone once a reboot to stock is
        // confirmed (the sessionLive flag lives in MainForm, which
        // tracks it from engine state changes).
        Controls.Add(new Panel { BackColor = Palette.Hairline, Left = 20, Top = 548, Width = 480, Height = 1 });
        Controls.Add(new Label { Text = "Troubleshooting", Font = new Font("Segoe UI", 11, FontStyle.Bold), AutoSize = true, Left = 20, Top = 560, BackColor = Surface });
        Controls.Add(new Label
        {
            Text = "Disconnect & Reboot stops the stream and reboots the goggles back to stock (mods off). The next Connect turns adb and the mods back on.",
            ForeColor = Muted, AutoSize = true, MaximumSize = new Size(480, 0), Left = 20, Top = 586, BackColor = Surface,
        });
        _rebootBtn.Text = "Disconnect & Reboot the goggles";
        _rebootBtn.FlatStyle = FlatStyle.Flat;
        _rebootBtn.BackColor = Palette.GhostFill;
        _rebootBtn.ForeColor = Palette.Bad;
        _rebootBtn.Font = new Font("Segoe UI", 10);
        _rebootBtn.Size = new Size(252, 32);
        _rebootBtn.Left = 20;
        _rebootBtn.Top = 642;
        _rebootBtn.FlatAppearance.BorderColor = Palette.Bad;
        _rebootBtn.FlatAppearance.BorderSize = 1;
        _rebootBtn.Click += async (_, _) =>
        {
            _rebootBtn.Enabled = false; // no double-send while it works
            await _engine.DisconnectAndRebootAsync();
            UpdateRebootButton();
        };
        Controls.Add(_rebootBtn);

        // Close carries the Connect gradient (SPEC §7: the same
        // accent tokens as the main window).
        var close = new GradientButton { Text = "Close", Size = new Size(90, 32), Left = 410, Top = 690 };
        close.Click += (_, _) => Close();
        Controls.Add(close);
        AcceptButton = close;
        CancelButton = close;

        _engine.StateChanged += OnEngineStateChanged;
        FormClosed += (_, _) => _engine.StateChanged -= OnEngineStateChanged;
        UpdateRebootButton();
    }

    private void OnEngineStateChanged()
    {
        if (InvokeRequired) { BeginInvoke(UpdateRebootButton); return; }
        UpdateRebootButton();
    }

    private void UpdateRebootButton()
    {
        var s = _engine.State;
        bool busy = s is EngineState.EnablingAdb or EngineState.WaitingReplug
            or EngineState.StartingMods or EngineState.Connecting or EngineState.Rebooting;
        _rebootBtn.Enabled = _sessionLive() && !busy;
    }

    private void AddRow(int top, string name, string credit, string linkText, string url)
    {
        Controls.Add(new Label { Text = name, Font = new Font("Segoe UI", 10, FontStyle.Bold), AutoSize = true, Left = 20, Top = top, BackColor = Surface });
        Controls.Add(new Label { Text = credit, ForeColor = Muted, AutoSize = true, Left = 20, Top = top + 20, BackColor = Surface });
        var link = new LinkLabel
        {
            Text = linkText, AutoSize = true, LinkColor = LinkBlue, ActiveLinkColor = LinkBlue, VisitedLinkColor = LinkBlue,
            BackColor = Surface,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        link.Left = ClientSize.Width - link.Width - 20;
        link.Top = top + 2;
        link.LinkClicked += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { /* a browser that will not open is not worth an error dialog */ }
        };
        Controls.Add(link);
    }

    private static string VersionText() =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.9";
}
