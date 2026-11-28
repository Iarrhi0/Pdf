using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace EpisodeSearchVideo.UI;

/// <summary>Palette, polices, icônes et logo de l'application.</summary>
public static class Theme
{
    public static readonly Color Bg = Color.FromArgb(8, 12, 22);
    public static readonly Color Surface = Color.FromArgb(13, 19, 34);
    public static readonly Color Surface2 = Color.FromArgb(19, 27, 46);
    public static readonly Color Surface3 = Color.FromArgb(27, 37, 61);
    public static readonly Color Border = Color.FromArgb(36, 48, 76);
    public static readonly Color Text = Color.FromArgb(232, 236, 247);
    public static readonly Color Muted = Color.FromArgb(138, 150, 181);
    public static readonly Color Accent = Color.FromArgb(72, 101, 255);
    public static readonly Color Violet = Color.FromArgb(139, 61, 255);
    public static readonly Color Green = Color.FromArgb(20, 184, 138);
    public static readonly Color Orange = Color.FromArgb(245, 183, 70);
    public static readonly Color Red = Color.FromArgb(255, 95, 120);
    public static readonly Color Cyan = Color.FromArgb(56, 189, 248);

    public static readonly Font Body = new("Segoe UI", 9.5f);
    public static readonly Font BodyBold = new("Segoe UI Semibold", 9.5f);
    public static readonly Font Small = new("Segoe UI", 8.5f);
    public static readonly Font Title = new("Segoe UI Semibold", 13f);
    public static readonly Font H2 = new("Segoe UI Semibold", 11f);
    public static readonly Font Mono = new("Consolas", 9f);

    private static Font? _icons;
    public static Font IconFont(float size)
    {
        string family = FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        return new Font(family, size);
    }
    public static Font Icons => _icons ??= IconFont(11f);

    private static Image? _logo;
    private static Icon? _icon;

    public static Image Logo => _logo ??= LoadImage("logo.png");

    public static Icon AppIcon
    {
        get
        {
            if (_icon != null) return _icon;
            try
            {
                using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.ico");
                _icon = s != null ? new Icon(s) : SystemIcons.Application;
            }
            catch { _icon = SystemIcons.Application; }
            return _icon;
        }
    }

