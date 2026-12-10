using System.Drawing.Drawing2D;

namespace DayLink.Windows;

/// <summary>
/// The DayLink palette and the two painted controls of the Dec 9, 2026
/// GUI redesign (design/gui-redesign/SPEC.md, approved by Brock).
///
/// Tokens come from the getdaylink.com stylesheets — the website is
/// the source of truth. Exactly two accent families: the logo's yellow
/// (gold #E8A33D and its site shades) and the logo's blue (#2C5FA3 /
/// #00345C). The mockup's cyan is not brand and appears nowhere. The
/// dark neutrals (backdrop, the charcoal surface steps) are the spec's
/// flagged NEW values: the site is a light theme and has no dark
/// surfaces to borrow. Derived tokens are a site color blended at the
/// spec's stated opacity over the surface it sits on — no new hues.
///
/// WinForms has no backdrop blur, so Windows approximates the Mac's
/// glass with opaque charcoal panels on a flat black form (SPEC.md
/// §7). Everything is still standard controls with flat colors, with
/// exactly two exceptions the spec mandates: the Connect button's
/// blue-to-navy gradient (GradientButton) and the selected tile's
/// pre-rendered gold glow (GlowCardPanel). The Dec 4, 2026 lesson
/// stands for everything else — the old fully painted skin smeared
/// on resize; these two paint only their own small surfaces and
/// repaint cleanly.
/// </summary>
internal static class Palette
{
    // Surfaces (SPEC §2.4; the four neutrals are the flagged NEW values)
    public static readonly Color Backdrop = Color.FromArgb(0, 0, 0);
    public static readonly Color SurfaceCard = Color.FromArgb(16, 16, 19);       // #101013
    public static readonly Color SurfaceRaised = Color.FromArgb(23, 23, 27);     // #17171B
    public static readonly Color SurfaceDisabled = Color.FromArgb(12, 12, 14);   // #0C0C0E
    public static readonly Color ConsoleWell = Color.FromArgb(11, 21, 38);       // #0B1526, site home.css

    // Yellow family (site.css --gold and its shades)
    public static readonly Color Gold = Color.FromArgb(232, 163, 61);            // #E8A33D
    public static readonly Color GoldDeep = Color.FromArgb(209, 143, 36);       // #D18F24
    public static readonly Color GoldTint = Color.FromArgb(251, 240, 220);       // #FBF0DC
    // The selected tile's 2px core stroke: gold at 90% over surface-card (SPEC §2.3).
    public static readonly Color GoldStroke = Color.FromArgb(210, 148, 57);

    // Blue family (site.css --blue / --navy / --navy-soft, home.css --navy-label)
    public static readonly Color Blue = Color.FromArgb(44, 95, 163);             // #2C5FA3
    public static readonly Color Navy = Color.FromArgb(0, 52, 92);               // #00345C
    public static readonly Color NavySoft = Color.FromArgb(220, 232, 242);       // #DCE8F2
    public static readonly Color NavyLabel = Color.FromArgb(185, 207, 228);      // #B9CFE4

    // Hairlines and text (derived: site color at the SPEC §2.4 opacity,
    // blended over surface-card; the console pair over console-well)
    public static readonly Color Hairline = Color.FromArgb(45, 46, 50);          // navy-soft @14%
    public static readonly Color HairlineTop = Color.FromArgb(73, 76, 81);       // navy-soft @28%
    public static readonly Color TextSecondary = Color.FromArgb(134, 150, 165);  // navy-label @70%
    public static readonly Color TextFaint = Color.FromArgb(92, 102, 113);       // navy-label @45%
    public static readonly Color MicroLabel = Color.FromArgb(109, 121, 134);     // navy-label @55%
    public static readonly Color ConsoleText = Color.FromArgb(218, 220, 222);    // white @85% over the well
    public static readonly Color ConsoleFaint = Color.FromArgb(89, 105, 124);    // navy-label @45% over the well

    // Status colors — functional only, also the site's (buy.css --good / --bad)
    public static readonly Color Good = Color.FromArgb(30, 125, 70);             // #1E7D46
    public static readonly Color Bad = Color.FromArgb(179, 56, 46);              // #B3382E

    // The selected tile's fill: the next tonal step above surface-raised
    // (elevation by tone, SPEC §1). The unselected tile is surface-raised.
    public static readonly Color TileOn = Color.FromArgb(33, 33, 37);

    public static Color Blend(Color a, Color b, double t) => Color.FromArgb(
        (int)Math.Round(a.R + (b.R - a.R) * t),
        (int)Math.Round(a.G + (b.G - a.G) * t),
        (int)Math.Round(a.B + (b.B - a.B) * t));

