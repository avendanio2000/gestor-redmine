using System.Drawing.Drawing2D;

namespace RedmineGestor.Ui;

/// <summary>
/// Índice de miniaturas, como el panel "Páginas" de Word, dibujado como una tarjeta de bordes redondeados: la página
/// actual queda marcada y un clic lleva a esa página. Las miniaturas se piden de a una y solo las que se ven, para no
/// trabar la ventana en documentos largos.
/// </summary>
internal sealed class ThumbnailStrip : Control
{
    private readonly Dictionary<int, (Image Image, int Width)> _images = new(); // Width: el ancho para el que se pidió
    private readonly Dictionary<int, long> _retry = new(); // las que no salieron: cuándo volver a intentar
    private readonly VScrollBar _scroll = new();
    private readonly System.Windows.Forms.Timer _next = new() { Interval = 30 };
    private int _count, _current;
    private bool _busy;
    private double _tall; // alto/ancho de la hoja más alta vista (0 = todavía no se sabe)

    /// <summary>De dónde salen las miniaturas.</summary>
    public ReaderView? Source { get; set; }

    /// <summary>Clic en una miniatura: número de página, desde 1.</summary>
    public event Action<int>? Picked;

    // en tema claro, un gris bien marcado para que las hojas blancas se despeguen del fondo
    internal static Color Ground => Theme.IsLight ? Color.FromArgb(176, 180, 189) : Theme.Panel;
    internal static Color Edge => Theme.IsLight ? Color.FromArgb(128, 133, 144) : Theme.Border;

    /// <summary>Color de lo que rodea a la tarjeta: la barra de botones y los márgenes de la ventana de lectura.</summary>
    internal static Color Frame => Theme.IsLight ? Color.FromArgb(212, 216, 224) : Theme.Control;

