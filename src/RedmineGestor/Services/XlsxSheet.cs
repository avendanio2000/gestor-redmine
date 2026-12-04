using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Xml;

namespace RedmineGestor.Services;

/// <summary>
/// Planilla .xlsx de una sola hoja, armada a mano (un .xlsx es un ZIP con XML): no necesita Excel ni paquetes.
/// Filas y columnas se cuentan desde 1.
/// </summary>
public sealed class XlsxSheet
{
    public enum Align { Auto, Left, Center, Right }

    /// <summary>Aspecto de una celda. <paramref name="Under"/> dibuja una línea abajo; <paramref name="Box"/>, el contorno.</summary>
    public sealed record Style(Color? Fill = null, Color? Ink = null, bool Bold = false, double Size = 10, string? Format = null,
        Align Align = Align.Auto, bool Wrap = false, bool Underline = false, Color? Under = null, Color? Box = null);

    private sealed record Cell(object? Value, Style Style, string? Formula = null);

    // Excel no admite más que esto en una celda
    private const int MaxText = 32767;

    private readonly SortedDictionary<int, SortedDictionary<int, Cell>> _rows = new();
    private readonly Dictionary<int, double> _widths = new(), _heights = new();
    private readonly List<string> _merges = new();
    private readonly List<(string Ref, string Url)> _links = new();
    private readonly List<(string Range, double Max, Color Color)> _bars = new();
    private int _frozen, _frozenColumns;
    private (int Header, int Last, int Columns)? _filter;

    public void Set(int row, int column, object? value, Style style, string? link = null)
    {
        Put(row, column, new Cell(value, style));
        if (link != null) _links.Add((Name(row, column), link));
    }

    /// <summary>Celda calculada; <paramref name="value"/> es lo que se ve hasta que Excel recalcula.</summary>
    public void Formula(int row, int column, string formula, double value, Style style) => Put(row, column, new Cell(value, style, formula));

    /// <summary>Une las celdas de la fila entre las dos columnas; todas llevan el estilo para que se pinte el fondo.</summary>
    public void Merge(int row, int first, int last, object? value, Style style)
    {
        for (int c = first; c <= last; c++) Put(row, c, new Cell(c == first ? value : null, style));
        if (last > first) _merges.Add($"{Name(row, first)}:{Name(row, last)}");
    }

    public void Width(int column, double characters) => _widths[column] = characters;

    public void Height(int row, double points)
    {
        _heights[row] = Math.Min(points, 409);
        if (!_rows.ContainsKey(row)) _rows[row] = new(); // también las filas vacías, de separación
    }

    /// <summary>Deja fijas al desplazarse las filas hasta esa inclusive y, si se pide, las primeras columnas.</summary>
    public void Freeze(int rows, int columns = 0) => (_frozen, _frozenColumns) = (rows, columns);

    /// <summary>Filtro y orden en los títulos de la tabla.</summary>
    public void Filter(int headerRow, int lastRow, int columns) => _filter = (headerRow, lastRow, columns);

    /// <summary>Barra proporcional dentro de las celdas de una columna.</summary>
    public void DataBar(int firstRow, int lastRow, int column, double max, Color color)
    {
        if (lastRow >= firstRow && max > 0) _bars.Add(($"{Name(firstRow, column)}:{Name(lastRow, column)}", max, color));
    }

    public static string ColumnName(int column)
    {
        var name = "";
        for (; column > 0; column = (column - 1) / 26) name = (char)('A' + (column - 1) % 26) + name;
        return name;
    }

    public static string Name(int row, int column) => ColumnName(column) + row;

    private void Put(int row, int column, Cell cell)
    {
        if (!_rows.TryGetValue(row, out var cells)) _rows[row] = cells = new();
        cells[column] = cell;
    }

    // ── archivo ────────────────────────────────────────────────────────────

    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n";

    /// <summary>Escribe el archivo; si ya existe lo reemplaza (falla si está abierto en otro programa).</summary>
    public void Save(string path, string sheetName)
    {
        sheetName = new string(sheetName.Where(c => "[]:*?/\\'".IndexOf(c) < 0).Take(31).ToArray());
        var styles = new StyleBook();
        var sheet = SheetXml(styles); // primero la hoja, que va registrando los estilos que usa

        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "[Content_Types].xml",
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>"
                + "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
                + "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>"
                + "</Types>");
            Add(zip, "_rels/.rels",
                $"<Relationships xmlns=\"{PackageRel}\"><Relationship Id=\"rId1\" Type=\"{Rel}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            var names = _filter is { } f
                ? $"<definedNames><definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"0\" hidden=\"1\">'{Escape(sheetName)}'!$A${f.Header}:${ColumnName(f.Columns)}${f.Last}</definedName></definedNames>"
                : "";
            Add(zip, "xl/workbook.xml",
                $"<workbook xmlns=\"{Main}\" xmlns:r=\"{Rel}\"><sheets><sheet name=\"{Escape(sheetName)}\" sheetId=\"1\" r:id=\"rId1\"/></sheets>{names}</workbook>");
            Add(zip, "xl/_rels/workbook.xml.rels",
                $"<Relationships xmlns=\"{PackageRel}\"><Relationship Id=\"rId1\" Type=\"{Rel}/worksheet\" Target=\"worksheets/sheet1.xml\"/>"
                + $"<Relationship Id=\"rId2\" Type=\"{Rel}/styles\" Target=\"styles.xml\"/></Relationships>");
            Add(zip, "xl/worksheets/sheet1.xml", sheet);
            if (_links.Count > 0)
                Add(zip, "xl/worksheets/_rels/sheet1.xml.rels",
                    $"<Relationships xmlns=\"{PackageRel}\">"
                    + string.Concat(_links.Select((l, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"{Rel}/hyperlink\" Target=\"{Escape(l.Url)}\" TargetMode=\"External\"/>"))
                    + "</Relationships>");
            Add(zip, "xl/styles.xml", styles.Xml());
        }
        File.WriteAllBytes(path, memory.ToArray());
    }

