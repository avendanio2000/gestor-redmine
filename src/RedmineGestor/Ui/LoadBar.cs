namespace RedmineGestor.Ui;

/// <summary>
/// Barrita de carga (barra de estado y ventanas de horas), en los colores del tema: con avance cuando se conoce el total y con un
/// segmento en movimiento cuando no. (La nativa se ve blanca en modo oscuro.)
/// </summary>
public sealed class LoadBar : Control
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private float _phase;
    private float _ratio = -1;   // negativo = sin total conocido

    /// <summary>Color de lo que la rodea (la barra de estado, salvo que se diga otro).</summary>
    public Color Surface { get; init; } = Theme.Panel;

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

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        _timer.Enabled = Visible;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Surface);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var track = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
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
