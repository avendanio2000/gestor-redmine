namespace RedmineGestor.Ui;

/// <summary>
/// Barrita de carga (barra de estado, ventanas de horas y esperas de la vista previa), en los colores del tema: con
/// avance cuando se conoce el total y con un segmento en movimiento cuando no. (La nativa se ve blanca en modo oscuro.)
/// </summary>
public sealed class LoadBar : Control
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private float _phase;
    private float _ratio = -1;   // negativo = sin total conocido

    /// <summary>Color de lo que la rodea (la barra de estado, salvo que se diga otro).</summary>
    public Color Surface { get; init; } = Theme.Panel;

    /// <summary>
    /// Grosor fijo, en píxeles a 96 DPI y según la pantalla donde esté (0 = todo el alto del control). Así no engorda
    /// si Windows o el cambio de monitor le agrandan el control.
    /// </summary>
    public int Thickness { get; init; }

    public LoadBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Size = new Size(170, 12);
        _timer.Tick += (_, _) =>
        {
            _phase = (_phase + 0.018f) % 1f;
            if (_ratio < 0) Invalidate();
        };
    }

    public void SetIndeterminate()
    {
        _ratio = -1;
        Invalidate();
    }

    public void SetProgress(int done, int total)
    {
        _ratio = total > 0 ? Math.Clamp((float)done / total, 0, 1) : -1;
        Invalidate();
    }

    /// <summary>Dónde va la barrita cuando acompaña a un mensaje centrado en esa área: justo debajo.</summary>
    public static Rectangle Under(Rectangle area, string message, int dpi)
    {
        int Px(int logical) => logical * dpi / 96; // la pantalla donde se ve, que puede no ser la del arranque
        int width = Math.Min(Px(170), area.Width), height = Px(WaitThickness);
        int text = TextRenderer.MeasureText(message, Theme.UiFont, new Size(Math.Max(1, area.Width - 32), int.MaxValue), TextFormatFlags.WordBreak).Height;
        text = (int)(text * dpi / (96 * Theme.Scale));
        return new Rectangle(area.X + (area.Width - width) / 2, area.Y + (area.Height + text) / 2 + Px(10), width, height);
    }

    /// <summary>Grosor de las barritas de espera de la vista previa.</summary>
    public const int WaitThickness = 10;

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        _timer.Enabled = Visible;
    }

    // la que nace a la vista (junto a un mensaje de espera) también tiene que empezar a moverse
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _timer.Enabled = Visible;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Surface);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int height = Thickness > 0 ? Math.Min(Height, Thickness * DeviceDpi / 96) : Height;
        var track = new RectangleF(0.5f, 0.5f, Width - 1.5f, height - 1.5f);
        Theme.FillRound(g, track, 4, Theme.Control, Theme.Border);
        float x, w;
        if (_ratio >= 0) { x = track.X; w = track.Width * _ratio; }
        else
        {
            float segment = track.Width * 0.3f;
            float start = track.X - segment + (track.Width + segment) * _phase;
            x = Math.Max(track.X, start);
            w = Math.Min(track.Right, start + segment) - x;
        }
        if (w > 1) Theme.FillRound(g, new RectangleF(x, track.Y, w, track.Height), 4, Theme.Accent);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
