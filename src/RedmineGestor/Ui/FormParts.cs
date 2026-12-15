using System.Drawing.Drawing2D;

namespace RedmineGestor.Ui;

/// <summary>Tarjeta de bordes redondeados con título e insignia, para agrupar campos de un formulario.</summary>
internal sealed class FormCard : Panel
{
    private readonly string _title, _badge;
    private readonly Color _color;

    /// <summary>Filas de la tarjeta: etiqueta a la izquierda y campo a la derecha.</summary>
    public TableLayoutPanel Body { get; } = new()
    {
        ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Panel,
        Location = new Point(Theme.S(14), Theme.S(33)), Margin = Padding.Empty,
    };

    public const int LabelWidth = 140, FieldWidth = 386; // sin escalar

    public FormCard(string title, string badge, Color color)
    {
        _title = title;
        _badge = badge;
        _color = color;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Back;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = new Padding(0, 0, 0, Theme.S(8));
        Padding = new Padding(0, 0, Theme.S(14), Theme.S(5));
        Body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.S(LabelWidth)));
        Body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.S(FieldWidth)));
        MinimumSize = new Size(Theme.S(LabelWidth + FieldWidth + 28), 0);
        Controls.Add(Body);
    }

    /// <summary>Una fila con su nombre a la izquierda.</summary>
    public void Row(string name, Control field)
    {
        int row = Body.RowCount++;
        Body.Controls.Add(new Label
        {
            Text = name, AutoSize = true, ForeColor = Theme.TextDim, Font = Theme.UiFont, Margin = new Padding(0, Theme.S(6), 0, 0),
        }, 0, row);
        Body.Controls.Add(field, 1, row);
    }

    /// <summary>Una fila bajo la columna de los campos.</summary>
    public void Under(Control control) => Body.Controls.Add(control, 1, Body.RowCount++);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Theme.FillRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10, Theme.Panel, Theme.Border);
        using (var mark = new SolidBrush(_color)) g.FillRectangle(mark, Theme.S(14), Theme.S(11), Theme.S(4), Theme.S(15));
        TextRenderer.DrawText(g, _title, Theme.Bold, new Point(Theme.S(24), Theme.S(10)), Theme.TextMain, TextFormatFlags.NoPrefix);
        Theme.DrawBadge(g, _badge, Theme.Caption, _color, Width - Theme.S(14), Theme.S(10), alignRight: true);
    }
}

/// <summary>
/// Campo de texto con borde redondeado (de color cuando tiene el foco) y, para las claves, una ✕ que lo limpia. Los
/// puntos de "ya está cargada" son solo un texto de ayuda: no hay ninguna clave en el campo para copiar.
/// </summary>
internal sealed class FieldBox : Panel
{
    private readonly Button _clear = new()
    {
        FlatStyle = FlatStyle.Flat, BackColor = Theme.Panel, Cursor = Cursors.Hand, TabStop = false, Visible = false,
        AccessibleName = "Limpiar",
    };
    private readonly bool _secret;
    private readonly bool _multiline;

    public TextBox Input { get; } = new() { BorderStyle = BorderStyle.None, BackColor = Theme.Panel, ForeColor = Theme.TextMain, Font = Theme.UiFont };

    /// <summary>Clic en la ✕.</summary>
    public event EventHandler? Cleared;

    public FieldBox(bool secret = false, bool multiline = false)
    {
        _secret = secret;
        _multiline = multiline;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Panel;
        Size = new Size(Theme.S(FormCard.FieldWidth), Theme.S(27));
        Margin = new Padding(0, Theme.S(2), 0, Theme.S(2));
        Cursor = Cursors.IBeam;
        Input.UseSystemPasswordChar = secret;
        if (multiline)
        {
            Input.Multiline = true;
            Input.AcceptsReturn = true;
            Input.ScrollBars = ScrollBars.Vertical;
            Cursor = Cursors.IBeam;
        }
        _clear.FlatAppearance.BorderSize = 0;
        _clear.Size = new Size(Theme.S(24), Theme.S(21));
        _clear.Click += (_, _) => Cleared?.Invoke(this, EventArgs.Empty);
        // la cruz se dibuja: como letra, el suavizado de Windows le deja bordes de color
        _clear.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float half = Theme.S(4), x = _clear.Width / 2f, y = _clear.Height / 2f;
            using var pen = new Pen(Theme.TextDim, 1.6f);
            e.Graphics.DrawLine(pen, x - half, y - half, x + half, y + half);
            e.Graphics.DrawLine(pen, x - half, y + half, x + half, y - half);
        };
        Controls.Add(Input);
        Controls.Add(_clear);
        Input.GotFocus += (_, _) => Invalidate();
        Input.LostFocus += (_, _) => Invalidate();
        Click += (_, _) => Input.Focus();
        Place();
    }

    /// <summary>Muestra u oculta la ✕ (solo en claves).</summary>
    public bool CanClear
    {
        set => _clear.Visible = _secret && value;
    }

    private void Place()
    {
        if (_multiline)
        {
            Input.Location = new Point(Theme.S(10), Theme.S(6));
            Input.Size = new Size(Math.Max(1, Width - Theme.S(20)), Math.Max(1, Height - Theme.S(12)));
            return;
        }
        int right = _secret ? Theme.S(32) : Theme.S(10);
        Input.Width = Math.Max(1, Width - Theme.S(10) - right);
        Input.Location = new Point(Theme.S(10), Math.Max(1, (Height - Input.PreferredHeight) / 2));
        _clear.Location = new Point(Width - _clear.Width - Theme.S(4), (Height - _clear.Height) / 2);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Place();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool focus = Input.Focused;
        Theme.FillRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 7, Theme.Panel, focus ? Theme.Accent : Theme.Border, focus ? 1.6f : 1f);
    }
}
