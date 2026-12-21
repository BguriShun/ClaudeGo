using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace RegionSwitcher;

/// <summary>Colors, fonts and the few custom-drawn controls the whole app shares.</summary>
internal static class Theme
{
    // Magpie's look: black and white only, glass sheets on a pale grey wall.
    // Status is told by icon and weight, not by green and red.
    internal static readonly Color Background = Color.FromArgb(236, 236, 239);   // the wall
    internal static readonly Color Surface = Color.FromArgb(246, 246, 248);      // a glass sheet
    internal static readonly Color Rim = Color.White;                            // the sheet's lit edge
    internal static readonly Color Sidebar = Background; // same as the title bar: no band above the sidebar
    internal static readonly Color Border = Color.FromArgb(218, 218, 223);
    internal static readonly Color Line = Color.FromArgb(230, 230, 234);         // hairlines inside a sheet
    internal static readonly Color Ink = Color.FromArgb(24, 24, 27);
    internal static readonly Color Muted = Color.FromArgb(82, 82, 91);
    internal static readonly Color Faint = Color.FromArgb(138, 138, 147);
    /// <summary>The accent is black.</summary>
    internal static readonly Color Accent = Ink;
    internal static readonly Color AccentSoft = Color.FromArgb(228, 228, 232);
    internal static readonly Color Fill = Color.FromArgb(228, 228, 232);         // capsule buttons, tags
    // Status keeps its colours: green fine, amber attention, red missing or wrong.
    internal static readonly Color Good = Color.FromArgb(30, 130, 76);
    internal static readonly Color GoodSoft = Color.FromArgb(222, 242, 230);
    internal static readonly Color Warn = Color.FromArgb(176, 110, 0);
    internal static readonly Color WarnSoft = Color.FromArgb(252, 239, 208);
    internal static readonly Color Bad = Color.FromArgb(200, 48, 40);
    internal static readonly Color BadSoft = Color.FromArgb(252, 226, 223);
    internal static readonly Color Neutral = Faint;
    internal static readonly Color NeutralSoft = Fill;

    internal const string UiFontName = "Microsoft YaHei UI";
    internal static Font UiFont(float size, FontStyle style = FontStyle.Regular) => new(UiFontName, size, style);
    /// <summary>Numbers (clocks, IPs, latencies) look cleaner in Segoe UI.</summary>
    internal static Font NumberFont(float size, FontStyle style = FontStyle.Regular) => new("Segoe UI Semibold", size, style);

    /// <summary>Segoe Fluent Icons on Windows 11, Segoe MDL2 Assets on Windows 10: same code points.</summary>
    internal static readonly string IconFontName =
        new System.Drawing.Text.InstalledFontCollection().Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    internal static Font IconFont(float size) => new(IconFontName, size);

    internal static Label Text(string text, float size, FontStyle style = FontStyle.Regular, Color? color = null) => new()
    {
        Text = text, AutoSize = true, Font = UiFont(size, style), ForeColor = color ?? Ink,
        Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent
    };

    /// <summary>A label that wraps inside its cell.</summary>
    internal static Label Wrap(string text, float size, Color? color = null)
    {
        var l = Text(text, size, color: color ?? Muted);
        l.AutoSize = false; l.Dock = DockStyle.Fill; l.TextAlign = ContentAlignment.TopLeft;
        return l;
    }

    internal static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    /// <summary>Windows 11: title bar in the app's own colors. Ignored on Windows 10.</summary>
    internal static void StyleTitleBar(Form form, Color caption)
    {
        try
        {
            int color = caption.R | caption.G << 8 | caption.B << 16;
            DwmSetWindowAttribute(form.Handle, 35, ref color, sizeof(int)); // DWMWA_CAPTION_COLOR
            int corner = 2;
            DwmSetWindowAttribute(form.Handle, 33, ref corner, sizeof(int)); // DWMWA_WINDOW_CORNER_PREFERENCE: round
        }
        catch { }
    }

