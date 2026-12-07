using System.Drawing.Drawing2D;

namespace RedmineGestor.Ui;

/// <summary>
/// Colores de la aplicación en dos modos. El oscuro usa fondos
/// grafito, tarjetas redondeadas con borde del color de estado, acento azul; el claro usa la misma estructura.
/// El modo se elige al arrancar (<see cref="Use"/>), antes de crear los controles.
/// </summary>
public static class Theme
{
    public static bool IsLight { get; private set; }

    public static Color Back { get; private set; } = Color.FromArgb(24, 24, 28);
    public static Color TreeBack { get; private set; } = Color.FromArgb(20, 20, 24);
    public static Color Panel { get; private set; } = Color.FromArgb(30, 30, 35);
    public static Color Card { get; private set; } = Color.FromArgb(34, 34, 40);
    public static Color Control { get; private set; } = Color.FromArgb(40, 40, 46);
    public static Color Border { get; private set; } = Color.FromArgb(55, 55, 62);
    public static Color Line { get; private set; } = Color.FromArgb(78, 78, 86);
    public static Color Text { get; private set; } = Color.FromArgb(210, 212, 218);
    public static Color TextMain { get; private set; } = Color.FromArgb(232, 234, 238);
    public static Color TextDim { get; private set; } = Color.FromArgb(140, 142, 150);
    public static Color Accent { get; private set; } = Color.FromArgb(41, 98, 255);
    public static Color AccentSoft { get; private set; } = Color.FromArgb(55, 138, 221);
    public static Color Up { get; private set; } = Color.FromArgb(38, 166, 91);
    public static Color Down { get; private set; } = Color.FromArgb(226, 76, 76);
    public static Color Amber { get; private set; } = Color.FromArgb(239, 159, 39);
    public static Color Gold { get; private set; } = Color.FromArgb(240, 190, 70);
    public static Color Violet { get; private set; } = Color.FromArgb(127, 119, 221);
    public static Color Teal { get; private set; } = Color.FromArgb(29, 158, 117);
    public static Color Gray { get; private set; } = Color.FromArgb(105, 106, 114);
    public static Color Selected { get; private set; } = Color.FromArgb(50, 60, 90);
    public static Color Highlight { get; private set; } = Color.FromArgb(255, 255, 255);
    public static Color Hover { get; private set; } = Color.FromArgb(55, 60, 75);
    public static Color Pressed { get; private set; } = Color.FromArgb(41, 70, 140);
    public static Color AccentHover { get; private set; } = Color.FromArgb(70, 120, 255);
    public static Color AltRow { get; private set; } = Color.FromArgb(27, 27, 32);
    public static Color DiffAddText { get; private set; } = Color.FromArgb(126, 231, 135);
    public static Color DiffAddBack { get; private set; } = Color.FromArgb(22, 48, 32);
    public static Color DiffDelText { get; private set; } = Color.FromArgb(255, 161, 152);
    public static Color DiffDelBack { get; private set; } = Color.FromArgb(61, 28, 30);
    public static Color DiffHunkText { get; private set; } = Color.FromArgb(120, 170, 255);
    public static Color DiffHunkBack { get; private set; } = Color.FromArgb(28, 36, 54);

