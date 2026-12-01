using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Ventana de lectura: el documento, PDF o imagen de la vista previa, en grande y con forma de hoja. Es la misma
/// vista, que se muda acá mientras la ventana está abierta (ver <see cref="PreviewPane.LendTo"/>), así que pasar
/// página, zoom, selección, lectura en voz alta y marca de la palabra funcionan igual. A la izquierda, si el
/// documento tiene páginas, un índice de miniaturas de ancho ajustable; abajo, si se pide, el panel de resumen (el
/// mismo de la vista previa, que también se muda).
/// </summary>
internal sealed class PageReader : Form
{
    private const string Previous = "", Following = "", Play = "", StopGlyph = "", Gear = "";
    private const string Smaller = "", Larger = "", SidePanel = "", Summary = "";

    private readonly PreviewPane _preview;
    private readonly ReadAloudButtons _reading;
    private readonly SummaryPanel _summary;
    private readonly AppConfig _cfg;
    private readonly DocumentCard _card = new() { Dock = DockStyle.Fill };
    private readonly Panel _surface; // dentro de la tarjeta: ahí se muda la vista
    private readonly SplitContainer _split = new() // documento arriba, resumen abajo
    {
        Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2, SplitterWidth = 5,
        BackColor = ThumbnailStrip.Frame, Panel2Collapsed = true,
    };
    private readonly ThumbnailStrip _thumbs = new() { Dock = DockStyle.Left };
    private readonly Splitter _grip = new() { Dock = DockStyle.Left, BackColor = ThumbnailStrip.Frame };
    private readonly Font _icons = new("Segoe MDL2 Assets", 10F);
    private readonly ToolTip _tip = new();
    private readonly System.Windows.Forms.Timer _watch = new() { Interval = 700 }; // la página cambia también con la barra de desplazamiento
    private readonly Label _page = Caption(110), _zoom = Caption(44);
    private readonly Button _side, _previous, _following, _fit, _play, _summaryButton;
    private readonly bool _paged, _summaryAtStart;
    private ReaderView? _view;
    private bool _withSide, _withSummary;
    private Control? _summaryHome;     // de dónde salió el panel de resumen (null si no se mudó)
    private PictureBox? _summaryCover; // la foto que queda en su lugar

    public PageReader(PreviewPane preview, ReadAloudButtons reading, SummaryPanel summary, bool summaryOpen, AppConfig cfg, string title, Form owner)
    {
        _preview = preview;
        _reading = reading;
        _summary = summary;
        _summaryAtStart = summaryOpen;
        _cfg = cfg;
        _paged = preview.ShowsPages;
        _withSide = _paged && cfg.ReaderThumbnails;
        Text = title;
        BackColor = Theme.Back;
        ShowInTaskbar = false;
        MinimizeBox = false;
        ShowIcon = false;
        KeyPreview = true;
        _split.Panel1.BackColor = ThumbnailStrip.Frame;
        _split.Panel2.BackColor = Theme.Back;
        _surface = _card.Surface;
        _split.Panel1.Controls.Add(_card);

        _thumbs.Width = Math.Clamp(cfg.ReaderThumbsWidth > 0 ? cfg.ReaderThumbsWidth : Theme.S(150), MinThumbs, MaxThumbs);
        _grip.Width = Theme.S(6);
        _grip.MinSize = MinThumbs;
        _grip.MinExtra = Theme.S(320);
        _thumbs.Visible = _grip.Visible = _card.SideShown = _withSide;

        // por defecto una hoja vertical casi del alto de la pantalla; después, como la haya dejado el usuario.
        // El índice se suma al costado, sin achicar la hoja
        var area = Screen.FromControl(owner).WorkingArea;
        int height = cfg.ReaderHeight > 0 ? cfg.ReaderHeight : (int)(area.Height * 0.94);
        int width = cfg.ReaderWidth > 0 ? cfg.ReaderWidth : Math.Min(Theme.S(720), (int)(height * 0.85));
        if (_withSide) width += SideWidth;
        MinimumSize = new Size(Math.Min(Theme.S(540), area.Width), Math.Min(Theme.S(360), area.Height));
        Size = new Size(Math.Min(width, area.Width), Math.Min(height, area.Height));
        StartPosition = FormStartPosition.Manual;
        Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, WrapContents = false, BackColor = ThumbnailStrip.Frame,
            Padding = new Padding(Theme.S(6), Theme.S(5), Theme.S(6), Theme.S(5)),
        };
        _side = IconButton(SidePanel, "Mostrar u ocultar las miniaturas de las páginas");
        _side.Margin = new Padding(0, 0, Theme.S(12), 0);
        _previous = IconButton(Previous, "Página anterior");
        _following = IconButton(Following, "Página siguiente");
        var smaller = IconButton(Smaller, "Achicar");
        var larger = IconButton(Larger, "Agrandar");
        _fit = DarkControls.Button("Ancho");
        _fit.Font = Theme.Tiny;
        _fit.AutoSize = false;
        _fit.Size = new Size(Theme.S(52), Theme.S(26));
        _fit.Padding = Padding.Empty;
        _fit.Margin = new Padding(0, 0, Theme.S(4), 0);
        _summaryButton = IconButton(Summary, "Resumen del documento");
        _play = IconButton(Play, "Leer en voz alta");
        var voices = IconButton(Gear, "Elegir la voz");
        _summaryButton.Margin = new Padding(Theme.S(14), 0, Theme.S(4), 0);
        smaller.Margin = new Padding(Theme.S(10), 0, 0, 0);
        bar.Controls.AddRange(new Control[] { _side, _previous, _following, _page, smaller, _zoom, larger, _fit, _summaryButton, _play, voices });
        _side.Visible = _previous.Visible = _following.Visible = _page.Visible = _paged;
        PaintSideButton();
        PaintSummaryButton();