    // Legacy names the forms were built against, retuned to the tokens
    // above so every existing call site lands on the new surfaces.
    public static readonly Color NavyFallback = Backdrop;
    public static readonly Color Panel = SurfaceCard;
    public static readonly Color PanelBorder = Hairline;
    public static readonly Color Accent = Blue;
    public static readonly Color AccentBright = NavyLabel;
    public static readonly Color AccentText = NavyLabel;
    public static readonly Color Muted = TextSecondary;
    public static readonly Color Faint = TextFaint;
    public static readonly Color Warn = Gold;   // in-progress / warning signal is gold now (SPEC §2.5)
    public static readonly Color LogBg = ConsoleWell;
    public static readonly Color GhostFill = SurfaceRaised;
    public static readonly Color TileOff = SurfaceRaised;
    public static readonly Color DisabledFill = SurfaceDisabled;
}

/// <summary>
/// The Connect button (SPEC §2.2): a vertical gradient from the logo
/// blue #2C5FA3 at the top to navy #00345C at the bottom; hover and
/// pressed shift the whole gradient one step toward navy; disabled is
/// the surface-disabled fill with a text-faint label. A standard
/// Button in every behavior — only the paint is custom, and it is
/// confined to the button's own rectangle.
/// </summary>
internal sealed class GradientButton : Button
{
    private bool _hover;
    private bool _down;

    public GradientButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Palette.Navy;
        ForeColor = Color.White;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var r = ClientRectangle;
        Color top, bottom, text;
        if (!Enabled) { top = bottom = Palette.SurfaceDisabled; text = Palette.TextFaint; }
        else if (_down) { top = bottom = Palette.Navy; text = Color.White; }
        else if (_hover) { top = Palette.Blend(Palette.Blue, Palette.Navy, 0.4); bottom = Palette.Navy; text = Color.White; }
        else { top = Palette.Blue; bottom = Palette.Navy; text = Color.White; }
        using (var brush = new LinearGradientBrush(r, top, bottom, LinearGradientMode.Vertical))
            e.Graphics.FillRectangle(brush, r);
        TextRenderer.DrawText(e.Graphics, Text, Font, r, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && Enabled)
        {
            var fr = r;
            fr.Inflate(-3, -3);
            ControlPaint.DrawFocusRectangle(e.Graphics, fr);
        }
    }
}

/// <summary>
/// The source card, with the selected tile's gold glow (SPEC §2.3)
/// painted into its background: a pre-rendered radial-gradient bitmap
/// (the two halo layers at the spec's opacities, plus the gold-tint
/// whisper at the tile's top edge) drawn behind the selected tile and
/// allowed to spill onto the card around it. The tiles strip sits on
/// top with a transparent background so the halo shows in the gaps
/// around the tile; the tile itself carries the 2px gold core stroke.
/// The halo is static — WinForms has nothing behind the window to
/// react to (SPEC §7).
/// </summary>
internal sealed class GlowCardPanel : Panel
{
    /// <summary>The selected tile's bounds in this panel's coordinates, or null for no glow.</summary>
    public Func<Rectangle?>? GlowTarget;

    private static Bitmap? _glowBitmap;

    public GlowCardPanel() { DoubleBuffered = true; }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using (var brush = new SolidBrush(BackColor))
            e.Graphics.FillRectangle(brush, e.ClipRectangle);
        if (GlowTarget?.Invoke() is { } tile)
        {
            var bmp = _glowBitmap ??= BuildGlowBitmap();
            var halo = tile;
            halo.Inflate(48, 48);
            e.Graphics.DrawImage(bmp, halo);
        }
    }

    private static Bitmap BuildGlowBitmap()
    {
        const int S = 256;
        var bmp = new Bitmap(S, S, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // Outer halo: gold at 12% — the wide, soft spill (blur 20 layer).
        Radial(g, new Rectangle(0, 0, S, S), Color.FromArgb(31, Palette.Gold));
        // Mid halo: gold at 35%, concentrated over the tile (blur 8 layer).
        Radial(g, new Rectangle(S / 4, S / 4, S / 2, S / 2), Color.FromArgb(89, Palette.Gold));
        // The gold-tint whisper at 20%: the bitmap is drawn inflated
        // 48px around the tile, and the shipped tile is 64px tall, so
        // the tile's top edge crosses the bitmap at about y=77 of 256;
        // a soft warm smudge centered there is the candlelit top edge.
        Radial(g, new Rectangle(S / 2 - 44, 62, 88, 30), Color.FromArgb(51, Palette.GoldTint));
        return bmp;
    }

    private static void Radial(Graphics g, Rectangle rect, Color center)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(rect);
        using var brush = new PathGradientBrush(path)
        {
            CenterColor = center,
            SurroundColors = new[] { Color.FromArgb(0, center) },
        };
        g.FillPath(brush, path);
    }
}