    /// <summary>Elige el modo claro u oscuro. Llamar antes de crear cualquier ventana.</summary>
    public static void Use(bool light)
    {
        IsLight = light;
        if (!light) return; // los valores iniciales ya son los del modo oscuro
        Back = Color.FromArgb(244, 245, 248);
        TreeBack = Color.FromArgb(236, 238, 243);
        Panel = Color.FromArgb(255, 255, 255);
        Card = Color.FromArgb(255, 255, 255);
        Control = Color.FromArgb(232, 234, 240);
        Border = Color.FromArgb(208, 212, 221);
        Line = Color.FromArgb(172, 177, 188);
        Text = Color.FromArgb(44, 48, 58);
        TextMain = Color.FromArgb(16, 19, 26);
        TextDim = Color.FromArgb(96, 102, 115);
        AccentSoft = Color.FromArgb(23, 105, 196);
        Up = Color.FromArgb(24, 128, 68);
        Down = Color.FromArgb(196, 40, 40);
        Amber = Color.FromArgb(180, 104, 0);
        Gold = Color.FromArgb(150, 108, 0);
        Violet = Color.FromArgb(96, 82, 196);
        Teal = Color.FromArgb(12, 122, 90);
        Gray = Color.FromArgb(118, 122, 134);
        Selected = Color.FromArgb(212, 225, 255);
        Highlight = Color.FromArgb(20, 60, 170);
        Hover = Color.FromArgb(218, 225, 240);
        Pressed = Color.FromArgb(188, 207, 255);
        AccentHover = Color.FromArgb(24, 78, 220);
        AltRow = Color.FromArgb(248, 249, 252);
        DiffAddText = Color.FromArgb(17, 99, 41);
        DiffAddBack = Color.FromArgb(218, 251, 225);
        DiffDelText = Color.FromArgb(160, 17, 31);
        DiffDelBack = Color.FromArgb(255, 226, 224);
        DiffHunkText = Color.FromArgb(34, 86, 178);
        DiffHunkBack = Color.FromArgb(223, 237, 255);
    }

    public static readonly Font UiFont = new("Segoe UI", 9F);
    public static readonly Font Small = new("Segoe UI", 8.25F);
    public static readonly Font Tiny = new("Segoe UI", 7.5F);
    public static readonly Font Bold = new("Segoe UI", 9F, FontStyle.Bold);
    public static readonly Font SmallBold = new("Segoe UI", 8.25F, FontStyle.Bold);

    // tarjeta del resumen (crema) y marcas de lo que se está leyendo en voz alta
    public static Color Cream => IsLight ? Color.FromArgb(255, 244, 212) : Color.FromArgb(46, 42, 30);
    public static Color CreamBorder => IsLight ? Color.FromArgb(238, 214, 150) : Color.FromArgb(96, 84, 50);
    public static Color ReadingParagraph => IsLight ? Color.FromArgb(226, 229, 255) : Color.FromArgb(40, 48, 88);
    public static Color ReadingWord => IsLight ? Color.FromArgb(166, 178, 255) : Color.FromArgb(74, 94, 184);
    public static readonly Font Caption = new("Segoe UI", 7.5F, FontStyle.Bold);
    public static readonly Font Title = new("Segoe UI Semibold", 13F);
    public static readonly Font Value = new("Segoe UI Semibold", 10F);
    public static readonly Font Mono = new("Consolas", 9F);

    /// <summary>Factor de escala de pantalla (1 = 96 DPI, 1,25 = 125 %…) para medidas fijas en píxeles.</summary>
    public static readonly float Scale = GetScale();

    private static float GetScale()
    {
        using var g = Graphics.FromHwnd(IntPtr.Zero);
        return g.DpiX / 96f;
    }

    public static int S(int px) => (int)Math.Round(px * Scale);

    /// <summary>Mezcla c sobre bg con alpha 0..255 (igual que RankTreeView.Mix).</summary>
    public static Color Mix(Color c, int alpha, Color bg)
        => Color.FromArgb((c.R * alpha + bg.R * (255 - alpha)) / 255, (c.G * alpha + bg.G * (255 - alpha)) / 255, (c.B * alpha + bg.B * (255 - alpha)) / 255);

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void FillRound(Graphics g, RectangleF r, float radius, Color fill, Color? border = null, float width = 1f)
    {
        using var path = RoundRect(r, radius);
        using (var b = new SolidBrush(fill)) g.FillPath(b, path);
        if (border is { } bc)
            using (var p = new Pen(bc, width)) g.DrawPath(p, path);
    }