    /// <summary>Windows 11 rounded corners for any window, such as a menu.</summary>
    internal static void RoundCorners(IntPtr handle)
    {
        try { int round = 3; DwmSetWindowAttribute(handle, 33, ref round, sizeof(int)); } catch { } // DWMWCP_ROUNDSMALL
    }

    /// <summary>No title or icon drawn in the caption (the window shows its own); the taskbar keeps the title.</summary>
    internal static void HideCaptionText(Form form)
    {
        try
        {
            var options = new WtaOptions { Flags = 1 | 2, Mask = 1 | 2 }; // WTNCA_NODRAWCAPTION | WTNCA_NODRAWICON
            SetWindowThemeAttribute(form.Handle, 1, ref options, (uint)Marshal.SizeOf<WtaOptions>()); // WTA_NONCLIENT
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)] private struct WtaOptions { public uint Flags; public uint Mask; }
    [DllImport("uxtheme.dll")] private static extern int SetWindowThemeAttribute(IntPtr hwnd, int attribute, ref WtaOptions options, uint size);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

/// <summary>White card with soft rounded corners and a hairline border.</summary>
internal class Card : Panel
{
    internal int Radius { get; set; } = 14;
    internal Color BorderColor { get; set; } = Theme.Border;
    // (Glass: Fill below is the sheet colour.)
    internal Color Fill { get; set; } = Theme.Surface;
    /// <summary>A colored strip along the top edge (region cards); Empty for none.</summary>
    internal Color Strip { get; set; } = Color.Empty;

    public Card()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Theme.Background;
        Padding = new Padding(20, 16, 20, 16);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = DeviceDpi / 96f;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.Rounded(rect, Radius * scale);
        using (var shadow = new Pen(Color.FromArgb(24, 0, 0, 0), 1.2f * scale))
        using (var sp = Theme.Rounded(new RectangleF(rect.X, rect.Y + 1.2f * scale, rect.Width, rect.Height - 0.6f * scale), Radius * scale))
            g.DrawPath(shadow, sp);
        using (var fill = new SolidBrush(Fill)) g.FillPath(fill, path);
        if (Strip != Color.Empty)
        {
            var old = g.Clip;
            g.SetClip(path);
            using var strip = new SolidBrush(Strip);
            g.FillRectangle(strip, 0, 0, Width, 4 * scale);
            g.Clip = old;
        }
        using (var pen = new Pen(BorderColor)) g.DrawPath(pen, path);
        // Lit inner edge along the top, like light on glass.
        var inner = new RectangleF(rect.X + 1, rect.Y + 1, rect.Width - 2, rect.Height - 2);
        using var rimPath = Theme.Rounded(inner, Math.Max(1, Radius * scale - 1));
        using var rim = new LinearGradientBrush(new RectangleF(0, 0, Width, Math.Max(2, Height)), Color.FromArgb(255, Theme.Rim), Color.FromArgb(0, Theme.Rim), 90f);
        using var rimPen = new Pen(rim, 1.4f * scale);
        g.DrawPath(rimPen, rimPath);
    }

    // Children paint their own transparent background in the card's fill.
    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        TintChildren(e.Control!);
    }

    private void TintChildren(Control c)
    {
        if (c is TextBox or ComboBox or Button) return;
        c.BackColor = Fill;
        foreach (Control child in c.Controls) TintChildren(child);
        c.ControlAdded += (_, e) => TintChildren(e.Control!);
    }
}

/// <summary>Rounded button drawn by hand, with hover and pressed states.</summary>
internal sealed class PillButton : Button
{
    internal enum Kind { Primary, Secondary, Ghost, Tinted }

    private bool hover, down;
    private Color tint = Theme.Accent;
    private Kind kind;

