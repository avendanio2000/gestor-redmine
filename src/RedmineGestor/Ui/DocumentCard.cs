using System.Drawing.Drawing2D;

namespace RedmineGestor.Ui;

/// <summary>
/// Tarjeta de bordes redondeados para el documento de la ventana de lectura, pareja con la de las miniaturas. La vista
/// va en <see cref="Surface"/>, recortada con las mismas esquinas (así también se redondea la ventana de Word, que es
/// de otro programa).
/// </summary>
internal sealed class DocumentCard : Control
{
    private const int Radius = 10;

    private bool _sideShown;

    /// <summary>Panel donde se pone la vista.</summary>
    public Panel Surface { get; } = new() { BackColor = ThumbnailStrip.Ground };

    public DocumentCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = ThumbnailStrip.Frame;
        Controls.Add(Surface);
        Surface.SizeChanged += (_, _) => RoundSurface();
    }

    /// <summary>Con las miniaturas a la izquierda, el margen de ese lado lo pone el divisor.</summary>
    public bool SideShown
    {
        get => _sideShown;
        set
        {
            _sideShown = value;
            Place();
            Invalidate();
        }
    }

    private Rectangle Card
    {
        get
        {
            int left = _sideShown ? 0 : Theme.S(6), margin = Theme.S(6);
            return new Rectangle(left, margin, Math.Max(1, Width - left - margin), Math.Max(1, Height - 2 * margin));
        }
    }

    private void Place() => Surface.Bounds = Rectangle.Inflate(Card, -2, -2);

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Place();
    }

    private void RoundSurface()
    {
        if (Surface.Width <= 0 || Surface.Height <= 0) return;
        using var path = Rounded(new Rectangle(Point.Empty, Surface.Size), Radius - 2);
        var old = Surface.Region;
        Surface.Region = new Region(path);
        old?.Dispose();
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        int d = 2 * radius;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var card = Card;
        Theme.FillRound(g, new RectangleF(card.X + 0.5f, card.Y + 0.5f, card.Width - 1.5f, card.Height - 1.5f), Radius, ThumbnailStrip.Ground, ThumbnailStrip.Edge);
    }
}