    /// <summary>Color por estado, según el prefijo/palabra clave (T-, B-, E-…).</summary>
    public static Color StatusColor(string? status)
    {
        var s = (status ?? "").ToLowerInvariant();
        if (s.Contains("cancel") || s.Contains("rechaz") || s.Contains("desist")) return Down;
        if (s.Contains("stand by") || s.Contains("pospuest") || s.Contains("pendiente") || s.Contains("bloque")) return Amber;
        if (s.Contains("test") || s.Contains("qa") || s.Contains("regresion") || s.Contains("prueba")) return Teal;
        if (s.Contains("complet") || s.Contains("finaliz") || s.Contains("resuelt") || s.Contains("cerrad") || s.Contains("produccion") || s.Contains("pasaje")) return Up;
        if (s.Contains("curso") || s.Contains("correcci") || s.Contains("desarrollo") || s.Contains("analisis") || s.Contains("análisis")) return AccentSoft;
        if (s.Contains("abierto") || s.Contains("nuevo") || s.Contains("backlog") || s.Contains("reabierto") || s.Contains("creado")) return Violet;
        return Gray;
    }

    public static Color TrackerColor(string? tracker)
    {
        var t = (tracker ?? "").ToLowerInvariant();
        if (t.Contains("bug")) return Down;
        if (t.Contains("hito")) return Violet;
        if (t.Contains("requer")) return Gold;
        return AccentSoft;
    }

    public static Color PriorityColor(string? prio)
    {
        var p = (prio ?? "").ToLowerInvariant();
        if (p.Contains("inmediat") || p.Contains("urgent")) return Down;
        if (p.Contains("alta")) return Amber;
        if (p.Contains("baja")) return Gray;
        return Text;
    }

    private static readonly Color[] GroupPalette =
    {
        Color.FromArgb(29, 158, 117), Color.FromArgb(55, 138, 221), Color.FromArgb(186, 117, 23),
        Color.FromArgb(127, 119, 221), Color.FromArgb(216, 90, 48), Color.FromArgb(212, 83, 126),
        Color.FromArgb(99, 153, 34), Color.FromArgb(136, 135, 128),
    };

    /// <summary>Color estable para un grupo (proyecto, tipo…), como los acentos de los grupos de Onda.</summary>
    public static Color GroupColor(string key)
    {
        unchecked
        {
            int h = 17;
            foreach (var ch in key) h = h * 31 + ch;
            return GroupPalette[Math.Abs(h % GroupPalette.Length)];
        }
    }