    internal PillButton(string text, Kind kind = Kind.Secondary, Color? tint = null)
    {
        this.kind = kind;
        if (tint is { } t) this.tint = t;
        Text = text;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Font = Theme.UiFont(10, kind == Kind.Primary ? FontStyle.Bold : FontStyle.Regular);
        Cursor = Cursors.Hand;
        Height = 38;
        Margin = new Padding(0);
        BackColor = Color.Transparent;
        UseVisualStyleBackColor = false;
    }

    internal Kind Style { get => kind; set { kind = value; Invalidate(); } }
    /// <summary>Corner radius in logical pixels; 0 for a full capsule.</summary>
    internal float CornerRadius { get; set; }
    internal Color Tint { get => tint; set { tint = value; Invalidate(); } }
    /// <summary>Optional icon glyph (Segoe Fluent Icons) before the text.</summary>
    internal string Glyph { get; set; } = "";

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        var parentColor = Parent?.BackColor ?? Theme.Background;
        if (parentColor == Color.Transparent) parentColor = Theme.Surface;
        g.Clear(parentColor);

        Color fill, text, border = Color.Empty;
        switch (kind)
        {
            case Kind.Primary:
                fill = down ? Theme.Mix(tint, Color.White, 0.22f) : hover ? Theme.Mix(tint, Color.White, 0.12f) : tint;
                text = Color.White;
                break;
            case Kind.Tinted:
                fill = down ? Theme.Mix(tint, Color.White, 0.70f) : hover ? Theme.Mix(tint, Color.White, 0.78f) : Theme.Mix(tint, Color.White, 0.87f);
                text = Theme.Mix(tint, Color.Black, 0.15f);
                break;
            case Kind.Ghost:
                fill = down ? Theme.Mix(parentColor, Color.Black, 0.08f) : hover ? Theme.Mix(parentColor, Color.Black, 0.04f) : parentColor;
                text = Theme.Ink;
                break;
            default:
                fill = down ? Color.FromArgb(206, 206, 212) : hover ? Color.FromArgb(216, 216, 221) : Theme.Fill;
                text = Theme.Ink;
                break;
        }
        if (!Enabled)
        {
            fill = kind == Kind.Ghost ? parentColor : Theme.Mix(fill, parentColor, 0.55f);
            text = Theme.Faint;
        }

        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.Rounded(rect, CornerRadius > 0 ? Math.Min(rect.Height / 2f, CornerRadius * DeviceDpi / 96f) : rect.Height / 2f); // capsule unless set
        using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        if (border != Color.Empty) { using var pen = new Pen(border); g.DrawPath(pen, path); }

        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        if (Glyph.Length == 0)
        {
            TextRenderer.DrawText(g, Text, Font, Rectangle.Round(rect), text, flags | TextFormatFlags.HorizontalCenter);
            return;
        }
        using var iconFont = Theme.IconFont(Font.Size);
        var iconSize = TextRenderer.MeasureText(g, Glyph, iconFont, Size.Empty, TextFormatFlags.NoPadding);
        var textSize = TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding);
        int gap = (int)(8 * DeviceDpi / 96f);
        int x = (Width - iconSize.Width - gap - textSize.Width) / 2;
        TextRenderer.DrawText(g, Glyph, iconFont, new Rectangle(x, 0, iconSize.Width, Height), text, flags);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x + iconSize.Width + gap, 0, textSize.Width + 2, Height), text, flags);
    }
}

/// <summary>A small rounded status tag: 正常 / 注意 / 异常 / 未检测.</summary>
internal sealed class StatusTag : Control
{
    internal enum Level { None, Good, Warn, Bad, Busy }
    private Level level = Level.None;

