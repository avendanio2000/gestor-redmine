using System.Data;
using RedmineGestor.Services;
using Style = RedmineGestor.Services.XlsxSheet.Style;
using Align = RedmineGestor.Services.XlsxSheet.Align;

namespace RedmineGestor.Ui;

/// <summary>
/// Exportación a Excel de las ventanas de horas: el encabezado y la grilla tal como se ven (mismas columnas, mismo
/// orden), siempre con los colores del modo claro.
/// </summary>
public abstract partial class HoursDialog
{
    private static readonly Color PaperText = Color.FromArgb(30, 34, 44), PaperDim = Color.FromArgb(96, 102, 115),
        PaperHead = Color.FromArgb(232, 234, 240), PaperLine = Color.FromArgb(208, 212, 221), PaperAlt = Color.FromArgb(248, 249, 252),
        PaperBlue = Color.FromArgb(41, 98, 255), PaperLink = Color.FromArgb(23, 105, 196), PaperAmber = Color.FromArgb(180, 104, 0),
        PaperViolet = Color.FromArgb(96, 82, 196), PaperRed = Color.FromArgb(196, 40, 40);

    protected abstract string RedmineUrl { get; }

    /// <summary>Nombre propuesto para el archivo, sin extensión.</summary>
    protected abstract string ExportName { get; }

    /// <summary>Aclaración sobre lo que abarca la planilla, junto al título.</summary>
    protected virtual string ExportScope => "";

    /// <summary>Aviso de que los datos están incompletos.</summary>
    protected virtual string ExportWarning => "";

    /// <summary>
    /// Para las columnas que se ensanchan hasta que su texto entre en un renglón (así las filas quedan parejas y no
    /// se desacomodan los altos al reordenar en Excel), el ancho máximo en caracteres; 0 = no se ensancha así.
    /// </summary>
    protected virtual int ExportOneLine(string column) => 0;

    private void Export()
    {
        var name = string.Join(" ", ExportName.Split(Path.GetInvalidFileNameChars().Concat(new[] { '[', ']' }).ToArray(), StringSplitOptions.RemoveEmptyEntries));
        using var dialog = new SaveFileDialog
        {
            Title = "Exportar a Excel", Filter = "Libro de Excel (*.xlsx)|*.xlsx", DefaultExt = "xlsx",
            FileName = (name.Length > 120 ? name[..120] : name).Trim() + ".xlsx",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            BuildSheet().Save(dialog.FileName, "Horas");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status.ForeColor = Theme.Down;
            Status.Text = "No se pudo guardar: si el archivo está abierto en Excel, cerralo y volvé a intentar.";
            return;
        }
        Status.ForeColor = Theme.TextDim;
        Status.Text = "Exportado a " + dialog.FileName;
        DarkControls.Shell(dialog.FileName);
    }

    private XlsxSheet BuildSheet()
    {
        var sheet = new XlsxSheet();
        var summary = Summarize();
        var columns = Grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).OrderBy(c => c.DisplayIndex).ToList();
        var rows = Grid.Rows.Cast<DataGridViewRow>().Select(r => (DataRowView)r.DataBoundItem!).ToList();
        var widths = columns.Select(c => ExportWidth(c, rows)).ToList();
        int last = columns.Count;
        for (int i = 0; i < last; i++) sheet.Width(i + 1, widths[i]);

        // título, con el color elegido para el encabezado
        Color? custom = HeaderColors.Parse(Cfg.HeaderColor);
        var card = custom ?? Tint(summary.Accent, 28);
        var ink = custom is { } chosen ? HeaderColors.TextOn(chosen) : PaperText;
        var about = summary.Badges.Select(b => b.Text).Append(summary.About).Append(ExportScope).Append($"exportado el {DateTime.Now:dd/MM/yyyy HH:mm}");
        int row = 1;
        sheet.Merge(row, 1, last, string.Join("  ·  ", about.Where(t => t.Length > 0)), new Style(Fill: card, Ink: ink, Size: 9));
        sheet.Height(row++, 20);
        sheet.Merge(row, 1, last, summary.Title, new Style(Fill: card, Ink: ink, Bold: true, Size: 15));
        sheet.Height(row++, 28);
        sheet.Height(row++, 8);

