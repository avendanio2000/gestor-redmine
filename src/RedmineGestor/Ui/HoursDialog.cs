using System.Data;
using System.Drawing.Drawing2D;
using System.Globalization;
using RedmineGestor.Models;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Lo común a las ventanas de horas (las de un ticket y las de un nodo del árbol): la grilla con sus columnas de
/// tiempo, el orden y la fila elegida que se conservan, el ancho de columnas y las piezas dibujadas del encabezado.
/// </summary>
public abstract partial class HoursDialog : Form
{
    protected const TextFormatFlags Line = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
    // dentro de las celdas el texto tiene que respetar el recorte cuando la grilla se desplaza de costado
    protected const TextFormatFlags InCell = Line | TextFormatFlags.PreserveGraphicsClipping;
    protected const TextFormatFlags Centered = InCell | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding;

    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-AR");

    /// <summary>Panel dibujado a mano, sin parpadeo.</summary>
    protected sealed class Canvas : Panel
    {
        public Canvas()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }
    }

    /// <summary>Un indicador del encabezado; <paramref name="Bar"/> dibuja una barra de avance al pie.</summary>
    protected sealed record Tile(string Caption, string Value, string Sub, Color Color, double? Bar = null);

    /// <summary>Lo que muestra el encabezado: se dibuja en la ventana y encabeza la planilla exportada.</summary>
    protected sealed record Summary((string Text, Color Color)[] Badges, string About, string Title, Color Accent,
        Tile[] Tiles, IReadOnlyList<(string Name, double Total)> People);

    protected abstract Summary Summarize();

    protected void PaintSummary(Graphics g, int width)
    {
        var s = Summarize();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PaintTitleCard(g, width, s.Badges, s.About, s.Title, s.Accent);
        PaintTiles(g, width, s.Tiles);
        PaintPeople(g, width, s.People);
    }

    protected readonly AppConfig Cfg;
    protected readonly DataGridView Grid = DarkControls.Grid();
    protected readonly DataTable Table = new();
    protected readonly Label Status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Font = Theme.Small, ForeColor = Theme.TextDim };
    protected CancellationTokenSource? Cts;

    private readonly CheckBox _loadedColumn = Option("Cargado el");
    private readonly Button _export = DarkControls.Button("Exportar a Excel");

    // barra de carga, abajo, a la izquierda del texto de estado; solo se ve mientras se lee
    private readonly LoadBar _loadBar = new() { Dock = DockStyle.Top, Surface = Theme.Back };
    private readonly Panel _loadArea = new()
    {
        Dock = DockStyle.Left, Width = Theme.S(184), BackColor = Theme.Back, Padding = new Padding(0, Theme.S(17), Theme.S(14), 0), Visible = false,
    };

    // orden de la grilla (al abrir, lo más nuevo arriba) y fila elegida: se conservan al volver a leer
    private string _sortColumn = "Fecha";
    private bool _descending = true;
    private bool _filling;
    private int? _selectedId;

    // anchos y columnas opcionales que se recuerdan; se guardan al cerrar
    private string _layout = "";
    private bool _unsaved;

    // la columna de texto ocupa el lugar que sobra, hasta que se le cambie el ancho a mano
    private string _flexColumn = "";
    private int _flexMin;
    private bool _flexSized, _fitting, _shown;

    protected HoursDialog(AppConfig cfg, string title, Size size, Size minimum)
    {
        Cfg = cfg;
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Font = Theme.UiFont;
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Min(Theme.S(size.Width), work.Width - Theme.S(30)), Math.Min(Theme.S(size.Height), work.Height - Theme.S(50)));
        MinimumSize = new Size(Math.Min(Theme.S(minimum.Width), work.Width), Math.Min(Theme.S(minimum.Height), work.Height));
        FormClosed += (_, _) =>
        {
            Cts?.Cancel();
            if (_unsaved) Cfg.Save();
        };
    }

    protected static CheckBox Option(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = Theme.Text, Font = Theme.Small, Cursor = Cursors.Hand, Margin = new Padding(0, 0, Theme.S(14), 0),
    };

    protected bool ShowsLoadedColumn => _loadedColumn.Checked;

    /// <summary>Arma la ventana: encabezado, grilla, detalle opcional y la barra de abajo.</summary>
    protected void Compose(Control header, Control? detail, IEnumerable<CheckBox> options, IEnumerable<Button> actions)
    {
        var frame = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back, Padding = new Padding(Theme.S(12), 0, Theme.S(12), detail == null ? Theme.S(2) : 0) };
        var border = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Border, Padding = new Padding(1) };
        border.Controls.Add(Grid);
        frame.Controls.Add(border);

        var close = DarkControls.Button("Cerrar", primary: true);
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Padding = new Padding(0, Theme.S(7), 0, 0) };
        _export.Enabled = false; // hasta que haya filas
        _export.Click += (_, _) => Export();
        buttons.Controls.AddRange(actions.Prepend(_export).Append(close).ToArray<Control>());
        var checks = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Padding = new Padding(0, Theme.S(12), 0, 0) };
        checks.Controls.AddRange(options.Append(_loadedColumn).ToArray<Control>());
        var bar = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(46), BackColor = Theme.Back, Padding = new Padding(Theme.S(14), 0, Theme.S(6), 0) };
        _loadBar.Height = Theme.S(12);
        _loadArea.Controls.Add(_loadBar);
        bar.Controls.Add(Status);
        bar.Controls.Add(_loadArea);
        bar.Controls.Add(checks);
        bar.Controls.Add(buttons);

        Controls.Add(frame);
        if (detail != null) Controls.Add(detail);
        Controls.Add(header);
        Controls.Add(bar);

        Shown += async (_, _) =>
        {
            _shown = true;
            FitFlex();
            close.Focus();
            await LoadAsync();
        };
    }

    protected abstract Task LoadAsync();

    // ── barra de carga ─────────────────────────────────────────────────────

    /// <summary>Muestra la barra con el segmento en movimiento (todavía no se sabe cuánto falta).</summary>
    protected void ShowLoadBar()
    {
        _loadBar.SetIndeterminate();
        _loadArea.Visible = true;
        _export.Enabled = false; // mientras se lee, las filas pueden no ser las que se van a ver
    }

    protected void LoadStep(int done, int total) => _loadBar.SetProgress(done, total);

    protected void HideLoadBar()
    {
        _loadArea.Visible = false;
        _export.Enabled = Table.Rows.Count > 0;
    }

    // ── columnas ───────────────────────────────────────────────────────────

    /// <summary>Columnas de la tabla que tienen las dos ventanas.</summary>
    protected void AddCommonData()
    {
        Table.Columns.Add("Id", typeof(int));
        Table.Columns.Add("Orden", typeof(int)); // posición cronológica, la misma con la que se acumula
        Table.Columns.Add("Fecha", typeof(DateTime));
        Table.Columns.Add("Hora", typeof(TimeSpan));
        Table.Columns.Add("CargadoEl", typeof(DateTime));
        Table.Columns.Add("Dia", typeof(string));
        Table.Columns.Add("DiaNum", typeof(int)); // el día ordena de lunes a domingo, no por abecedario
        Table.Columns.Add("Horas", typeof(double));
        Table.Columns.Add("Acumuladas", typeof(double));
        Table.Columns.Add("Estado", typeof(string));        // el que tenía el ticket al cargar la imputación
        Table.Columns.Add("EstadoActual", typeof(string));  // el que tiene hoy
    }

    protected static DataGridViewColumn[] TimeColumns() => new DataGridViewColumn[]
    {
        Narrow(DarkControls.Col("FECHA", "Fecha", 82)),
        Narrow(DarkControls.Col("HORA", "Hora", 52)),
        Narrow(DarkControls.Col("CARGADO EL", "CargadoEl", 88)),
        Narrow(DarkControls.Col("DÍA", "Dia", 68)),
    };

    /// <summary>Menos margen interno, para que las columnas de tiempo dejen más lugar al resto.</summary>
    private static DataGridViewColumn Narrow(DataGridViewColumn column)
    {
        column.DefaultCellStyle.Padding = column.HeaderCell.Style.Padding = new Padding(2, 0, 0, 0);
        return column;
    }

    protected static DataGridViewColumn[] TotalColumns(int statusWidth) => new DataGridViewColumn[]
    {
        DarkControls.Col("HORAS", "Horas", 68, align: DataGridViewContentAlignment.MiddleRight),
        DarkControls.Col("ACUMULADAS", "Acumuladas", 104, align: DataGridViewContentAlignment.MiddleRight),
        DarkControls.Col("ESTADO PREVIO", "Estado", statusWidth),
        DarkControls.Col("ESTADO ACTUAL", "EstadoActual", statusWidth),
    };

    /// <summary>Los datos de tiempo de una fila, tomados de una imputación.</summary>
    protected static void SetTime(DataRow row, TimeEntry entry)
    {
        var loaded = entry.CreatedOn.ToLocalTime();
        row["Fecha"] = entry.SpentOn.Date;
        row["Hora"] = new TimeSpan(loaded.Hour, loaded.Minute, loaded.Second);
        row["CargadoEl"] = loaded.Date;
        row["Dia"] = DayName(entry.SpentOn);
        row["DiaNum"] = ((int)entry.SpentOn.DayOfWeek + 6) % 7;
    }

    protected void ConfigureGrid(string layout, string flexColumn, int flexMin)
    {
        _layout = layout;
        _flexColumn = flexColumn;
        _flexMin = flexMin;
        Grid.BackgroundColor = Theme.Panel;
        Grid.DefaultCellStyle.BackColor = Theme.Panel;
        Grid.RowTemplate.Height = Theme.S(31);
        Grid.ColumnHeadersHeight = Theme.S(34);
        Grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Control;
        Grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Control;
        Grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        Grid.AllowUserToResizeColumns = true;

        foreach (DataGridViewColumn column in Grid.Columns) column.SortMode = DataGridViewColumnSortMode.Programmatic;
        Grid.Columns["Fecha"]!.ToolTipText = "Día al que se imputaron las horas";
        Grid.Columns["Hora"]!.ToolTipText = "Hora en que se cargó la imputación";
        Grid.Columns["CargadoEl"]!.ToolTipText = "Fecha en que se cargó (en naranja si fue otro día que el imputado)";
        Grid.Columns["Dia"]!.ToolTipText = "Día de la semana de la fecha imputada";
        Grid.Columns["Estado"]!.ToolTipText = "Estado que tenía el ticket cuando se cargó la imputación";
        Grid.Columns["EstadoActual"]!.ToolTipText = "Estado que tiene hoy el ticket";
        Grid.Columns["Fecha"]!.DefaultCellStyle.Format = "dd/MM/yyyy";
        Grid.Columns["CargadoEl"]!.DefaultCellStyle.Format = "dd/MM/yyyy";
        _loadedColumn.Checked = Cfg.HoursLoadedColumn;
        Grid.Columns["CargadoEl"]!.Visible = _loadedColumn.Checked;
        RestoreWidths();
        Grid.DataSource = Table;
        ApplySort();

        Grid.CellFormatting += FormatCell;
        Grid.CellPainting += PaintCell;
        Grid.DataBindingComplete += (_, _) => AfterRowsChanged();
        Grid.ColumnHeaderMouseClick += (_, e) =>
        {
            if (e.Button != System.Windows.Forms.MouseButtons.Left) return;
            var column = Grid.Columns[e.ColumnIndex];
            // sobre el borde se está cambiando el ancho, no ordenando
            if ((e.X <= Theme.S(5) && e.ColumnIndex > 0) || e.X >= column.Width - Theme.S(5)) return;
            _descending = column.Name == _sortColumn && !_descending;
            _sortColumn = column.Name;
            Resort();
        };
        Grid.ColumnDividerDoubleClick += (_, e) =>
        {
            if (e.ColumnIndex < 0) return;
            e.Handled = true;
            AutoFit(Grid.Columns[e.ColumnIndex]);
        };
        Grid.ColumnWidthChanged += (_, e) =>
        {
            if (_fitting || !_shown) return;
            Remember(e.Column);
            BeginInvoke(AfterColumnsResized);
        };
        Grid.SizeChanged += (_, _) => FitFlex();
        Grid.SelectionChanged += (_, _) =>
        {
            if (_filling) return;
            _selectedId = ChosenId ?? _selectedId;
            OnChosenChanged();
        };
        _loadedColumn.CheckedChanged += (_, _) =>
        {
            Grid.Columns["CargadoEl"]!.Visible = _loadedColumn.Checked;
            Cfg.HoursLoadedColumn = _loadedColumn.Checked;
            _unsaved = true;
            if (!_loadedColumn.Checked && _sortColumn == "CargadoEl")
            {
                _sortColumn = "Fecha";
                _descending = true;
                Resort();
            }
            FitFlex();
            OnLoadedColumnChanged();
        };
    }

    private void AfterColumnsResized()
    {
        if (IsDisposed) return;
        AfterRowsChanged();
        FitFlex();
    }

    /// <summary>La columna de texto toma el ancho que queda libre y se fijan las columnas que correspondan.</summary>
    protected void FitFlex()
    {
        if (_fitting || Grid.ClientSize.Width <= 0) return;
        _fitting = true;
        if (!_flexSized && Grid.Columns.Contains(_flexColumn))
        {
            var flex = Grid.Columns[_flexColumn]!;
            int others = Grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible && c != flex).Sum(c => c.Width);
            var bar = Grid.Controls.OfType<VScrollBar>().FirstOrDefault();
            int room = Grid.ClientSize.Width - others - (bar is { Visible: true } ? bar.Width : 0) - 1;
            // si además va siempre ajustada, no queda más angosta que su texto
            int least = AlwaysFitted(flex.Name) ? ContentFit(flex) : Theme.S(_flexMin);
            flex.Width = Math.Max(least, room);
        }
        FreezeColumns();
        _fitting = false;
    }

    /// <summary>Última columna que queda fija al desplazarse de costado, en la grilla y en Excel; vacío = ninguna.</summary>
    protected virtual string FrozenThrough => "";

    /// <summary>
    /// Lo fijo no puede tapar la grilla (el resto quedaría inalcanzable): si no entra, la última columna fija se
    /// recorta, y en una ventana muy angosta no se fija nada.
    /// </summary>
    private void FreezeColumns()
    {
        if (FrozenThrough.Length == 0 || !Grid.Columns.Contains(FrozenThrough)) return;
        var column = Grid.Columns[FrozenThrough]!;
        int before = Grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible && c.DisplayIndex < column.DisplayIndex).Sum(c => c.Width);
        int most = Grid.ClientSize.Width - before - Theme.S(340); // lugar que queda para desplazar lo demás
        if (most < Theme.S(160))
        {
            // una por una: soltar solo la primera deja fija a "Cargado el" si está oculta, y al mostrarla arrastra a las anteriores
            foreach (DataGridViewColumn each in Grid.Columns)
                if (each.Frozen) each.Frozen = false;
            return;
        }
        if (column.Width > most) column.Width = most;
        column.Frozen = true;
    }

    /// <summary>Doble clic en el borde de una columna: el ancho justo para su título y lo más largo que contiene.</summary>
    private void AutoFit(DataGridViewColumn column)
    {
        SizeToContent(column);
        Remember(column);
        AfterColumnsResized();
    }

    private void SizeToContent(DataGridViewColumn column)
    {
        int width = ContentFit(column);
        _fitting = true;
        // las que van siempre ajustadas no tienen tope: tiene que entrar todo en un renglón
        column.Width = Math.Min(width, AlwaysFitted(column.Name) ? 30000 : Theme.S(900));
        _fitting = false;
    }

    private int ContentFit(DataGridViewColumn column)
    {
        int width = TextRenderer.MeasureText(column.HeaderText, Theme.Caption).Width + Theme.S(34);
        foreach (DataGridViewRow row in Grid.Rows) width = Math.Max(width, ContentWidth(row, column.Name));
        return width;
    }

    /// <summary>Columnas que se ajustan solas a su contenido cada vez que se cargan los datos (no se recuerda su ancho).</summary>
    protected virtual bool AlwaysFitted(string column) => false;

    /// <summary>Los anchos que se dejaron la vez anterior, para cualquier ticket o nodo (guardados a 96 DPI).</summary>
    private void RestoreWidths()
    {
        if (Cfg.GridColumnWidths.GetValueOrDefault(_layout) is not { } saved) return;
        foreach (DataGridViewColumn column in Grid.Columns)
        {
            if (AlwaysFitted(column.Name) || !saved.TryGetValue(column.Name, out int width)) continue;
            column.Width = Theme.S(Math.Clamp(width, 20, 2000));
            if (column.Name == _flexColumn) _flexSized = true;
        }
    }

    /// <summary>Se cambió el ancho a mano: se anota para guardarlo al cerrar la ventana.</summary>
    private void Remember(DataGridViewColumn column)
    {
        if (column.Name == _flexColumn) _flexSized = true;
        if (AlwaysFitted(column.Name)) return;
        if (Cfg.GridColumnWidths.GetValueOrDefault(_layout) is not { } saved) Cfg.GridColumnWidths[_layout] = saved = new();
        saved[column.Name] = (int)Math.Round(column.Width / Theme.Scale);
        _unsaved = true;
    }

    protected virtual int ContentWidth(DataGridViewRow row, string column)
    {
        var text = row.Cells[column].FormattedValue?.ToString() ?? "";
        return column switch
        {
            "Estado" or "EstadoActual" => PillWidth(text),
            "Horas" => Theme.S(56),
            "Acumuladas" => Theme.S(80),
            _ => TextRenderer.MeasureText(text, column == "Fecha" ? Theme.Bold : Theme.UiFont).Width + Theme.S(16),
        };
    }

    // ── filas, orden y elección ────────────────────────────────────────────

    protected void Refill(Action addRows)
    {
        _filling = true;
        Table.Rows.Clear();
        addRows();
        ApplySort();
        foreach (DataGridViewColumn column in Grid.Columns)
            if (AlwaysFitted(column.Name)) SizeToContent(column);
        AfterRowsChanged();
        // si la elegida ahora no se muestra, se recuerda para cuando vuelva
        SelectRow(_selectedId);
        _selectedId ??= ChosenId;
        _filling = false;
        OnChosenChanged();
        if (IsHandleCreated) BeginInvoke(FitFlex);
    }

    private void Resort()
    {
        var shown = ChosenId;
        _filling = true;
        ApplySort();
        AfterRowsChanged();
        SelectRow(shown);
        _filling = false;
        OnChosenChanged();
    }

    private void ApplySort()
    {
        var dir = _descending ? " DESC" : " ASC";
        Table.DefaultView.Sort = _sortColumn switch
        {
            "Fecha" or "Hora" => $"{_sortColumn}{dir}, Orden{dir}",
            "CargadoEl" => $"CargadoEl{dir}, Hora{dir}, Orden{dir}",
            "Dia" => $"DiaNum{dir}, Orden DESC",
            _ => $"{_sortColumn}{dir}, Orden DESC",
        };
        foreach (DataGridViewColumn column in Grid.Columns)
            column.HeaderCell.SortGlyphDirection = column.Name != _sortColumn ? SortOrder.None : _descending ? SortOrder.Descending : SortOrder.Ascending;
    }

    private DataGridViewRow? Chosen() => Grid.SelectedRows.Count > 0 ? Grid.SelectedRows[0] : Grid.CurrentRow;

    protected static int? IdOf(DataGridViewRow? row) => row?.DataBoundItem is DataRowView view ? (int)view["Id"] : null;

    protected int? ChosenId => IdOf(Chosen());

    /// <summary>Elige esa fila y la deja a la vista; si no está en la lista, la primera.</summary>
    private void SelectRow(int? id)
    {
        if (Grid.Rows.Count == 0) return;
        var row = Grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => IdOf(r) == id) ?? Grid.Rows[0];
        Grid.ClearSelection();
        Grid.CurrentCell = row.Cells["Fecha"];
        row.Selected = true;
    }

    protected virtual void OnChosenChanged() { }

    protected virtual void OnLoadedColumnChanged() { }

    /// <summary>Las filas se volvieron a crear o cambiaron los anchos (para recalcular altos).</summary>
    protected virtual void AfterRowsChanged() { }

    // ── celdas ─────────────────────────────────────────────────────────────

    private void FormatCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.CellStyle == null || Grid.Rows[e.RowIndex].DataBoundItem is not DataRowView view) return;
        switch (Grid.Columns[e.ColumnIndex].Name)
        {
            case "Hora" when e.Value is TimeSpan time:
                e.Value = time.ToString(@"hh\:mm");
                e.FormattingApplied = true;
                break;
            case "CargadoEl" when e.Value is DateTime loaded:
                bool otherDay = view["Fecha"] is DateTime spent && loaded != spent;
                e.CellStyle.ForeColor = otherDay ? Theme.Strong(Theme.Amber) : Theme.TextDim;
                break;
            case "Dia":
                if (view["DiaNum"] is int day && day >= 5) e.CellStyle.ForeColor = Theme.Strong(Theme.Violet); // fin de semana
                break;
            case "Fecha":
                e.CellStyle.Font = Theme.Bold;
                e.CellStyle.ForeColor = Theme.TextMain;
                break;
        }
    }

    private void PaintCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.ColumnIndex < 0 || e.Graphics == null) return;
        var g = e.Graphics;
        var cell = e.CellBounds;
        if (e.RowIndex < 0)
        {
            // en los títulos, una rayita marca el borde del que se arrastra para cambiar el ancho
            e.Paint(cell, DataGridViewPaintParts.All);
            using var p = new Pen(Theme.Line);
            g.DrawLine(p, cell.Right - 1, cell.Y + Theme.S(8), cell.Right - 1, cell.Bottom - Theme.S(8));
            e.Handled = true;
            return;
        }
        var name = Grid.Columns[e.ColumnIndex].Name;
        if (!Paints(name) || Grid.Rows[e.RowIndex].DataBoundItem is not DataRowView view) return;

        e.Paint(cell, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground | DataGridViewPaintParts.Border);
        var saved = g.Save();
        g.SetClip(cell, CombineMode.Intersect);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PaintContent(name, view, g, cell);
        g.Restore(saved);
        e.Handled = true;
    }

    protected virtual bool Paints(string column) => column is "Horas" or "Acumuladas" or "Estado" or "EstadoActual";

    /// <summary>Total contra el que se miden las barras del acumulado y, si hay, el límite que no habría que pasar.</summary>
    protected abstract (double Total, double? Limit) BarScale { get; }

    protected virtual void PaintContent(string column, DataRowView view, Graphics g, Rectangle cell)
    {
        switch (column)
        {
            case "Estado" or "EstadoActual":
                if (view[column] is string { Length: > 0 } status) Pill(g, cell, status, Theme.StatusColor(status));
                break;
            case "Horas" when view["Horas"] is double hours:
                var chip = new Rectangle(cell.Right - Theme.S(48), cell.Y + (cell.Height - Theme.S(21)) / 2, Theme.S(42), Theme.S(21));
                Theme.FillRound(g, chip, Theme.S(5), Theme.Mix(Theme.Accent, 34, Theme.Panel), Theme.Mix(Theme.Accent, 120, Theme.Panel));
                TextRenderer.DrawText(g, hours.ToString("0.##"), Theme.Bold, chip, Theme.TextMain, Centered);
                break;
            case "Acumuladas" when view["Acumuladas"] is double sum:
                var (total, limit) = BarScale;
                double scale = Math.Max(total, limit ?? 0);
                int middle = cell.Y + cell.Height / 2;
                TextRenderer.DrawText(g, sum.ToString("0.##"), Theme.UiFont, new Rectangle(cell.X, middle - Theme.S(13), cell.Width - Theme.S(8), Theme.S(18)), Theme.Text,
                    InCell | TextFormatFlags.Right);
                PaintBar(g, new Rectangle(cell.X + Theme.S(8), middle + Theme.S(7), cell.Width - Theme.S(16), Theme.S(3)),
                    scale > 0 ? sum / scale : 0, limit is { } max && sum > max ? Theme.Down : Theme.AccentSoft);
                break;
        }
    }

    // ── piezas ─────────────────────────────────────────────────────────────

    /// <summary>Tarjeta del título, con el mismo color elegido para el encabezado del detalle del ticket.</summary>
    protected void PaintTitleCard(Graphics g, int width, IEnumerable<(string Text, Color Color)> badges, string about, string title, Color accent)
    {
        var card = new Rectangle(Theme.S(12), Theme.S(10), width - Theme.S(24), Theme.S(66));
        Color? custom = HeaderColors.Parse(Cfg.HeaderColor);
        var ink = custom is { } chosen ? HeaderColors.TextOn(chosen) : Theme.TextMain;
        var dim = custom is { } under ? Theme.Mix(ink, 215, under) : Theme.TextDim;
        if (custom is { } fill) Theme.FillRound(g, card, 8, fill, Theme.Mix(ink, 70, fill), 1.4f);
        else Theme.FillRound(g, card, 8, Theme.Mix(accent, 28, Theme.Panel), Theme.Mix(accent, 210, Theme.Back), 1.4f);
        float x = card.X + Theme.S(12), y = card.Y + Theme.S(9);
        foreach (var (text, color) in badges)
            if (text.Length > 0) x += Theme.DrawBadge(g, text, Theme.Caption, color, x, y).Width + 6;
        var line = new Rectangle((int)x + 4, (int)y, card.Right - (int)x - Theme.S(14), Theme.S(19));
        // si empieza con el número del ticket, el número va destacado como en el árbol
        int cut = about.StartsWith('#') ? about.IndexOf(" · ", StringComparison.Ordinal) : -1;
        if (cut > 0)
        {
            line.X += Theme.S(3); // el margen que el texto común deja a la izquierda
            line.Width -= Theme.S(3);
            Theme.DrawTicketRef(g, about[..cut], about[cut..], line, ink, dim);
        }
        else TextRenderer.DrawText(g, about, Theme.Small, line, dim, Line);
        TextRenderer.DrawText(g, title, Theme.Title, new Rectangle(card.X + Theme.S(9), card.Y + Theme.S(33), card.Width - Theme.S(18), Theme.S(28)), ink, Line);
    }

    /// <summary>Indicadores en una fila, como los del tablero.</summary>
    protected static void PaintTiles(Graphics g, int width, IReadOnlyList<Tile> tiles)
    {
        int left = Theme.S(12), gap = Theme.S(8), tileW = (width - 2 * left - gap * (tiles.Count - 1)) / tiles.Count;
        for (int i = 0; i < tiles.Count; i++)
        {
            var tile = tiles[i];
            var r = new Rectangle(left + i * (tileW + gap), Theme.S(84), tileW, Theme.S(58));
            Theme.FillRound(g, r, 7, Theme.Panel, Theme.Mix(tile.Color, 130, Theme.Back), 1.2f);
            TextRenderer.DrawText(g, tile.Caption, Theme.Caption, new Rectangle(r.X + Theme.S(8), r.Y + Theme.S(6), r.Width - Theme.S(12), Theme.S(15)), Theme.TextDim, Line);
            TextRenderer.DrawText(g, tile.Value, Theme.Title, new Rectangle(r.X + Theme.S(8), r.Y + Theme.S(22), r.Width * 3 / 5, Theme.S(26)), Theme.Strong(tile.Color), Line);
            TextRenderer.DrawText(g, tile.Sub, Theme.Tiny, new Rectangle(r.X + r.Width / 2, r.Y + Theme.S(26), r.Width / 2 - Theme.S(8), Theme.S(20)), Theme.TextDim, Line | TextFormatFlags.Right);
            if (tile.Bar is { } fraction)
                PaintBar(g, new Rectangle(r.X + Theme.S(10), r.Bottom - Theme.S(8), r.Width - Theme.S(20), Theme.S(3)), fraction, fraction > 1 ? Theme.Down : tile.Color);
        }
    }

    /// <summary>Horas por persona, de la que más cargó a la que menos.</summary>
    protected static void PaintPeople(Graphics g, int width, IReadOnlyList<(string Name, double Total)> people)
    {
        int left = Theme.S(12), right = width - left, x = left, y = Theme.S(150), h = Theme.S(24);
        for (int i = 0; i < people.Count; i++)
        {
            var (name, hours) = people[i];
            var label = $"{name} · {Hours(hours)}";
            int w = TextRenderer.MeasureText(g, label, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width + Theme.S(36);
            if (x + w > right - (i < people.Count - 1 ? Theme.S(60) : 0))
            {
                TextRenderer.DrawText(g, $"+{people.Count - i} más", Theme.Small, new Rectangle(x, y, Theme.S(60), h), Theme.TextDim, Line);
                break;
            }
            Theme.FillRound(g, new Rectangle(x, y, w, h), h / 2f, Theme.Panel, Theme.Border);
            PaintAvatar(g, name, new Rectangle(x + Theme.S(3), y + Theme.S(3), h - Theme.S(6), h - Theme.S(6)));
            TextRenderer.DrawText(g, label, Theme.Small, new Rectangle(x + h + Theme.S(2), y, w - h - Theme.S(4), h), Theme.Text, Line | TextFormatFlags.NoPadding);
            x += w + Theme.S(6);
        }
    }

    protected static void PaintAvatar(Graphics g, string name, Rectangle r)
    {
        using (var b = new SolidBrush(Theme.Mix(Theme.GroupColor(name), 160, Theme.Back))) g.FillEllipse(b, r);
        TextRenderer.DrawText(g, Theme.Initials(name), Theme.Tiny, r, Theme.TextMain, Centered);
    }

    protected static int PillWidth(string text) => TextRenderer.MeasureText(text, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width + Theme.S(26);

    /// <summary>Insignia dentro de una celda: se recorta con puntos suspensivos si la columna es angosta.</summary>
    protected static void Pill(Graphics g, Rectangle cell, string text, Color color)
    {
        var measured = TextRenderer.MeasureText(g, text, Theme.Small, Size.Empty, TextFormatFlags.NoPadding);
        int w = Math.Min(cell.Width - Theme.S(10), measured.Width + Theme.S(14)), h = Theme.S(20);
        if (w <= 0) return;
        var r = new Rectangle(cell.X + Theme.S(4), cell.Y + (cell.Height - h) / 2, w, h);
        Theme.FillRound(g, r, Theme.S(5), Theme.Mix(color, 38, Theme.Panel), Theme.Mix(color, 130, Theme.Panel));
        TextRenderer.DrawText(g, text, Theme.Small, r, Theme.Strong(color), Centered);
    }

    protected static void PaintBar(Graphics g, Rectangle r, double fraction, Color color)
    {
        using (var b = new SolidBrush(Theme.Control)) g.FillRectangle(b, r);
        using (var b = new SolidBrush(color)) g.FillRectangle(b, r.X, r.Y, (float)(r.Width * Math.Clamp(fraction, 0, 1)), r.Height);
    }

    protected static string DayName(DateTime date)
    {
        var name = Spanish.DateTimeFormat.GetDayName(date.DayOfWeek);
        return char.ToUpper(name[0], Spanish) + name[1..];
    }

    protected static string Hours(double h) => h.ToString("0.##") + " h";

    protected static string ErrorText(Exception ex)
        => ex is HttpRequestException or TaskCanceledException ? "sin conexión con Redmine (¿VPN?)." : ex.Message;
}