    private static Image LoadImage(string name)
    {
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (s != null)
            {
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return new Bitmap(new MemoryStream(ms.ToArray()));
            }
        }
        catch { }
        return new Bitmap(1, 1);
    }

    public static Color StateColor(Models.JobState s) => s switch
    {
        Models.JobState.Saved => Green,
        Models.JobState.Error => Red,
        Models.JobState.Paused => Orange,
        Models.JobState.Stopped => Muted,
        Models.JobState.Queued => Color.FromArgb(120, 134, 170),
        Models.JobState.Download => Accent,
        Models.JobState.Pdf => Cyan,
        _ => Violet
    };

    private static float? _dpi;
    /// <summary>Facteur d'échelle de l'écran (1.0 = 96 ppp).</summary>
    public static float DpiScale
    {
        get
        {
            if (_dpi is float f) return f;
            try { using var g = Graphics.FromHwnd(IntPtr.Zero); _dpi = g.DpiX / 96f; } catch { _dpi = 1f; }
            return _dpi.Value;
        }
    }

    /// <summary>Couleur de fond réelle (remonte les parents transparents).</summary>
    public static Color EffectiveBack(Control? c)
    {
        while (c != null)
        {
            if (c.BackColor.A == 255) return c.BackColor;
            c = c.Parent;
        }
        return Bg;
    }

    public static Color Blend(Color a, Color b, double t)
        => Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void HighQuality(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    public static string FormatBytes(double bytes)
    {
        string[] u = { "o", "Ko", "Mo", "Go", "To" };
        int i = 0;
        while (bytes >= 1024 && i < u.Length - 1) { bytes /= 1024; i++; }
        return i == 0 ? $"{bytes:0} {u[i]}" : $"{bytes:0.0} {u[i]}";
    }

    public static string FormatEta(TimeSpan? t)
    {
        if (t is not TimeSpan v) return "—";
        if (v.TotalHours >= 1) return $"{(int)v.TotalHours} h {v.Minutes:00}";
        if (v.TotalMinutes >= 1) return $"{(int)v.TotalMinutes} min {v.Seconds:00}";
        return $"{Math.Max(1, v.Seconds)} s";
    }

    // Barre de titre sombre (Windows 10 20H1+ / 11)
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void DarkTitleBar(IntPtr handle)
    {
        try
        {
            int on = 1;
            if (DwmSetWindowAttribute(handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(handle, 19, ref on, 4);
            int caption = ColorTranslator.ToWin32(Surface);
            DwmSetWindowAttribute(handle, 35, ref caption, 4);
        }
        catch { }
    }
}

/// <summary>Glyphes Segoe MDL2 / Fluent Icons.</summary>
public static class Glyph
{
    public const string Back = "", Forward = "", Refresh = "", Home = "", Go = "";
    public const string Pdf = "", List = "", FastForward = "", Search = "", Folder = "";
    public const string Settings = "", Info = "", Star = "", StarFill = "", History = "";
    public const string Pause = "", Play = "", Stop = "", Retry = "", Delete = "";
    public const string Up = "", Down = "", Top = "", Add = "", Clear = "";
    public const string Open = "", Copy = "", Download = "", Globe = "", Check = "";
}

/// <summary>Fenêtre de base : thème sombre, barre de titre sombre, logo.</summary>
public class ThemedForm : Form
{
    public ThemedForm()
    {
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        Icon = (Icon)Theme.AppIcon.Clone();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.DarkTitleBar(Handle);
    }
}

/// <summary>Bouton moderne arrondi avec icône, survol et état pressé.</summary>
public sealed class ModernButton : Button
{
    private bool _hover, _down;
    private string _glyph = "";
    private Color _accent = Theme.Surface3;

    public string GlyphText { get => _glyph; set { _glyph = value ?? ""; FitWidth(); Invalidate(); } }
    public Color AccentColor { get => _accent; set { _accent = value; Invalidate(); } }
    public bool IconOnly { get; set; }
    public bool AutoFit { get; set; } = true;
    public int Radius { get; set; } = 8;

    public ModernButton(string text, string glyph = "", Color? accent = null, int height = 34)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Color.Transparent;
        ForeColor = Color.White;
        Font = Theme.BodyBold;
        Cursor = Cursors.Hand;
        Height = height;
        Margin = new Padding(3);
        Text = text;
        _glyph = glyph;
        if (accent is Color c) _accent = c;
        IconOnly = string.IsNullOrEmpty(text);
        FitWidth();
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); FitWidth(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitWidth(); }

    private void FitWidth()
    {
        if (!AutoFit) return;
        if (IconOnly || string.IsNullOrEmpty(Text)) { Width = Height + 2; return; }
        // mesure ramenée à 96 ppp : la mise à l'échelle automatique du formulaire fait le reste
        int textW = (int)Math.Ceiling(TextRenderer.MeasureText(Text, Font).Width / Theme.DpiScale);
        Width = textW + (string.IsNullOrEmpty(_glyph) ? 26 : 50);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.HighQuality(g);
        g.Clear(Theme.EffectiveBack(Parent));
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Color fill = !Enabled ? Theme.Blend(_accent, Theme.Bg, 0.6) : _down ? Theme.Blend(_accent, Color.Black, 0.18) : _hover ? Theme.Blend(_accent, Color.White, 0.14) : _accent;
        using (var path = Theme.Rounded(r, Radius))
        {
            using var b = new LinearGradientBrush(r, Theme.Blend(fill, Color.White, 0.05), Theme.Blend(fill, Color.Black, 0.06), 90f);
            g.FillPath(b, path);
            if (Focused && ShowFocusCues) { using var p = new Pen(Color.FromArgb(160, 255, 255, 255), 1.2f); g.DrawPath(p, path); }
        }
        Color fg = Enabled ? ForeColor : Theme.Muted;
        if (IconOnly || string.IsNullOrEmpty(Text))
        {
            TextRenderer.DrawText(g, _glyph, Theme.Icons, ClientRectangle, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return;
        }
        int x = 12;
        if (!string.IsNullOrEmpty(_glyph))
        {
            TextRenderer.DrawText(g, _glyph, Theme.Icons, new Rectangle(x, 0, 20, Height), fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            x += 26;
        }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x - 8, Height), fg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}

/// <summary>Panneau arrondi (cartes, champ d'adresse).</summary>
public class RoundedPanel : Panel
{
    public Color FillColor { get; set; } = Theme.Surface2;
    public Color BorderColor { get; set; } = Theme.Border;
    public int Radius { get; set; } = 10;

    public RoundedPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface2;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.HighQuality(g);
        g.Clear(Theme.EffectiveBack(Parent));
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.Rounded(r, Radius);
        using var b = new SolidBrush(FillColor);
        g.FillPath(b, path);
        using var p = new Pen(BorderColor);
        g.DrawPath(p, path);
    }
}

/// <summary>Petite carte statistique (Actifs, En attente…).</summary>
public sealed class StatChip : Control
{
    public string Caption { get; set; }
    public string Value { get; set; } = "0";
    public Color Dot { get; set; }

    public StatChip(string caption, Color dot)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Caption = caption; Dot = dot;
        Size = new Size(96, 46);
        Margin = new Padding(3);
    }

    public void SetValue(int v) { string s = v.ToString(); if (s != Value) { Value = s; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.HighQuality(g);
        g.Clear(Theme.EffectiveBack(Parent));
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.Rounded(r, 9))
        using (var b = new SolidBrush(Theme.Surface2))
        using (var p = new Pen(Theme.Border))
        { g.FillPath(b, path); g.DrawPath(p, path); }
        using (var d = new SolidBrush(Dot)) g.FillEllipse(d, 10, 10, 8, 8);
        TextRenderer.DrawText(g, Caption, Theme.Small, new Point(22, 5), Theme.Muted);
        TextRenderer.DrawText(g, Value, Theme.H2, new Point(9, 21), Theme.Text);
    }
}

/// <summary>Menus contextuels sombres.</summary>
public sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColors()) { RoundedEdges = false; }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Muted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Theme.Text;
        base.OnRenderArrow(e);
    }

    private sealed class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Surface2;
        public override Color MenuBorder => Theme.Border;
        public override Color MenuItemBorder => Theme.Accent;
        public override Color MenuItemSelected => Theme.Surface3;
        public override Color MenuItemSelectedGradientBegin => Theme.Surface3;
        public override Color MenuItemSelectedGradientEnd => Theme.Surface3;
        public override Color MenuItemPressedGradientBegin => Theme.Surface3;
        public override Color MenuItemPressedGradientEnd => Theme.Surface3;
        public override Color ImageMarginGradientBegin => Theme.Surface2;
        public override Color ImageMarginGradientMiddle => Theme.Surface2;
        public override Color ImageMarginGradientEnd => Theme.Surface2;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Theme.Border;
        public override Color CheckBackground => Theme.Accent;
        public override Color CheckSelectedBackground => Theme.Accent;
    }

    public static ContextMenuStrip Create()
    {
        return new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, Font = Theme.Body, BackColor = Theme.Surface2, ForeColor = Theme.Text };
    }
}