        // indicadores, repartidos a lo ancho de la tabla
        var places = Split(widths, summary.Tiles.Length);
        for (int i = 0; i < places.Count; i++)
        {
            var tile = summary.Tiles[i];
            var (from, to) = places[i];
            var box = Tint(tile.Color, 130);
            sheet.Merge(row, from, to, tile.Caption, new Style(Fill: Tint(tile.Color, 16), Ink: PaperDim, Bold: true, Size: 8, Box: box));
            // una cantidad sola va como número, para que Excel no la marque como "número guardado como texto"
            object shown = tile.Sub.Length > 0 ? $"{tile.Value}   ({tile.Sub})" : int.TryParse(tile.Value, out var amount) ? amount : tile.Value;
            sheet.Merge(row + 1, from, to, shown, new Style(Fill: Tint(tile.Color, 16), Ink: Deep(tile.Color), Bold: true, Size: 13, Box: box, Align: Align.Left));
        }
        sheet.Height(row++, 17);
        sheet.Height(row++, 25);

        if (summary.People.Count > 0)
        {
            var people = string.Join("      ", summary.People.Select(p => $"{p.Name} · {Hours(p.Total)}"));
            sheet.Merge(row, 1, last, people, new Style(Ink: PaperText, Size: 9, Wrap: true));
            sheet.Height(row++, Math.Max(22, Lines(people, widths.Sum()) * 14 + 8));
        }
        if (ExportWarning.Length > 0)
        {
            sheet.Merge(row, 1, last, ExportWarning, new Style(Ink: PaperRed, Bold: true, Wrap: true));
            sheet.Height(row++, 20);
        }
        sheet.Height(row++, 8);

        // la tabla
        int header = row;
        for (int i = 0; i < last; i++)
            sheet.Set(header, i + 1, columns[i].HeaderText, new Style(Fill: PaperHead, Ink: PaperDim, Bold: true, Size: 8.5, Under: Color.FromArgb(172, 177, 188)));
        sheet.Height(header, 22);
        for (int n = 0; n < rows.Count; n++)
        {
            int at = header + 1 + n, lines = 1;
            var plain = new Style(Fill: n % 2 == 1 ? PaperAlt : Color.White, Ink: PaperText, Under: PaperLine);
            for (int i = 0; i < last; i++)
            {
                var (value, style, link) = ExportCell(columns[i].Name, rows[n], plain);
                if (style.Wrap && value is string text)
                    // las ensanchadas solo bajan de renglón si pasaron su tope
                    lines = Math.Max(lines, ExportOneLine(columns[i].Name) > 0
                        ? (int)Math.Ceiling(SheetPixels(text) * 1.06 / (widths[i] * 7 - 4))
                        : Lines(text, widths[i]));
                sheet.Set(at, i + 1, value, style, link);
            }
            sheet.Height(at, Math.Max(20, lines * 14 + 6));
        }

