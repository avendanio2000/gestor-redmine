using System.Diagnostics;

namespace RedmineGestor.Ui;

/// <summary>Fábrica de controles estándar con el tema oscuro.</summary>
public static class DarkControls
{
    public static DataGridView Grid()
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = Theme.Back,
            BorderStyle = BorderStyle.None,
            GridColor = Theme.Border,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
            EnableHeadersVisualStyles = false,
            RowHeadersVisible = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            ReadOnly = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            AutoGenerateColumns = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            ColumnHeadersHeight = Theme.S(30),
            Font = Theme.UiFont,
        };
        g.RowTemplate.Height = Theme.S(26);
        g.DefaultCellStyle.BackColor = Theme.Back;
        g.DefaultCellStyle.ForeColor = Theme.Text;
        g.DefaultCellStyle.SelectionBackColor = Theme.Selected;
        g.DefaultCellStyle.SelectionForeColor = Theme.TextMain;
        g.DefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
        g.AlternatingRowsDefaultCellStyle.BackColor = Theme.AltRow;
        g.ColumnHeadersDefaultCellStyle.BackColor = Theme.Panel;
        g.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextDim;
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Panel;
        g.ColumnHeadersDefaultCellStyle.Font = Theme.Caption;
        g.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
        typeof(DataGridView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(g, true);
        return g;
    }

    public static DataGridViewTextBoxColumn Col(string header, string property, int width = 100, bool fill = false, DataGridViewContentAlignment align = DataGridViewContentAlignment.MiddleLeft)
    {
        var c = new DataGridViewTextBoxColumn
        {
            HeaderText = header,
            DataPropertyName = property,
            Name = property,
            Width = Theme.S(width),
            SortMode = DataGridViewColumnSortMode.Automatic,
        };
        if (fill) { c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; c.MinimumWidth = Theme.S(120); }
        c.DefaultCellStyle.Alignment = align;
        return c;
    }

    /// <summary>Botón plano; el principal, azul.</summary>
    public static Button Button(string text, bool primary = false)
    {
        var b = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Theme.Accent : Theme.Control,
            ForeColor = primary ? Color.White : Theme.Text,
            Font = Theme.Small,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(6, 1, 6, 1),
            Margin = new Padding(0, 0, 6, 0),
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false,
        };
        b.FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.Border;
        b.FlatAppearance.MouseOverBackColor = primary ? Theme.AccentHover : Theme.Hover;
        b.FlatAppearance.MouseDownBackColor = Theme.Pressed;
        return b;
    }

    public static Label Label(string text, Font? font = null, Color? color = null)
        => new() { Text = text, AutoSize = true, Font = font ?? Theme.Small, ForeColor = color ?? Theme.Text, BackColor = Color.Transparent };

    public static ComboBox Combo(int width)
    {
        var c = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Control,
            ForeColor = Theme.Text,
            Font = Theme.Small,
            Width = Theme.S(width),
            Margin = new Padding(0, 0, 8, 0),
        };
        return c;
    }

    /// <summary>Abre una URL o un archivo con el programa predeterminado de Windows.</summary>
    public static void Shell(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"No se pudo abrir:\n{target}\n\n{ex.Message}", "Gestor Redmine", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.#} MB",
    };
}

/// <summary>Encabezado de sección: título en mayúsculas chicas, contador y zona de botones a la derecha.</summary>
public sealed class SectionHeader : Panel
{
    public FlowLayoutPanel Buttons { get; } = new()
    {
        Dock = DockStyle.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
        BackColor = Color.Transparent, Padding = new Padding(0, 4, 4, 0),
    };

    public string Title { get; set; }

    public SectionHeader(string title)
    {
        Title = title;
        Dock = DockStyle.Top;
        Height = 32;
        BackColor = Theme.Panel;
        DoubleBuffered = true;
        Controls.Add(Buttons);
        Buttons.ControlAdded += (_, _) => PerformLayout();
    }

    /// <summary>
    /// El alto sale de lo que haya en la zona de botones: según la escala de la pantalla, los 32 píxeles no
    /// alcanzan y se les comía el borde de abajo. Donde ya entraban, queda igual.
    /// </summary>
    protected override void OnLayout(LayoutEventArgs e)
    {
        int content = 0;
        foreach (Control c in Buttons.Controls) // también los ocultos, para que el alto no cambie al aparecer
            content = Math.Max(content, (c.AutoSize ? c.PreferredSize.Height : c.Height) + c.Margin.Vertical);
        int height = Math.Max(32, Buttons.Padding.Top + content + 5);
        if (Height != height) Height = height;
        base.OnLayout(e);
    }

    public void SetTitle(string t)
    {
        Title = t;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        TextRenderer.DrawText(e.Graphics, Title.ToUpperInvariant(), Theme.Caption, new Rectangle(10, 0, Width - Buttons.Width - 12, Height), Theme.TextDim,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        using var p = new Pen(Theme.Border);
        e.Graphics.DrawLine(p, 0, Height - 1, Width, Height - 1);
    }
}
