using System.Drawing.Drawing2D;

namespace RedmineGestor.Ui;

/// <summary>
/// Lo que la ventana de lectura sabe hacer con lo que le mudan desde la vista previa (documento de Word, PDF o
/// imagen). Es siempre la misma vista de la vista previa: se muda con <see cref="Lend"/> y vuelve con
/// <see cref="Return"/>, conservando selección, lectura en voz alta y marcado.
/// </summary>
internal abstract class ReaderView
{
    public abstract void Lend(Panel surface);
    public abstract void Return();

    /// <summary>false en lo que no se divide en páginas (imágenes).</summary>
    public virtual bool HasPages => true;
    public virtual int PageCount => 0;
    public virtual int CurrentPage() => 0;
    public virtual void ShowPage(int page) { }

    /// <summary>Miniatura de una página (desde 1) de ese ancho; null si todavía no se puede.</summary>
    public virtual Image? Thumbnail(int page, int width) => null;

    public abstract int ZoomPercent { get; }
    public abstract void ZoomBy(int step);
    public abstract void Fit();
    public virtual string FitName => "Ancho";
    public virtual string FitTip => "Ajustar la hoja al ancho de la ventana";
    public virtual string PlayTip => "Leer en voz alta (la zona marcada, o todo el documento)";

    /// <summary>true si Esc tiene algo que hacer dentro de la vista antes que cerrar la ventana.</summary>
    public virtual bool WantsEscape => false;

    /// <summary>Mientras se arrastra un divisor de la ventana de lectura (lo usa Word, que es de otro programa).</summary>
    public virtual void Suspend() { }
    public virtual void Resume() { }

    /// <summary>Copia reducida de una imagen, con buen suavizado.</summary>
    public static Bitmap Shrink(Image source, int width)
    {
        int height = Math.Max(1, (int)((long)width * source.Height / Math.Max(1, source.Width)));
        var small = new Bitmap(width, height);
        using var g = Graphics.FromImage(small);
        g.Clear(Color.White);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(source, new Rectangle(0, 0, width, height));
        return small;
    }
}

internal sealed class WordReaderView : ReaderView
{
    private readonly WordView _word;
    private int _total;

    public WordReaderView(WordView word) => _word = word;

    public override void Lend(Panel surface)
    {
        _word.Lend(surface);
        _total = _word.PageCount;
    }

    public override void Return() => _word.Return();
    public override void Suspend() => _word.Suspend();
    public override void Resume() => _word.Resume();
    public override int PageCount => _total > 0 ? _total : _total = _word.PageCount;
    public override int CurrentPage() => _word.CurrentPage();
    public override void ShowPage(int page) => _word.ShowPage(page);
    public override Image? Thumbnail(int page, int width) => _word.PageImage(page, width);
    public override int ZoomPercent => _word.ZoomPercent;
    public override void ZoomBy(int step) => _word.SetZoom(_word.ZoomPercent + 10 * step);
    public override void Fit() => _word.FitWidth();
    public override string PlayTip => "Leer en voz alta (la selección, o desde esta página)";
}

internal sealed class PdfReaderView : ReaderView
{
    private readonly PdfView _pdf;
    private Control? _home;

    public PdfReaderView(PdfView pdf) => _pdf = pdf;

    public override void Lend(Panel surface)
    {
        int page = _pdf.CurrentPage();
        _home = _pdf.Parent;
        _pdf.BackColor = ThumbnailStrip.Ground; // entre páginas, el mismo gris que las miniaturas
        surface.Controls.Add(_pdf);
        _pdf.BringToFront();
        _pdf.ShowPage(page);
        _pdf.Focus();
    }

    public override void Return()
    {
        if (_home == null || _pdf.IsDisposed) return;
        int page = _pdf.CurrentPage();
        _pdf.Zoom = 1f;
        _pdf.BackColor = Theme.Control;
        _home.Controls.Add(_pdf);
        _home = null;
        _pdf.ShowPage(page);
    }

    public override int PageCount => _pdf.PageCount;
    public override int CurrentPage() => _pdf.CurrentPage();
    public override void ShowPage(int page) => _pdf.ShowPage(page);
    public override Image? Thumbnail(int page, int width) => _pdf.PageImage(page) is { } image ? Shrink(image, width) : null;
    public override int ZoomPercent => (int)Math.Round(_pdf.Zoom * 100);
    public override void ZoomBy(int step) => _pdf.Zoom += 0.1f * step;
    public override void Fit() => _pdf.Zoom = 1f;
    public override bool WantsEscape => _pdf.Focused && _pdf.Selection != null;
}

internal sealed class ImageReaderView : ReaderView
{
    private readonly PictureBox _box;
    private readonly Image _image;
    private Control? _home;
    private Panel? _scroller;
    private double _scale; // 0 = ajustada a la ventana

    public ImageReaderView(PictureBox box, Image image)
    {
        _box = box;
        _image = image;
    }

    public override bool HasPages => false;
    public override string FitName => "Ajustar";
    public override string FitTip => "Ver la imagen completa";
    public override string PlayTip => "Leer en voz alta el texto de la imagen (o de la zona marcada)";

    public override void Lend(Panel surface)
    {
        _home = _box.Parent;
        _scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = ThumbnailStrip.Ground };
        _box.BackColor = ThumbnailStrip.Ground;
        surface.Controls.Add(_scroller);
        _scroller.BringToFront();
        _scroller.Resize += (_, _) => Place();
        _scroller.Controls.Add(_box);
        Fit();
    }

    public override void Return()
    {
        if (_home == null || _box.IsDisposed) return;
        Fit();
        _box.BackColor = Theme.Back;
        _home.Controls.Add(_box);
        _home = null;
        Refit(); // el tamaño cambió al volver
        _scroller?.Dispose();
        _scroller = null;
    }

    /// <summary>Tamaño al que se ve, en porcentaje del original.</summary>
    public override int ZoomPercent
    {
        get
        {
            if (_scale > 0) return (int)Math.Round(_scale * 100);
            double fit = Math.Min((double)_box.Width / _image.Width, (double)_box.Height / _image.Height);
            return (int)Math.Round(Math.Min(1, fit) * 100); // las imágenes chicas no se agrandan solas
        }
    }

    public override void ZoomBy(int step)
    {
        if (_scroller == null) return;
        _scale = Math.Clamp((ZoomPercent + 10 * step) / 100.0, 0.1, 4);
        Place();
    }

    public override void Fit()
    {
        _scale = 0;
        if (_scroller != null) _scroller.AutoScrollPosition = Point.Empty;
        _box.Dock = DockStyle.Fill;
        Refit();
        _box.Invalidate();
    }

    private void Refit()
        => _box.SizeMode = _image.Width <= _box.Width && _image.Height <= _box.Height ? PictureBoxSizeMode.CenterImage : PictureBoxSizeMode.Zoom;

    // con un zoom elegido, la imagen tiene su tamaño propio: centrada si entra, con barras si no
    private void Place()
    {
        if (_scroller == null || _scale <= 0) return;
        var size = new Size(Math.Max(1, (int)(_image.Width * _scale)), Math.Max(1, (int)(_image.Height * _scale)));
        _box.Dock = DockStyle.None;
        _scroller.AutoScrollPosition = Point.Empty;
        var room = _scroller.ClientSize;
        _box.Bounds = new Rectangle(Math.Max(0, (room.Width - size.Width) / 2), Math.Max(0, (room.Height - size.Height) / 2), size.Width, size.Height);
        _box.SizeMode = PictureBoxSizeMode.Zoom;
        _box.Invalidate();
    }
}