        _side.Click += (_, _) => ToggleSide();
        _previous.Click += (_, _) => Turn(-1);
        _following.Click += (_, _) => Turn(1);
        smaller.Click += (_, _) => { _view?.ZoomBy(-1); Sync(); };
        larger.Click += (_, _) => { _view?.ZoomBy(1); Sync(); };
        _fit.Click += (_, _) => { _view?.Fit(); Sync(); };
        _summaryButton.Click += async (_, _) =>
        {
            ShowSummary(!_withSummary);
            // igual que en la vista previa: pedirlo con el botón lo genera si no había
            if (_withSummary && !_summary.HasSummary && _summary.StartsByItself) await _summary.GenerateAsync();
        };
        _play.Click += async (_, _) =>
        {
            var started = _reading.ToggleAsync();
            Sync();
            await started;
        };
        voices.Click += (_, _) => _reading.ShowVoices(voices);
        _thumbs.Picked += page => { _view?.ShowPage(page); Sync(); };
        _watch.Tick += (_, _) => Sync();
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && _view?.WantsEscape != true) Close(); };
        _preview.LentClosed += OnLentClosed;
        _summary.CloseRequested += OnSummaryClosed;

        // mientras se arrastra un divisor, la ventana de Word no se interpone
        foreach (var divider in new Control[] { _grip, _split })
        {
            divider.MouseDown += (_, _) => _view?.Suspend();
            divider.MouseUp += (_, _) => divider.BeginInvoke(() => _view?.Resume());
        }
        _grip.SplitterMoved += (_, _) =>
        {
            if (_thumbs.Width > MaxThumbs) _thumbs.Width = MaxThumbs;
            _cfg.ReaderThumbsWidth = _thumbs.Width;
            _cfg.Save();
        };
        _split.OnUserMove(() => { _cfg.ReaderSummaryHeight = _split.Panel2.Height; _cfg.Save(); });

        // se acoplan de atrás hacia adelante: la barra arriba, el índice y su divisor a la izquierda y el resto
        Controls.Add(_split);
        Controls.Add(_grip);
        Controls.Add(_thumbs);
        Controls.Add(bar);
    }

    private static int MinThumbs => Theme.S(110);
    private static int MaxThumbs => Theme.S(360);
    private int SideWidth => _thumbs.Width + _grip.Width;

    private static Label Caption(int width) => new()
    {
        AutoSize = false, Size = new Size(Theme.S(width), Theme.S(26)), Margin = Padding.Empty,
        TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.TextDim, Font = Theme.Tiny,
    };

    private Button IconButton(string glyph, string tip)
    {
        var b = DarkControls.Button(glyph);
        b.Font = _icons;
        b.AutoSize = false;
        b.Size = new Size(Theme.S(30), Theme.S(26));
        b.Padding = Padding.Empty;
        b.Margin = new Padding(0, 0, Theme.S(4), 0);
        _tip.SetToolTip(b, tip);
        return b;
    }

    private static void PaintToggle(Button b, bool on, bool marked)
    {
        b.BackColor = on ? Theme.Accent : Theme.Control;
        b.ForeColor = on ? Color.White : Theme.Text;
        b.FlatAppearance.BorderColor = on || marked ? Theme.Accent : Theme.Border;
        b.FlatAppearance.MouseOverBackColor = on ? Theme.AccentHover : Theme.Hover;
    }

    private void PaintSideButton() => PaintToggle(_side, _withSide, false);

    // como en la vista previa: relleno si el panel está abierto; con borde de color si ya hay resumen guardado
    private void PaintSummaryButton() => PaintToggle(_summaryButton, _withSummary, _summary.HasSummary);

    // la ventana crece o se achica lo que ocupa el índice, sin salirse de la pantalla
    private void ToggleSide()
    {
        _withSide = !_withSide;
        _cfg.ReaderThumbnails = _withSide;
        _cfg.Save();
        PaintSideButton();
        _thumbs.Visible = _grip.Visible = _card.SideShown = _withSide;
        if (WindowState == FormWindowState.Normal)
        {
            var area = Screen.FromControl(this).WorkingArea;
            int width = Math.Clamp(Width + (_withSide ? SideWidth : -SideWidth), MinimumSize.Width, area.Width);
            int left = Math.Clamp(Left - (width - Width) / 2, area.X, Math.Max(area.X, area.Right - width));
            SetBounds(left, Top, width, Height);
        }
        Sync();
    }

    // el panel de resumen es el de la vista previa: se muda la primera vez que se lo muestra y vuelve al cerrar
    private void ShowSummary(bool show)
    {
        if (show && _summaryHome == null && _summary.Parent is { } home)
        {
            if (home.Visible && Owner is { } main) _summaryCover = WindowImage.Cover(main, home, home.ClientRectangle);
            _summaryHome = home;
            _split.Panel2.Controls.Add(_summary);
        }
        _withSummary = show;
        _split.Panel2Collapsed = !show;
        if (show)
        {
            int wanted = _cfg.ReaderSummaryHeight > 0 ? _cfg.ReaderSummaryHeight : Theme.S(250);
            int tall = Math.Clamp(wanted, Theme.S(90), Math.Max(Theme.S(90), _split.Height - Theme.S(160)));
            _split.Place(_split.Height - _split.SplitterWidth - tall);
        }
        PaintSummaryButton();
    }

    private void ReturnSummary()
    {
        if (_summaryHome == null) return;
        _summaryHome.Controls.Add(_summary);
        _summaryHome = null;
        _summaryCover?.Image?.Dispose();
        _summaryCover?.Dispose();
        _summaryCover = null;
    }

    private void OnSummaryClosed(object? sender, EventArgs e) => ShowSummary(false);

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Update(); // la barra se dibuja antes de mudar la vista
        try
        {
            _view = _preview.LendTo(_surface);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "No se pudo pasar el documento a la ventana de lectura.\n" + ex.Message, "Lectura", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        if (_view == null)
        {
            Close();
            return;
        }
        if (_summaryAtStart) ShowSummary(true); // estaba a la vista en el panel: se lo ve acá
        _fit.Text = _view.FitName;
        _tip.SetToolTip(_fit, _view.FitTip);
        _thumbs.Source = _view;
        Sync();
        _watch.Start();
    }

    private void Turn(int step)
    {
        if (_view == null) return;
        _view.ShowPage(_view.CurrentPage() + step);
        Sync();
    }

    // número de página, miniatura marcada, zoom, resumen guardado y estado de la lectura
    private void Sync()
    {
        if (_view == null || IsDisposed) return;
        if (_view.HasPages)
        {
            int page = _view.CurrentPage(), total = _view.PageCount;
            _page.Text = total > 0 ? $"Página {page} de {total}" : "Cargando…";
            _thumbs.Follow(total, page);
        }
        int zoom = _view.ZoomPercent;
        if (zoom > 0) _zoom.Text = zoom + " %";
        PaintSummaryButton();
        bool reading = _reading.IsReading;
        var glyph = reading ? StopGlyph : Play;
        var tip = reading ? "Detener la lectura" : _view.PlayTip;
        _play.Text = glyph;
        if (_tip.GetToolTip(_play) != tip) _tip.SetToolTip(_play, tip);
    }

    private void OnLentClosed(object? sender, EventArgs e)
    {
        _view = null;
        _thumbs.Source = null;
        if (IsHandleCreated) BeginInvoke(Close);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        // se la deja de ver enseguida: devolver un documento pesado a la vista previa puede tardar
        Opacity = 0;
        _watch.Stop();
        _preview.LentClosed -= OnLentClosed;
        _summary.CloseRequested -= OnSummaryClosed;
        _thumbs.Source = null;
        _view = null;
        _reading.Stop();
        ReturnSummary();       // antes de que se destruyan los paneles donde están
        _preview.ReturnLent();
        if (WindowState != FormWindowState.Normal) return;
        _cfg.ReaderWidth = Width - (_withSide ? SideWidth : 0);
        _cfg.ReaderHeight = Height;
        _cfg.Save();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _watch.Dispose();
            _icons.Dispose();
            _tip.Dispose();
        }
        base.Dispose(disposing);
    }
}
