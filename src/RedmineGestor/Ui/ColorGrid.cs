using System.Drawing.Drawing2D;
using System.Globalization;

namespace RedmineGestor.Ui;

/// <summary>Colores del encabezado: lectura desde la configuración y color de texto que mejor contrasta.</summary>
public static class HeaderColors
{
    public static Color? Parse(string? text)
        => text is { Length: 7 } && text[0] == '#' && int.TryParse(text.AsSpan(1), NumberStyles.HexNumber, null, out var rgb)
            ? Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255) : null;

    public static string ToText(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>
    /// Blanco o negro, según el brillo percibido del fondo. La razón de contraste WCAG elegía negro en azules,
    /// rojos y verdes medios, donde en pantalla se lee mejor el blanco.
    /// </summary>
    public static Color TextOn(Color background)
        => (299 * background.R + 587 * background.G + 114 * background.B) / 1000 > 150 ? Color.Black : Color.White;
}

/// <summary>Cuadrícula de colores básicos al estilo de Paint, en un desplegable junto al mouse.</summary>
internal sealed class ColorGrid : Control
{
    private const int Columns = 12, Rows = 4;

    private static readonly string[] Basic =
    {
        "#F08784", "#EA3323", "#774342", "#8E403A", "#3A0603", "#9FFCFD", "#73FBFD", "#3282F6", "#0023F5", "#00129A", "#16417C", "#000C7B",
        "#FFFE91", "#FFFD55", "#F09B59", "#F08650", "#774315", "#807D26", "#7E84F7", "#732BF5", "#357EB7", "#000049", "#58135E", "#39063A",
        "#A1FB8E", "#A1F94E", "#75F94C", "#75FA61", "#75FA8D", "#818049", "#EF88BE", "#EF8CF7", "#EE3FF6", "#EA3680", "#8182BB", "#75163F",
        "#377D22", "#377D47", "#367E7F", "#4E7E7F", "#183E0C", "#173F3F", "#741B7C", "#3A0A7B", "#000000", "#808080", "#C0C0C0", "#FFFFFF",
    };

    private readonly Color? _current;
    private int _hover = -1;

    private event Action<Color>? Picked;

    private static int Cell => Theme.S(28);
    private static int Top0 => Theme.S(30);

    private ColorGrid(Color? current)
    {
        _current = current;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Size = new Size(Columns * Cell + Theme.S(16), Top0 + Rows * Cell + Theme.S(8));
        BackColor = Theme.Panel;
    }

    /// <summary>
    /// Muestra el selector; <paramref name="chosen"/> recibe el color, o null para volver al predeterminado.
    /// La casilla de los nodos finales avisa al marcarla, sin cerrar el selector.
    /// </summary>
    public static void Show(Control owner, Color? current, bool toLeaves, Action<Color?> chosen, Action<bool> toLeavesChanged)
    {
        var grid = new ColorGrid(current);
        var leaves = new CheckBox
        {
            Text = "Aplicar también a los nodos finales del árbol", Checked = toLeaves, AutoSize = false,
            Size = new Size(grid.Width, Theme.S(30)), Padding = new Padding(Theme.S(8), 0, 0, 0), Margin = Padding.Empty,
            Font = Theme.UiFont, ForeColor = Theme.Text, BackColor = Theme.Panel,
        };
        var restore = DarkControls.Button("Sin color (predeterminado)");
        restore.AutoSize = false;
        restore.Size = new Size(grid.Width, Theme.S(30));
        restore.Margin = Padding.Empty;

        var drop = new ToolStripDropDown { Renderer = Theme.Renderer, BackColor = Theme.Panel, Padding = new Padding(2) };
        drop.Items.Add(new ToolStripControlHost(grid) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = grid.Size });
        drop.Items.Add(new ToolStripControlHost(leaves) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = leaves.Size });
        drop.Items.Add(new ToolStripControlHost(restore) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = restore.Size });

        grid.Picked += color => { drop.Close(); chosen(color); };
        restore.Click += (_, _) => { drop.Close(); chosen(null); };
        leaves.CheckedChanged += (_, _) => toLeavesChanged(leaves.Checked);
        drop.Closed += (_, _) => owner.BeginInvoke(drop.Dispose);
        drop.Show(Cursor.Position);
    }

    private Rectangle CellRect(int i) => new(Theme.S(8) + i % Columns * Cell, Top0 + i / Columns * Cell, Cell, Cell);

    private int HitTest(Point p)
    {
        for (int i = 0; i < Basic.Length; i++)
            if (CellRect(i).Contains(p)) return i;
        return -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Panel);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        TextRenderer.DrawText(g, "Colores básicos", Theme.UiFont, new Point(Theme.S(8), Theme.S(6)), Theme.Text);
        for (int i = 0; i < Basic.Length; i++)
        {
            var color = HeaderColors.Parse(Basic[i])!.Value;
            var dot = Rectangle.Inflate(CellRect(i), -Theme.S(4), -Theme.S(4));
            using (var b = new SolidBrush(color)) g.FillEllipse(b, dot);
            using (var p = new Pen(Theme.Line)) g.DrawEllipse(p, dot);
            if (i == _hover || (_current is { } c && c.ToArgb() == color.ToArgb()))
                using (var p = new Pen(Theme.Highlight, 2f)) g.DrawEllipse(p, Rectangle.Inflate(dot, 3, 3));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = HitTest(e.Location);
        Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
        if (h == _hover) return;
        _hover = h;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int i = HitTest(e.Location);
        if (i >= 0) Picked?.Invoke(HeaderColors.Parse(Basic[i])!.Value);
    }
}