    public ThumbnailStrip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Frame;
        Controls.Add(_scroll);
        _scroll.ValueChanged += (_, _) => Invalidate();
        _next.Tick += (_, _) => DrawNext();
        _next.Start();
    }

    private static int Radius => Theme.S(10);

    /// <summary>La tarjeta, con un margen alrededor (a la derecha lo pone el divisor).</summary>
    private Rectangle Card => new(Theme.S(6), Theme.S(6), Math.Max(1, Width - Theme.S(6)), Math.Max(1, Height - Theme.S(12)));

    private int ThumbWidth => Math.Max(40, Card.Width - _scroll.Width - 2 * Theme.S(13));
    // el lugar de cada una sigue la forma de las hojas: las apaisadas (diapositivas) no dejan huecos
    private int ThumbHeight => (int)(ThumbWidth * (_tall > 0 ? _tall : 1.414));
    private int Cell => ThumbHeight + Theme.S(28);
    private Rectangle ThumbRect(int page)
        => new(Card.X + (Card.Width - _scroll.Width - ThumbWidth) / 2, Card.Y + Theme.S(8) + (page - 1) * Cell - _scroll.Value, ThumbWidth, ThumbHeight);

    /// <summary>Actualiza cuántas páginas hay y cuál se está viendo.</summary>
    public void Follow(int count, int current)
    {
        if (count != _count)
        {
            _count = count;
            UpdateScroll();
        }
        if (current == _current) return;
        _current = current;
        ShowCurrent();
        Invalidate();
    }

    private void ShowCurrent()
    {
        if (_current <= 0) return;
        var r = ThumbRect(_current);
        if (r.Top < Card.Top || r.Bottom + Theme.S(20) > Card.Bottom)
            ScrollTo(_scroll.Value + r.Top - Card.Top - Math.Max(Theme.S(8), (Card.Height - Cell) / 2));
    }

    private int ContentHeight => Theme.S(8) + _count * Cell;

    private void UpdateScroll()
    {
        _scroll.Enabled = ContentHeight > Card.Height;
        _scroll.Maximum = Math.Max(0, ContentHeight);
        _scroll.LargeChange = Math.Max(1, Card.Height);
        _scroll.SmallChange = Math.Max(1, Cell / 4);
        ScrollTo(_scroll.Value);
        Invalidate();
    }

    private void ScrollTo(int value) => _scroll.Value = Math.Clamp(value, 0, Math.Max(0, ContentHeight - Card.Height));

    // una miniatura por vez: la primera visible que falte o que haya quedado de otro ancho
    private void DrawNext()
    {
        if (_busy || !Visible || Source is not { } source) return;
        for (int page = 1; page <= _count; page++)
        {
            var r = ThumbRect(page);
            if (r.Bottom < 0 || r.Top > Height) continue;
            if (_images.TryGetValue(page, out var made) && Math.Abs(made.Width - ThumbWidth) <= Theme.S(12)) continue;
            if (_retry.TryGetValue(page, out var when) && Environment.TickCount64 < when) continue;
            _busy = true; // pedirle la imagen a Word deja pasar mensajes de Windows
            try
            {
                int width = ThumbWidth;
                if (source.Thumbnail(page, width) is { } image)
                {
                    if (_images.TryGetValue(page, out var old)) old.Image.Dispose();
                    _images[page] = (image, width);
                    Learn((double)image.Height / Math.Max(1, image.Width));
                }
                else _retry[page] = Environment.TickCount64 + 800;
            }
            finally { _busy = false; }
            if (!IsDisposed) Invalidate();
            return;
        }
    }

    private void Learn(double shape)
    {
        shape = Math.Clamp(shape, 0.5, 1.5);
        if (shape <= _tall + 0.01) return;
        _tall = shape;
        UpdateScroll();
        ShowCurrent();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        var card = Card;
        // la barra va dentro de la tarjeta, sin pisar las esquinas redondeadas
        _scroll.Bounds = new Rectangle(card.Right - _scroll.Width - Theme.S(3), card.Y + Radius, _scroll.Width, Math.Max(0, card.Height - 2 * Radius));
        UpdateScroll();
        ShowCurrent();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var card = Card;
        var outline = new RectangleF(card.X + 0.5f, card.Y + 0.5f, card.Width - 1.5f, card.Height - 1.5f);
        Theme.FillRound(g, outline, 10, Ground, Edge);
        g.SmoothingMode = SmoothingMode.None;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.SetClip(Rectangle.Inflate(card, -2, -2));
        for (int page = 1; page <= _count; page++)
        {
            var r = ThumbRect(page);
            if (r.Bottom + Theme.S(20) < 0 || r.Top > Height) continue;
            var sheet = r;
            if (_images.TryGetValue(page, out var made))
            {
                // entera y sin deformar, centrada en su lugar
                double scale = Math.Min((double)r.Width / made.Image.Width, (double)r.Height / made.Image.Height);
                var size = new Size((int)Math.Round(made.Image.Width * scale), (int)Math.Round(made.Image.Height * scale));
                sheet = new Rectangle(r.X + (r.Width - size.Width) / 2, r.Y + (r.Height - size.Height) / 2, size.Width, size.Height);
                g.DrawImage(made.Image, sheet);
            }
            else g.FillRectangle(Brushes.White, sheet);
            bool current = page == _current;
            using (var border = new Pen(current ? Theme.Accent : Edge, current ? Theme.S(3) : 1))
                g.DrawRectangle(border, Rectangle.Inflate(sheet, current ? Theme.S(2) : 0, current ? Theme.S(2) : 0));
            TextRenderer.DrawText(g, page.ToString(), Theme.Tiny, new Rectangle(r.X, r.Bottom + Theme.S(3), r.Width, Theme.S(18)),
                Theme.IsLight ? current ? Theme.Highlight : Theme.TextMain : current ? Theme.Accent : Theme.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !Card.Contains(e.Location)) return;
        int page = (e.Y - Card.Y + _scroll.Value - Theme.S(8)) / Cell + 1;
        if (page >= 1 && page <= _count) Picked?.Invoke(page);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollTo(_scroll.Value - Math.Sign(e.Delta) * Cell / 2);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _next.Dispose();
            foreach (var made in _images.Values) made.Image.Dispose();
            _images.Clear();
        }
        base.Dispose(disposing);
    }
}
