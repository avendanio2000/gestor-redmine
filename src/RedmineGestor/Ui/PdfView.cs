using System.Drawing.Drawing2D;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Vista previa de un PDF: las páginas una debajo de otra, al ancho del panel, con una sola barra vertical (se dibuja
/// a mano, como el árbol). Se vuelven a dibujar cuando cambia el ancho, para que el texto se vea nítido.
/// </summary>
internal sealed class PdfView : Control
{
    private const int Gap = 8;

    private readonly int _maxPages; // cuántas se dibujan (cada una ocupa memoria)

    private readonly string _path;

    private readonly List<Image> _pages = new();
    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right, SmallChange = 40 };
    private readonly System.Windows.Forms.Timer _redraw = new() { Interval = 400 };
    private CancellationTokenSource? _cts;
    private string _note = "Leyendo el PDF…";
    private int _renderedWidth;
    private int _contentHeight;
    private (int Page, RectangleF Region)? _selection;
    private (int Page, Point Start)? _drag;
    private readonly HScrollBar _across = new() { Dock = DockStyle.Bottom, SmallChange = 40, Visible = false };
    private float _zoom = 1f;                 // 1 = al ancho del panel (así se ve siempre en la vista previa)
    private int _shown = 1, _shownAt = -1;    // última página pedida y desplazamiento en que quedó

    public PdfView(string path, int maxPages = 20)
    {
        _path = path;
        _maxPages = maxPages;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Dock = DockStyle.Fill;
        BackColor = Theme.Control;
        Controls.Add(_scroll);
        Controls.Add(_across);
        _scroll.ValueChanged += (_, _) => Invalidate();
        _across.ValueChanged += (_, _) => Invalidate();
        _redraw.Tick += (_, _) =>
        {
            _redraw.Stop();
            if (Math.Abs(PageWidth - _renderedWidth) > 30) _ = RenderAsync();
        };
    }

    public string PdfPath => _path;

    /// <summary>Zona marcada con el mouse (página y proporciones 0..1), para leerla en voz alta.</summary>
    public (int Page, RectangleF Region)? Selection => _selection;

    private Rectangle PageRect(int index)
    {
        int y = Gap - _scroll.Value;
        for (int i = 0; i < index; i++) y += HeightOf(_pages[i]) + Gap;
        return new Rectangle(PageLeft, y, PageWidth, HeightOf(_pages[index]));
    }

    /// <summary>Lugar a lo ancho: el del panel menos la barra y los márgenes.</summary>
    private int Room => Width - _scroll.Width - 2 * Gap;

    /// <summary>Ancho en píxeles de una página, según el zoom.</summary>
    private int PageWidth => Math.Max(200, (int)(Room * _zoom));

    // centrada si se achicó; si se agrandó, según la barra horizontal
    private int PageLeft => _zoom < 1 ? Gap + Math.Max(0, (Room - PageWidth) / 2) : Gap - _across.Value;

    private int ViewHeight => Height - (_across.Visible ? _across.Height : 0);

    /// <summary>Zoom respecto del ancho del panel, entre 0,5 y 3.</summary>
    public float Zoom
    {
        get => _zoom;
        set
        {
            value = Math.Clamp(MathF.Round(value, 1), 0.5f, 3f);
            if (value == _zoom) return;
            double where = _contentHeight > 0 ? (double)_scroll.Value / _contentHeight : 0;
            _zoom = value;
            UpdateScroll();
            ScrollTo((int)(where * _contentHeight));
            if (_renderedWidth == 0) return;
            _redraw.Stop();
            _redraw.Start(); // se vuelve a dibujar al tamaño nuevo, para que quede nítido
        }
    }

    /// <summary>Páginas dibujadas (en documentos largos, las primeras).</summary>
    public int PageCount => _pages.Count;

    /// <summary>La página dibujada (desde 1), o null si todavía no está.</summary>
    public Image? PageImage(int page) => page >= 1 && page <= _pages.Count ? _pages[page - 1] : null;

    /// <summary>La página que se está viendo (desde 1; 0 si todavía no hay).</summary>
    public int CurrentPage()
    {
        if (_pages.Count == 0) return 0;
        // si no se movió desde que se pidió una página, es esa (la última no siempre llega arriba)
        if (_scroll.Value == _shownAt && _shown <= _pages.Count) return _shown;
        int y = Gap - _scroll.Value;
        for (int i = 0; i < _pages.Count; i++)
        {
            y += HeightOf(_pages[i]) + Gap;
            if (y > ViewHeight / 3) return i + 1;
        }
        return _pages.Count;
    }

    /// <summary>Lleva la vista al comienzo de esa página.</summary>
    public void ShowPage(int page)
    {
        if (_pages.Count == 0) return;
        page = Math.Clamp(page, 1, _pages.Count);
        ScrollTo(_pages.Take(page - 1).Sum(p => HeightOf(p) + Gap));
        _shown = page;
        _shownAt = _scroll.Value;
    }

    private void ScrollTo(int value) => _scroll.Value = Math.Clamp(value, 0, Math.Max(0, _contentHeight - ViewHeight));

    private int HeightOf(Image page) => (int)((long)PageWidth * page.Height / Math.Max(1, page.Width));

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        BeginInvoke(() => _ = RenderAsync());
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateScroll();
        if (_renderedWidth > 0)
        {
            _redraw.Stop();
            _redraw.Start();
        }
    }

    private async Task RenderAsync()
    {
        if (IsDisposed) return;
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        int width = PageWidth;
        _renderedWidth = width;
        var progress = new Progress<PdfPageImage>(page =>
        {
            if (cts == _cts && !IsDisposed) AddPage(page);
        });
        try
        {
            // al doble de resolución y reducido al mostrar: la letra chica se lee mucho mejor
            await Task.Run(() =>
            {
                try { PdfRenderer.Render(_path, Math.Min(2 * width, 2000), _maxPages, progress, cts.Token); }
                catch (OperationCanceledException) when (cts.Token.IsCancellationRequested)
                {
                    // se cambió de documento: se atrapa acá; si saliera del hilo, Visual Studio se detiene como si fuera un error
                }
            });
        }
        catch (Exception ex)
        {
            if (cts != _cts || IsDisposed) return;
            _note = "No se pudo mostrar el PDF (¿tiene contraseña o está dañado?). Usá Abrir.\n" + ex.Message;
            Invalidate();
        }
    }

    private void AddPage(PdfPageImage page)
    {
        var image = Image.FromStream(new MemoryStream(page.Png));
        if (page.Index < _pages.Count)
        {
            _pages[page.Index].Dispose();
            _pages[page.Index] = image;
        }
        else _pages.Add(image);
        _note = page.Total > _maxPages ? $"Se muestran {_maxPages} de {page.Total} páginas. Usá Abrir para verlo completo."
            : page.Total == 1 ? "1 página" : $"{page.Total} páginas";
        UpdateScroll();
    }

    private void UpdateScroll()
    {
        _contentHeight = Gap + _pages.Sum(p => HeightOf(p) + Gap) + Theme.Small.Height + 2 * Gap;
        bool wide = _zoom > 1 && PageWidth > Room;
        _across.Visible = wide;
        if (wide)
        {
            _across.Maximum = PageWidth + 2 * Gap;
            _across.LargeChange = Math.Max(1, Width - _scroll.Width);
            _across.Value = Math.Clamp(_across.Value, 0, Math.Max(0, _across.Maximum - _across.LargeChange));
        }
        else _across.Value = 0;
        _scroll.Enabled = _contentHeight > ViewHeight;
        _scroll.Maximum = Math.Max(0, _contentHeight);
        _scroll.LargeChange = Math.Max(1, ViewHeight);
        ScrollTo(_scroll.Value);
        Invalidate();
    }

    private void ScrollBy(int delta)
    {
        if (_scroll.Enabled) ScrollTo(_scroll.Value + delta);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        int width = PageWidth, y = Gap - _scroll.Value;
        foreach (var page in _pages)
        {
            int height = HeightOf(page);
            if (y + height > 0 && y < Height)
            {
                var r = new Rectangle(PageLeft, y, width, height);
                g.FillRectangle(Brushes.White, r);
                g.DrawImage(page, r);
                if (_selection is { } s && _pages.IndexOf(page) == s.Page) RegionSelection.Draw(g, r, s.Region);
            }
            y += height + Gap;
        }
        var note = _pages.Count == 0
            ? new Rectangle(Gap, 0, Room, Height)
            : new Rectangle(Gap, y, Room, Theme.Small.Height + 2 * Gap);
        TextRenderer.DrawText(g, _note, Theme.Small, note, Theme.TextDim,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollBy(-Math.Sign(e.Delta) * 90);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        _selection = null;
        _drag = null;
        for (int i = 0; i < _pages.Count; i++)
            if (PageRect(i).Contains(e.Location)) { _drag = (i, e.Location); break; }
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = Cursors.Cross;
        if (_drag is not { } d || e.Button != MouseButtons.Left || d.Page >= _pages.Count) return;
        _selection = RegionSelection.From(d.Start, e.Location, PageRect(d.Page)) is { } region ? (d.Page, region) : null;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _drag = null;
    }

    protected override bool IsInputKey(Keys keyData)
        => keyData is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) { _selection = null; Invalidate(); }
        else if (e.KeyCode == Keys.Down) ScrollBy(40);
        else if (e.KeyCode == Keys.Up) ScrollBy(-40);
        else if (e.KeyCode == Keys.PageDown) ScrollBy(Height - 40);
        else if (e.KeyCode == Keys.PageUp) ScrollBy(40 - Height);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts?.Cancel();
            _redraw.Dispose();
            foreach (var page in _pages) page.Dispose();
        }
        base.Dispose(disposing);
    }
}