    internal StatusTag()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Font = Theme.UiFont(9, FontStyle.Bold);
        Size = new Size(64, 24);
        Margin = Padding.Empty;
        Text = "未检测";
    }

    internal Level Current => level;
    /// <summary>Draw the capsule at the left edge instead of the right.</summary>
    internal bool AlignLeft { get; set; }
    internal void Set(Level value, string text) { level = value; Text = text; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        // Coloured capsules with an icon: green, amber, red.
        (Color fill, Color ink, string glyph, bool bold) = level switch
        {
            Level.Good => (Theme.GoodSoft, Theme.Good, "\uE73E", true),
            Level.Warn => (Theme.WarnSoft, Theme.Warn, "\uE7BA", true),
            Level.Bad => (Theme.BadSoft, Theme.Bad, "\uE711", true),
            Level.Busy => (Color.Empty, Theme.Faint, "\uE895", false),
            _ => (Color.Empty, Theme.Faint, "", false)
        };
        using var font = Theme.UiFont(Font.Size, bold ? FontStyle.Bold : FontStyle.Regular);
        using var icon = Theme.IconFont(8.5f);
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        var ts = TextRenderer.MeasureText(g, Text, font, Size.Empty, TextFormatFlags.NoPadding);
        var gs = glyph.Length > 0 ? TextRenderer.MeasureText(g, glyph, icon, Size.Empty, TextFormatFlags.NoPadding) : Size.Empty;
        int gap = glyph.Length > 0 ? (int)(5 * DeviceDpi / 96f) : 0;
        int padX = fill == Color.Empty ? 0 : (int)(9 * DeviceDpi / 96f);
        int w = Math.Min(Width - 1, gs.Width + gap + ts.Width + padX * 2);
        var rect = new RectangleF(AlignLeft ? 0.5f : Width - 1 - w, 0.5f, w, Height - 1.5f);
        if (fill != Color.Empty)
        {
            using var path = Theme.Rounded(rect, rect.Height / 2);
            using var b = new SolidBrush(fill);
            g.FillPath(b, path);
        }
        int x = (int)rect.X + padX;
        if (glyph.Length > 0) TextRenderer.DrawText(g, glyph, icon, new Rectangle(x, 0, gs.Width + 1, Height), ink, flags);
        TextRenderer.DrawText(g, Text, font, new Rectangle(x + gs.Width + gap, 0, ts.Width + 2, Height), ink, flags);
    }
}

/// <summary>Sidebar entry: icon glyph and label, highlighted when selected.</summary>
internal sealed class NavItem : Control
{
    private bool hover;
    private bool selected;
    internal string Glyph { get; }

    internal NavItem(string glyph, string text)
    {
        Glyph = glyph; Text = text;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        Font = Theme.UiFont(10.5f);
        Cursor = Cursors.Hand;
        Height = 42;
        Margin = new Padding(0, 0, 0, 4);
        TabStop = true;
    }

    internal bool Selected { get => selected; set { selected = value; Invalidate(); } }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode is Keys.Enter or Keys.Space) OnClick(EventArgs.Empty); base.OnKeyDown(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Sidebar);
        float s = DeviceDpi / 96f;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        if (selected || hover || Focused)
        {
            using var path = Theme.Rounded(rect, 10 * s);
            using var b = new SolidBrush(selected ? Theme.Surface : Color.FromArgb(226, 226, 230));
            g.FillPath(b, path);
            if (selected)
            {
                using var pen = new Pen(Theme.Border); g.DrawPath(pen, path);
                using var rim = new Pen(Theme.Rim); g.DrawLine(rim, 10 * s, 1.5f, Width - 10 * s, 1.5f);
            }
        }
        var ink = selected ? Theme.Ink : Theme.Muted;
        using var icon = Theme.IconFont(13);
        TextRenderer.DrawText(g, Glyph, icon, new Rectangle((int)(16 * s), 0, (int)(24 * s), Height), ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        using var font = Theme.UiFont(10.5f, selected ? FontStyle.Bold : FontStyle.Regular);
        TextRenderer.DrawText(g, Text, font, new Rectangle((int)(48 * s), 0, Width - (int)(52 * s), Height), ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>An on/off switch in place of a check box. Its text is a separate label.</summary>
internal sealed class ToggleSwitch : CheckBox
{
    internal ToggleSwitch()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        AutoSize = false;
        Size = MinimumSize = new Size(42, 24);
        Cursor = Cursors.Hand;
        Text = "";
        Margin = Padding.Empty;
    }

    protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var back = Parent?.BackColor ?? Theme.Surface;
        g.Clear(back);
        float h = Math.Min(Height - 2, Width / 1.75f);
        var track = new RectangleF(1, (Height - h) / 2, h * 1.75f, h);
        var fill = Checked ? Theme.Ink : Color.FromArgb(208, 208, 214);
        if (!Enabled) fill = Theme.Mix(fill, back, 0.5f);
        using (var path = Theme.Rounded(track, h / 2))
        using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        float inset = h * 0.14f, d = h - inset * 2;
        float x = Checked ? track.Right - inset - d : track.X + inset;
        using var knob = new SolidBrush(Color.White);
        g.FillEllipse(knob, x, track.Y + inset, d, d);
        if (Focused && ShowFocusCues) { using var pen = new Pen(Theme.Mix(Theme.Accent, back, 0.5f)); g.DrawPath(pen, Theme.Rounded(new RectangleF(0.5f, track.Y - 1, track.Width + 1, track.Height + 2), h / 2 + 1)); }
    }
}