    private static void Add(ZipArchive zip, string name, string xml)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(Declaration);
        writer.Write(xml);
    }

    // el orden de los elementos de la hoja es el del esquema: Excel rechaza el archivo si se altera
    private string SheetXml(StyleBook styles)
    {
        var x = new StringBuilder();
        x.Append($"<worksheet xmlns=\"{Main}\" xmlns:r=\"{Rel}\"><sheetPr><pageSetUpPr fitToPage=\"1\"/></sheetPr>");
        x.Append("<sheetViews><sheetView workbookViewId=\"0\" showGridLines=\"0\">");
        if (_frozen > 0 && _frozenColumns > 0)
        {
            // con filas y columnas fijas la hoja queda en cuatro zonas; se escribe en la de abajo a la derecha
            string first = Name(_frozen + 1, _frozenColumns + 1), right = Name(1, _frozenColumns + 1), below = Name(_frozen + 1, 1);
            x.Append($"<pane xSplit=\"{_frozenColumns}\" ySplit=\"{_frozen}\" topLeftCell=\"{first}\" activePane=\"bottomRight\" state=\"frozen\"/>")
             .Append($"<selection pane=\"topRight\" activeCell=\"{right}\" sqref=\"{right}\"/>")
             .Append($"<selection pane=\"bottomLeft\" activeCell=\"{below}\" sqref=\"{below}\"/>")
             .Append($"<selection pane=\"bottomRight\" activeCell=\"{first}\" sqref=\"{first}\"/>");
        }
        else if (_frozen > 0)
            x.Append($"<pane ySplit=\"{_frozen}\" topLeftCell=\"A{_frozen + 1}\" activePane=\"bottomLeft\" state=\"frozen\"/>")
             .Append($"<selection pane=\"bottomLeft\" activeCell=\"A{_frozen + 1}\" sqref=\"A{_frozen + 1}\"/>");
        x.Append("</sheetView></sheetViews><sheetFormatPr defaultRowHeight=\"15\"/>");
        if (_widths.Count > 0)
        {
            x.Append("<cols>");
            foreach (var (column, width) in _widths.OrderBy(w => w.Key))
                x.Append($"<col min=\"{column}\" max=\"{column}\" width=\"{Number(width)}\" customWidth=\"1\"/>");
            x.Append("</cols>");
        }

        x.Append("<sheetData>");
        foreach (var (row, cells) in _rows)
        {
            x.Append($"<row r=\"{row}\"");
            if (_heights.TryGetValue(row, out var height)) x.Append($" ht=\"{Number(height)}\" customHeight=\"1\"");
            x.Append('>');
            foreach (var (column, cell) in cells) AppendCell(x, Name(row, column), cell, styles);
            x.Append("</row>");
        }
        x.Append("</sheetData>");

        if (_filter is { } f) x.Append($"<autoFilter ref=\"A{f.Header}:{Name(f.Last, f.Columns)}\"/>");
        if (_merges.Count > 0)
            x.Append($"<mergeCells count=\"{_merges.Count}\">").AppendJoin("", _merges.Select(m => $"<mergeCell ref=\"{m}\"/>")).Append("</mergeCells>");
        int priority = 1;
        foreach (var (range, max, color) in _bars)
            x.Append($"<conditionalFormatting sqref=\"{range}\"><cfRule type=\"dataBar\" priority=\"{priority++}\"><dataBar>")
             .Append($"<cfvo type=\"num\" val=\"0\"/><cfvo type=\"num\" val=\"{Number(max)}\"/><color rgb=\"{Argb(color)}\"/>")
             .Append("</dataBar></cfRule></conditionalFormatting>");
        if (_links.Count > 0)
            x.Append("<hyperlinks>").AppendJoin("", _links.Select((l, i) => $"<hyperlink ref=\"{l.Ref}\" r:id=\"rId{i + 1}\"/>")).Append("</hyperlinks>");
        // al imprimir: A4 apaisada y todas las columnas en el ancho de la hoja
        x.Append("<pageMargins left=\"0.4\" right=\"0.4\" top=\"0.5\" bottom=\"0.5\" header=\"0.3\" footer=\"0.3\"/>");
        x.Append("<pageSetup paperSize=\"9\" orientation=\"landscape\" fitToWidth=\"1\" fitToHeight=\"0\"/></worksheet>");
        return x.ToString();
    }

    private static void AppendCell(StringBuilder x, string name, Cell cell, StyleBook styles)
    {
        x.Append($"<c r=\"{name}\" s=\"{styles.Index(cell.Style)}\"");
        if (cell.Formula != null)
        {
            x.Append($"><f>{Escape(cell.Formula)}</f><v>{Number(Convert.ToDouble(cell.Value, CultureInfo.InvariantCulture))}</v></c>");
            return;
        }
        switch (cell.Value)
        {
            case null or DBNull or "":
                x.Append("/>");
                break;
            case DateTime date:
                x.Append($"><v>{Number(date.ToOADate())}</v></c>");
                break;
            case TimeSpan time:
                x.Append($"><v>{Number(time.TotalDays)}</v></c>");
                break;
            case int or long or double or float or decimal:
                x.Append($"><v>{Number(Convert.ToDouble(cell.Value, CultureInfo.InvariantCulture))}</v></c>");
                break;
            default:
                var text = cell.Value.ToString()!.ReplaceLineEndings("\n");
                if (text.Length > MaxText) text = text[..MaxText];
                x.Append($" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(text)}</t></is></c>");
                break;
        }
    }

    private static string Number(double value) => value.ToString("0.##########", CultureInfo.InvariantCulture);

    private static string Argb(Color c) => $"FF{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>Texto apto para XML: sin los caracteres de control que el formato no admite.</summary>
    private static string Escape(string text)
    {
        var clean = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (XmlConvert.IsXmlChar(text[i])) clean.Append(text[i]);
            else if (i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1])) clean.Append(text[i]).Append(text[++i]);
        }
        return SecurityElement.Escape(clean.ToString()) ?? "";
    }

    /// <summary>La tabla de estilos del archivo: cada combinación distinta se anota una vez.</summary>
    private sealed class StyleBook
    {
        private readonly List<string> _fonts = new() { "<font><sz val=\"10\"/><name val=\"Segoe UI\"/><family val=\"2\"/></font>" };
        // las dos primeras las exige el formato
        private readonly List<string> _fills = new() { "<fill><patternFill patternType=\"none\"/></fill>", "<fill><patternFill patternType=\"gray125\"/></fill>" };
        private readonly List<string> _borders = new() { "<border><left/><right/><top/><bottom/><diagonal/></border>" };
        private readonly List<string> _formats = new();
        private readonly List<string> _styles = new() { "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" };
        private readonly Dictionary<Style, int> _known = new();

        private static int Register(List<string> list, string xml)
        {
            int i = list.IndexOf(xml);
            if (i >= 0) return i;
            list.Add(xml);
            return list.Count - 1;
        }

        public int Index(Style style)
        {
            if (_known.TryGetValue(style, out var index)) return index;

            int font = Register(_fonts, "<font>" + (style.Bold ? "<b/>" : "") + (style.Underline ? "<u/>" : "")
                + $"<sz val=\"{Number(style.Size)}\"/>" + (style.Ink is { } ink ? $"<color rgb=\"{Argb(ink)}\"/>" : "")
                + "<name val=\"Segoe UI\"/><family val=\"2\"/></font>");
            int fill = style.Fill is { } back
                ? Register(_fills, $"<fill><patternFill patternType=\"solid\"><fgColor rgb=\"{Argb(back)}\"/><bgColor indexed=\"64\"/></patternFill></fill>")
                : 0;
            static string Side(string name, Color? color) => color is { } c ? $"<{name} style=\"thin\"><color rgb=\"{Argb(c)}\"/></{name}>" : $"<{name}/>";
            int border = Register(_borders, "<border>" + Side("left", style.Box) + Side("right", style.Box) + Side("top", style.Box)
                + Side("bottom", style.Box ?? style.Under) + "<diagonal/></border>");
            // los formatos propios se numeran desde 164
            int format = style.Format is { } code ? 164 + Register(_formats, code) : 0;
            var horizontal = style.Align == Align.Auto ? "" : $" horizontal=\"{style.Align.ToString().ToLowerInvariant()}\"";

            _styles.Add($"<xf numFmtId=\"{format}\" fontId=\"{font}\" fillId=\"{fill}\" borderId=\"{border}\" xfId=\"0\""
                + " applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\">"
                + $"<alignment{horizontal} vertical=\"center\"{(style.Wrap ? " wrapText=\"1\"" : "")}/></xf>");
            return _known[style] = _styles.Count - 1;
        }

        public string Xml()
        {
            static string Block(string name, List<string> items) => $"<{name} count=\"{items.Count}\">{string.Concat(items)}</{name}>";
            var formats = _formats.Select((code, i) => $"<numFmt numFmtId=\"{164 + i}\" formatCode=\"{Escape(code)}\"/>").ToList();
            return $"<styleSheet xmlns=\"{Main}\">" + (formats.Count > 0 ? Block("numFmts", formats) : "")
                + Block("fonts", _fonts) + Block("fills", _fills) + Block("borders", _borders)
                + "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>"
                + Block("cellXfs", _styles)
                + "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>";
        }
    }
}