        int end = header + rows.Count;
        int hours = columns.FindIndex(c => c.Name == "Horas") + 1;
        int sums = columns.FindIndex(c => c.Name == "Acumuladas") + 1;
        if (sums > 0) sheet.DataBar(header + 1, end, sums, Math.Max(BarScale.Total, BarScale.Limit ?? 0), Color.FromArgb(120, 160, 255));
        if (hours > 0 && rows.Count > 0)
        {
            var foot = new Style(Fill: PaperHead, Ink: PaperText, Bold: true, Under: PaperLine);
            for (int i = 1; i <= last; i++) sheet.Set(end + 1, i, i == 1 ? "TOTAL" : null, foot);
            // SUBTOTAL: si se filtra la tabla, suma solo lo que queda a la vista
            sheet.Formula(end + 1, hours, $"SUBTOTAL(9,{XlsxSheet.Name(header + 1, hours)}:{XlsxSheet.Name(end, hours)})",
                rows.Sum(v => v["Horas"] is double h ? h : 0), foot with { Align = Align.Center });
            sheet.Height(end + 1, 22);
        }
        sheet.Freeze(header, columns.FindIndex(c => c.Name == FrozenThrough) + 1);
        sheet.Filter(header, end, last);
        return sheet;
    }

    /// <summary>Valor, aspecto y enlace de una celda de la tabla.</summary>
    protected virtual (object? Value, Style Style, string? Link) ExportCell(string column, DataRowView view, Style plain)
    {
        var value = view[column] is DBNull ? null : view[column];
        switch (column)
        {
            case "Fecha":
                return (value, plain with { Format = "dd/mm/yyyy", Bold = true, Align = Align.Left }, null);
            case "Hora":
                return (value, plain with { Format = "hh:mm", Align = Align.Left }, null);
            case "CargadoEl":
                bool otherDay = value is DateTime loaded && view["Fecha"] is DateTime spent && loaded != spent;
                return (value, plain with { Format = "dd/mm/yyyy", Align = Align.Left, Ink = otherDay ? PaperAmber : PaperDim }, null);
            case "Dia":
                return (value, view["DiaNum"] is int day && day >= 5 ? plain with { Ink = PaperViolet } : plain, null);
            case "Ticket" when value is int id:
                return ($"#{id}", plain with { Ink = PaperLink, Bold = true }, $"{RedmineUrl}/issues/{id}");
            case "Horas" when value is double:
                return (value, plain with { Fill = Tint(PaperBlue, 34), Bold = true, Align = Align.Center }, null);
            case "Estado" or "EstadoActual" when value is string { Length: > 0 } status:
                return (value, Badge(plain, Theme.StatusColor(status)), null);
            case "Asunto" or "Descripcion" or "Imputaron" or "Actividades":
                return (value, plain with { Wrap = true }, null);
            default:
                return (value, plain, null);
        }
    }

    /// <summary>Celda con los colores de una insignia.</summary>
    protected static Style Badge(Style plain, Color color) => plain with { Fill = Tint(color, 38), Ink = Deep(color), Align = Align.Center };

    private static Color Tint(Color c, int alpha) => Theme.Mix(c, alpha, Color.White);

    private static Color Deep(Color c) => Theme.Mix(Color.Black, 45, c);

    /// <summary>Ancho de columna en caracteres: según lo más largo que contiene, entre un mínimo y un máximo.</summary>
    private double ExportWidth(DataGridViewColumn column, List<DataRowView> rows)
    {
        if (ExportOneLine(column.Name) is > 0 and var widest)
        {
            double pixels = rows.Select(v => SheetPixels(v[column.Name].ToString() ?? "")).DefaultIfEmpty().Max();
            // un carácter de ancho de columna son unos 7 píxeles a 96 DPI; se deja un margen
            return Math.Clamp(Math.Ceiling(pixels * 1.06 / 7) + 3, column.HeaderText.Length + 5, widest);
        }
        var (min, max) = column.Name switch
        {
            "Fecha" => (12, 12),
            "Hora" => (8, 8),
            "CargadoEl" => (14, 14),
            "Dia" => (11, 11),
            "Ticket" => (10, 10),
            "Horas" => (10, 10),
            "Acumuladas" => (15, 15),
            "Asunto" => (30, 60),
            "Descripcion" => (40, 70),
            "Imputaron" => (24, 90),
            "Actividades" => (18, 50),
            _ => (14, 34),
        };
        int longest = rows.Select(v => v[column.Name].ToString()?.Length ?? 0).Append(column.HeaderText.Length + 2).Max();
        return Math.Clamp(longest + 3, min, max);
    }

    /// <summary>
    /// Ancho en píxeles (a 96 DPI) del texto con la letra de la planilla: contar letras queda corto con las mayúsculas.
    /// </summary>
    private static double SheetPixels(string text)
    {
        using var font = new Font("Segoe UI", 10F);
        return TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width / (double)Theme.Scale;
    }

    /// <summary>Renglones que va a ocupar un texto en ese ancho (estimado: Excel no ajusta el alto solo).</summary>
    private static int Lines(string text, double width)
        => Math.Min(12, text.Split('\n').Sum(part => Math.Max(1, (int)Math.Ceiling(part.Length / Math.Max(1, width * 1.05)))));

    /// <summary>Reparte las columnas en grupos seguidos de ancho parecido (numeradas desde 1).</summary>
    private static List<(int First, int Last)> Split(IReadOnlyList<double> widths, int parts)
    {
        parts = Math.Min(parts, widths.Count);
        var groups = new List<(int, int)>();
        double total = widths.Sum(), used = 0;
        int first = 0;
        for (int p = 0; p < parts; p++)
        {
            // cada grupo lleva al menos una columna y deja una para cada uno de los que faltan
            int end = first, limit = widths.Count - (parts - p - 1);
            double target = total * (p + 1) / parts;
            used += widths[end++];
            while (end < limit && (p == parts - 1 || used + widths[end] / 2 <= target)) used += widths[end++];
            groups.Add((first + 1, end));
            first = end;
        }
        return groups;
    }
}