    public static string Initials(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var parts = name.Split(new[] { ' ', '-', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 1 ? parts[0][..Math.Min(2, parts[0].Length)].ToUpperInvariant() : $"{parts[0][0]}{parts[1][0]}".ToUpperInvariant();
    }

    public static void DrawChevron(Graphics g, float cx, float cy, bool open, Color c)
    {
        using var p = new Pen(c, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (open) g.DrawLines(p, new[] { new PointF(cx - 4, cy - 2), new PointF(cx, cy + 2), new PointF(cx + 4, cy - 2) });
        else g.DrawLines(p, new[] { new PointF(cx - 2, cy - 4), new PointF(cx + 2, cy), new PointF(cx - 2, cy + 4) });
    }

    /// <summary>Reloj de arena (horas imputadas) centrado en el recuadro: dos tapas, los vidrios cruzados y la arena abajo.</summary>
    public static void DrawHourglass(Graphics g, RectangleF r, Color ink)
    {
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, w = r.Width * 0.2f, h = r.Height * 0.27f, glass = w * 0.8f;
        using var pen = new Pen(ink, Math.Max(1.2f, r.Width / 20f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLine(pen, cx - w, cy - h, cx + w, cy - h);
        g.DrawLine(pen, cx - w, cy + h, cx + w, cy + h);
        g.DrawLines(pen, new[] { new PointF(cx - glass, cy - h), new PointF(cx, cy), new PointF(cx + glass, cy + h) });
        g.DrawLines(pen, new[] { new PointF(cx + glass, cy - h), new PointF(cx, cy), new PointF(cx - glass, cy + h) });
        using var sand = new SolidBrush(ink);
        g.FillPolygon(sand, new[] { new PointF(cx, cy + h * 0.3f), new PointF(cx + glass * 0.75f, cy + h), new PointF(cx - glass * 0.75f, cy + h) });
    }

    /// <summary>Insignia tipo "LOCAL / NUBE".</summary>
    public static SizeF DrawBadge(Graphics g, string text, Font f, Color c, float x, float y, bool alignRight = false)
    {
        var sz = TextRenderer.MeasureText(g, text, f, Size.Empty, TextFormatFlags.NoPadding);
        float w = sz.Width + 10, h = sz.Height + 4;
        if (alignRight) x -= w;
        FillRound(g, new RectangleF(x, y, w, h), 4, Mix(c, 55, Panel), Mix(c, 160, Panel));
        TextRenderer.DrawText(g, text, f, new Rectangle((int)x, (int)y, (int)w, (int)h), Strong(c),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        return new SizeF(w, h);
    }

    /// <summary>
    /// "#123 · resto" en una tarjeta de título: el número con la misma letra que en el árbol y lo que sigue en chico,
    /// los dos centrados en el alto del recuadro.
    /// </summary>
    public static void DrawTicketRef(Graphics g, string number, string rest, Rectangle area, Color ink, Color dim)
    {
        const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;
        area.Height = Math.Max(area.Height, Bold.Height);
        int width = TextRenderer.MeasureText(g, number, Bold, Size.Empty, flags).Width;
        TextRenderer.DrawText(g, number, Bold, area, ink, flags | TextFormatFlags.EndEllipsis);
        if (area.Width > width)
            TextRenderer.DrawText(g, rest, Small, new Rectangle(area.X + width, area.Y, area.Width - width, area.Height), dim, flags | TextFormatFlags.EndEllipsis);
    }

    /// <summary>Versión de un color de acento que se lee como texto: más clara en oscuro, más intensa en claro.</summary>
    public static Color Strong(Color c) => IsLight ? Mix(Color.Black, 45, c) : Mix(Color.White, 70, c);

    public static ToolStripRenderer Renderer => new ToolStripProfessionalRenderer(new MenuColors()) { RoundedEdges = false };

    private sealed class MenuColors : ProfessionalColorTable
    {
        public override Color MenuItemPressedGradientBegin => Control;
        public override Color MenuItemPressedGradientMiddle => Control;
        public override Color MenuItemPressedGradientEnd => Control;
        // fondo de la tilde del menú: la tilde del sistema es negra, así que se la apoya sobre un color claro
        public override Color CheckBackground => Color.FromArgb(150, 180, 255);
        public override Color CheckSelectedBackground => Color.FromArgb(170, 196, 255);
        public override Color CheckPressedBackground => Color.FromArgb(150, 180, 255);
        public override Color ToolStripGradientBegin => Panel;
        public override Color ToolStripGradientMiddle => Panel;
        public override Color ToolStripGradientEnd => Panel;
        public override Color ToolStripBorder => Back;
        public override Color ToolStripDropDownBackground => Control;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Accent;
        public override Color MenuItemSelected => Selected;
        public override Color MenuItemSelectedGradientBegin => Selected;
        public override Color MenuItemSelectedGradientEnd => Selected;
        public override Color ImageMarginGradientBegin => Control;
        public override Color ImageMarginGradientMiddle => Control;
        public override Color ImageMarginGradientEnd => Control;
        public override Color ButtonSelectedHighlight => Hover;
        public override Color ButtonSelectedGradientBegin => Hover;
        public override Color ButtonSelectedGradientMiddle => Hover;
        public override Color ButtonSelectedGradientEnd => Hover;
        public override Color ButtonSelectedBorder => Border;
        public override Color ButtonPressedGradientBegin => Pressed;
        public override Color ButtonPressedGradientMiddle => Pressed;
        public override Color ButtonPressedGradientEnd => Pressed;
        public override Color ButtonCheckedGradientBegin => Pressed;
        public override Color ButtonCheckedGradientMiddle => Pressed;
        public override Color ButtonCheckedGradientEnd => Pressed;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Panel;
        public override Color StatusStripGradientBegin => Panel;
        public override Color StatusStripGradientEnd => Panel;
        public override Color GripDark => Border;
        public override Color GripLight => Panel;
    }
}