public static class Ui
{
    public static Label Label(string text, Font? font = null, Color? color = null, DockStyle dock = DockStyle.None)
        => new() { Text = text, Font = font ?? Theme.Body, ForeColor = color ?? Theme.Text, AutoSize = dock == DockStyle.None, Dock = dock, BackColor = Color.Transparent };

    private static void FillLastColumn(ListView l)
    {
        if (l.View != View.Details || l.Columns.Count == 0) return;
        int others = 0;
        for (int i = 0; i < l.Columns.Count - 1; i++) others += l.Columns[i].Width;
        int w = l.ClientSize.Width - others;
        if (w > 60) l.Columns[l.Columns.Count - 1].Width = w;
    }

    public static TextBox TextBox(string text = "")
        => new() { Text = text, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.Body };

    public static CheckBox Check(string text, bool value)
        => new() { Text = text, Checked = value, AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent, Font = Theme.Body, Margin = new Padding(3, 6, 3, 6) };

    public static NumericUpDown Number(int min, int max, int value, int width = 90)
        => new() { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Width = width, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };

    public static ComboBox Combo(params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Surface2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat, Width = 220 };
        c.Items.AddRange(items);
        return c;
    }

    public static void StyleList(ListView l, bool darkHeader = true)
    {
        if (darkHeader)
        {
            l.OwnerDraw = true;
            l.DrawColumnHeader += (_, e) =>
            {
                using (var b = new SolidBrush(Theme.Surface2)) e.Graphics.FillRectangle(b, e.Bounds);
                using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                var r = new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.Header?.Text, Theme.Small, r, Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            };
            l.DrawItem += (_, e) => e.DrawDefault = true;
            l.DrawSubItem += (_, e) => e.DrawDefault = true;
            // remplit la zone d'en-tête à droite de la dernière colonne
            l.Resize += (_, _) => FillLastColumn(l);
        }
        l.BackColor = Theme.Surface;
        l.ForeColor = Theme.Text;
        l.BorderStyle = BorderStyle.None;
        l.Font = Theme.Body;
        l.FullRowSelect = true;
        l.HideSelection = false;
        l.View = View.Details;
        typeof(Control).GetProperty("DoubleBuffered", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(l, true);
    }
}