/// <summary>Tray and context menus in the app's black-and-white glass style.</summary>
internal sealed class MenuRenderer : ToolStripProfessionalRenderer
{
    internal MenuRenderer() : base(new MenuColors()) { RoundedEdges = true; }

    /// <summary>Applies the style to a menu: font, padding, rounded window corners on Windows 11.</summary>
    internal static void Apply(ContextMenuStrip menu)
    {
        menu.Renderer = new MenuRenderer();
        menu.Font = Theme.UiFont(10);
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = true;
        menu.Padding = new Padding(4, 6, 4, 6);
        menu.BackColor = Theme.Surface;
        menu.HandleCreated += (_, _) => Theme.RoundCorners(menu.Handle);
        menu.Opening += (_, _) =>
        {
            foreach (ToolStripItem item in menu.Items)
                if (item is ToolStripMenuItem) { item.Padding = new Padding(6, 7, 14, 7); item.ForeColor = Theme.Ink; }
        };
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Theme.Surface);

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = e.ToolStrip!.DeviceDpi / 96f;
        var r = new RectangleF(2 * s, 1, e.Item.Width - 4 * s, e.Item.Height - 2);
        using var path = Theme.Rounded(r, 7 * s);
        using var b = new SolidBrush(Theme.Fill);
        g.FillPath(b, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Ink : Theme.Faint;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        float s = e.ToolStrip!.DeviceDpi / 96f;
        int y = e.Item.Height / 2;
        using var pen = new Pen(Theme.Line);
        e.Graphics.DrawLine(pen, 10 * s, y, e.Item.Width - 10 * s, y);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        // A plain black tick, drawn as lines (grey anti-aliasing, no ClearType colour fringes).
        var r = e.ImageRectangle;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = e.ToolStrip!.DeviceDpi / 96f;
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
        using var pen = new Pen(Theme.Ink, 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, new[] { new PointF(cx - 4.5f * s, cy), new PointF(cx - 1.5f * s, cy + 3f * s), new PointF(cx + 4.5f * s, cy - 3.5f * s) });
    }

    private sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Surface;
        public override Color ImageMarginGradientBegin => Theme.Surface;
        public override Color ImageMarginGradientMiddle => Theme.Surface;
        public override Color ImageMarginGradientEnd => Theme.Surface;
        public override Color MenuBorder => Theme.Border;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Theme.Fill;
        public override Color SeparatorDark => Theme.Line;
        public override Color SeparatorLight => Theme.Surface;
    }
}

/// <summary>A label that stays on one line, centred vertically, with "…" when it does not fit.</summary>
internal sealed class OneLineLabel : Label
{
    protected override void OnPaint(PaintEventArgs e)
    {
        var back = BackColor == Color.Transparent ? Parent?.BackColor ?? Theme.Surface : BackColor;
        e.Graphics.Clear(back);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, back,
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}
