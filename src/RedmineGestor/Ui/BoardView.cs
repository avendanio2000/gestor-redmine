using System.Data;
using System.Drawing.Drawing2D;
using RedmineGestor.Models;

namespace RedmineGestor.Ui;

/// <summary>Tablero general: indicadores arriba, filtros y grilla ordenable de todos mis tickets abiertos.</summary>
public sealed class BoardView : UserControl
{
    private const string All = "(todos)";

    private readonly KpiStrip _kpis = new();
    private readonly FlowLayoutPanel _filters = new()
    {
        Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Panel,
        Padding = new Padding(10, 8, 10, 6), WrapContents = true,
    };
    private readonly ComboBox _project = DarkControls.Combo(190);
    private readonly ComboBox _status = DarkControls.Combo(140);
    private readonly ComboBox _tracker = DarkControls.Combo(120);
    private readonly ComboBox _priority = DarkControls.Combo(100);
    private readonly ComboBox _due = DarkControls.Combo(130);
    private readonly ComboBox _age = DarkControls.Combo(130);
    private readonly ComboBox _origin = DarkControls.Combo(120);
    private readonly CheckBox _dormant = new() { Text = "Solo dormidos", AutoSize = true, ForeColor = Theme.Text, Font = Theme.Small, Margin = new Padding(0, 4, 12, 0) };
    private readonly TextBox _search = new() { Width = 170, BackColor = Theme.Control, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.Small, PlaceholderText = "Buscar #id o texto" };
    private readonly Button _clear = DarkControls.Button("Limpiar filtros");
    private readonly DataGridView _grid = DarkControls.Grid();
    private readonly DataTable _table = new();
    private List<Issue> _issues = new();
    private bool _loadingFilters;

    public int DormantDays { get; set; } = 30;
    public event EventHandler<int>? IssueChosen;

    private Dictionary<string, string>? _pending; // filtros a reponer cuando lleguen los tickets

    private (string Name, ComboBox Box)[] Combos => new[]
    {
        ("origen", _origin), ("proyecto", _project), ("estado", _status), ("tipo", _tracker),
        ("prioridad", _priority), ("vencimiento", _due), ("antiguedad", _age),
    };

    /// <summary>Filtros y orden de la grilla, para guardarlos y reponerlos.</summary>
    public Dictionary<string, string> FilterState
    {
        get
        {
            if (_pending != null) return _pending; // todavía no se llegaron a aplicar
            var state = new Dictionary<string, string>();
            foreach (var (name, box) in Combos)
                if (box.SelectedIndex > 0) state[name] = (string)box.SelectedItem!;
            if (_dormant.Checked) state["dormidos"] = "1";
            if (_search.Text.Length > 0) state["texto"] = _search.Text;
            if (_grid.SortedColumn is { } column)
            {
                state["orden"] = column.Name;
                state["sentido"] = _grid.SortOrder == SortOrder.Descending ? "desc" : "asc";
            }
            return state;
        }
        set => _pending = value.Count > 0 ? value : null;
    }

    private void ApplyPending()
    {
        if (_pending is not { } state || _issues.Count == 0) return;
        _pending = null;
        _loadingFilters = true;
        foreach (var (name, box) in Combos)
            if (state.TryGetValue(name, out var value) && box.Items.Contains(value)) box.SelectedItem = value;
        _dormant.Checked = state.ContainsKey("dormidos");
        _search.Text = state.GetValueOrDefault("texto", "");
        _loadingFilters = false;
        if (state.TryGetValue("orden", out var order) && _grid.Columns[order] is { } column)
            _grid.Sort(column, state.GetValueOrDefault("sentido") == "desc" ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending);
    }

    public BoardView()
    {
        BackColor = Theme.Back;
        BuildTable();
        _due.Items.AddRange(new object[] { All, "Vencidos", "Vencen en 7 días", "Con fecha", "Sin fecha" });
        _age.Items.AddRange(new object[] { All, "Sin cambios > 7 d", "Sin cambios > 30 d", "Sin cambios > 90 d", "Creados > 180 d" });
        _origin.Items.AddRange(new object[] { All, "Asignados a mí", "Seguidos", "Otros" });
        _due.SelectedIndex = _age.SelectedIndex = _origin.SelectedIndex = 0;

        void AddFilter(string label, Control c)
        {
            _filters.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = Theme.TextDim, Font = Theme.Caption, Margin = new Padding(0, 6, 4, 0) });
            _filters.Controls.Add(c);
        }
        AddFilter("ORIGEN", _origin);
        AddFilter("PROYECTO", _project);
        AddFilter("ESTADO", _status);
        AddFilter("TIPO", _tracker);
        AddFilter("PRIORIDAD", _priority);
        AddFilter("VENCIMIENTO", _due);
        AddFilter("ANTIGÜEDAD", _age);
        _filters.Controls.Add(_dormant);
        _filters.Controls.Add(_search);
        _search.Margin = new Padding(0, 2, 8, 0);
        _filters.Controls.Add(_clear);

        foreach (var c in new[] { _origin, _project, _status, _tracker, _priority, _due, _age }) c.SelectedIndexChanged += (_, _) => ApplyFilter();
        _dormant.CheckedChanged += (_, _) => ApplyFilter();
        _search.TextChanged += (_, _) => ApplyFilter();
        _clear.Click += (_, _) => ResetFilters();

        _grid.DataSource = _table;
        _grid.CellFormatting += FormatCell;
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) IssueChosen?.Invoke(this, Convert.ToInt32(_grid.Rows[e.RowIndex].Cells["Id"].Value)); };
        _grid.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && _grid.CurrentRow != null) { e.Handled = true; IssueChosen?.Invoke(this, Convert.ToInt32(_grid.CurrentRow.Cells["Id"].Value)); }
        };
        _kpis.Clicked += (_, key) => ApplyKpi(key);

        Controls.Add(_grid);
        Controls.Add(_filters);
        Controls.Add(_kpis);
    }

    private void BuildTable()
    {
        _table.Columns.Add("Id", typeof(int));
        _table.Columns.Add("Proyecto", typeof(string));
        _table.Columns.Add("Tipo", typeof(string));
        _table.Columns.Add("Estado", typeof(string));
        _table.Columns.Add("Prioridad", typeof(string));
        _table.Columns.Add("Asunto", typeof(string));
        _table.Columns.Add("Padre", typeof(string));
        _table.Columns.Add("Vence", typeof(DateTime));
        _table.Columns.Add("DiasVencido", typeof(int));
        _table.Columns.Add("SinCambios", typeof(int));
        _table.Columns.Add("Antiguedad", typeof(int));
        _table.Columns.Add("Realizado", typeof(int));
        _table.Columns.Add("Actualizado", typeof(DateTime));
        _table.Columns.Add("Origen", typeof(string));
        _table.Columns.Add("Asignado", typeof(string));
        _table.Columns.Add("Cerrado", typeof(bool));

        _grid.Columns.AddRange(
            DarkControls.Col("#", "Id", 64),
            DarkControls.Col("ORIGEN", "Origen", 90),
            DarkControls.Col("PROYECTO", "Proyecto", 170),
            DarkControls.Col("TIPO", "Tipo", 100),
            DarkControls.Col("ESTADO", "Estado", 120),
            DarkControls.Col("PRIORIDAD", "Prioridad", 80),
            DarkControls.Col("ASIGNADO", "Asignado", 150),
            DarkControls.Col("ASUNTO", "Asunto", 300, fill: true),
            DarkControls.Col("PADRE", "Padre", 80),
            DarkControls.Col("VENCE", "Vence", 90),
            DarkControls.Col("VENCIDO", "DiasVencido", 70, align: DataGridViewContentAlignment.MiddleRight),
            DarkControls.Col("INACTIVO", "SinCambios", 70, align: DataGridViewContentAlignment.MiddleRight),
            DarkControls.Col("EDAD", "Antiguedad", 60, align: DataGridViewContentAlignment.MiddleRight),
            DarkControls.Col("%", "Realizado", 50, align: DataGridViewContentAlignment.MiddleRight),
            DarkControls.Col("ACTUALIZADO", "Actualizado", 120));
        _grid.Columns["Vence"]!.DefaultCellStyle.Format = "dd/MM/yyyy";
        _grid.Columns["Actualizado"]!.DefaultCellStyle.Format = "dd/MM/yyyy HH:mm";
    }

    public void SetIssues(IEnumerable<Issue> issues)
    {
        _issues = issues.ToList();
        _loadingFilters = true;
        Fill(_project, _issues.Select(i => i.ProjectName));
        Fill(_status, _issues.Select(i => i.StatusName));
        Fill(_tracker, _issues.Select(i => i.TrackerName));
        Fill(_priority, _issues.Select(i => i.Priority?.Name ?? ""));
        _loadingFilters = false;

        _table.BeginLoadData();
        _table.Rows.Clear();
        foreach (var i in _issues)
            _table.Rows.Add(i.Id, i.ProjectName, i.TrackerName, i.StatusName, i.Priority?.Name ?? "", i.Subject,
                i.Parent != null ? "#" + i.Parent.Id : "", i.DueDate.HasValue ? i.DueDate.Value : DBNull.Value,
                i.DaysOverdue is > 0 and var od ? od : DBNull.Value, i.DaysSinceUpdate, i.AgeDays, i.DoneRatio, i.UpdatedOn.ToLocalTime(), OriginText(i), i.AssignedTo?.Name ?? "(sin asignar)", i.IsClosed);
        _table.EndLoadData();
        _kpis.SetIssues(_issues, DormantDays);
        ApplyPending();
        ApplyFilter();
    }

    private static string OriginText(Issue i) => i.IsMine ? "Asignado" : i.Follow switch
    {
        FollowKind.Local => "Seguido",
        FollowKind.Watched => "Monitoreo",
        FollowKind.Child => "Hijo seguido",
        _ => "Otro",
    };

    private static void Fill(ComboBox c, IEnumerable<string> values)
    {
        var prev = c.SelectedItem as string;
        c.Items.Clear();
        c.Items.Add(All);
        foreach (var v in values.Where(v => v.Length > 0).Distinct().OrderBy(v => v)) c.Items.Add(v);
        c.SelectedItem = prev != null && c.Items.Contains(prev) ? prev : All;
        // ancho del desplegable según el texto más largo
        int w = c.Width;
        foreach (var it in c.Items) w = Math.Max(w, TextRenderer.MeasureText(it.ToString(), c.Font).Width + 20);
        c.DropDownWidth = w;
    }

    private static string Esc(string s) => s.Replace("'", "''").Replace("[", "[[]").Replace("*", "[*]").Replace("%", "[%]");

    private void ApplyFilter()
    {
        if (_loadingFilters) return;
        var parts = new List<string>();
        void Eq(ComboBox c, string col) { if (c.SelectedItem is string s && s != All) parts.Add($"{col} = '{Esc(s)}'"); }
        if (_origin.SelectedIndex == 1) parts.Add("Origen = 'Asignado'");
        if (_origin.SelectedIndex == 2) parts.Add("Origen IN ('Seguido', 'Monitoreo', 'Hijo seguido')");
        if (_origin.SelectedIndex == 3) parts.Add("Origen = 'Otro'");
        Eq(_project, "Proyecto");
        Eq(_status, "Estado");
        Eq(_tracker, "Tipo");
        Eq(_priority, "Prioridad");
        var today = DateTime.Today;
        switch (_due.SelectedIndex)
        {
            case 1: parts.Add("DiasVencido > 0"); break;
            case 2: parts.Add($"Vence >= #{today:MM/dd/yyyy}# AND Vence <= #{today.AddDays(7):MM/dd/yyyy}#"); break;
            case 3: parts.Add("Vence IS NOT NULL"); break;
            case 4: parts.Add("Vence IS NULL"); break;
        }
        switch (_age.SelectedIndex)
        {
            case 1: parts.Add("SinCambios > 7"); break;
            case 2: parts.Add("SinCambios > 30"); break;
            case 3: parts.Add("SinCambios > 90"); break;
            case 4: parts.Add("Antiguedad > 180"); break;
        }
        if (_dormant.Checked) parts.Add($"SinCambios >= {DormantDays} AND Cerrado = false");
        var q = _search.Text.Trim();
        if (q.Length > 0)
        {
            var e = Esc(q);
            parts.Add(int.TryParse(q, out var n)
                ? $"(Id = {n} OR Convert(Id, 'System.String') LIKE '%{e}%' OR Padre LIKE '%{e}%')"
                : $"(Asunto LIKE '%{e}%' OR Proyecto LIKE '%{e}%' OR Estado LIKE '%{e}%' OR Asignado LIKE '%{e}%')");
        }
        _table.DefaultView.RowFilter = string.Join(" AND ", parts);
        _kpis.Shown = _table.DefaultView.Count;
    }

    private void ResetFilters()
    {
        _loadingFilters = true;
        foreach (var c in new[] { _origin, _project, _status, _tracker, _priority, _due, _age }) c.SelectedIndex = 0;
        _dormant.Checked = false;
        _search.Text = "";
        _loadingFilters = false;
        ApplyFilter();
    }

    private void ApplyKpi(string key)
    {
        ResetFilters();
        _loadingFilters = true;
        switch (key)
        {
            case "": break;
            case "seguidos": _origin.SelectedIndex = 2; break;
            case "vencidos": _due.SelectedIndex = 1; break;
            case "semana": _due.SelectedIndex = 2; break;
            case "dormidos": _dormant.Checked = true; break;
            default:
                // filtro por grupo de estado: se busca el primer estado que contenga la palabra
                var st = _status.Items.Cast<string>().FirstOrDefault(s => s != All && s.Contains(key, StringComparison.OrdinalIgnoreCase));
                if (st != null) _status.SelectedItem = st;
                break;
        }
        _loadingFilters = false;
        ApplyFilter();
    }

    private void FormatCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.CellStyle == null) return;
        var name = _grid.Columns[e.ColumnIndex].DataPropertyName;
        switch (name)
        {
            case "Estado":
                e.CellStyle.ForeColor = Theme.Strong(Theme.StatusColor(e.Value as string));
                break;
            case "Tipo":
                e.CellStyle.ForeColor = Theme.Strong(Theme.TrackerColor(e.Value as string));
                break;
            case "Prioridad":
                e.CellStyle.ForeColor = Theme.PriorityColor(e.Value as string);
                break;
            case "DiasVencido":
                if (e.Value is int d && d > 0) e.CellStyle.ForeColor = Theme.Down;
                break;
            case "SinCambios":
                if (e.Value is int s && s >= DormantDays) e.CellStyle.ForeColor = Theme.Amber;
                break;
            case "Origen":
                e.CellStyle.ForeColor = (e.Value as string) switch { "Asignado" => Theme.AccentSoft, "Otro" => Theme.TextDim, "Monitoreo" => Theme.Teal, _ => Theme.Gold };
                break;
            case "Id":
                e.CellStyle.Font = Theme.Bold;
                e.CellStyle.ForeColor = Theme.TextMain;
                break;
        }
    }

    /// <summary>Franja de indicadores clickeables (como los "tiles" de la barra superior de Onda).</summary>
    private sealed class KpiStrip : Control
    {
        private readonly List<(string Key, string Caption, int Value, Color Color, Rectangle Rect)> _items = new();
        private int _hover = -1;
        public int Shown { get => _shown; set { _shown = value; Invalidate(); } }
        private int _shown;
        public event EventHandler<string>? Clicked;

        public KpiStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Top;
            Height = 72;
            BackColor = Theme.Back;
        }

        public void SetIssues(List<Issue> issues, int dormantDays)
        {
            _items.Clear();
            void Add(string key, string caption, int value, Color c) => _items.Add((key, caption, value, c, Rectangle.Empty));
            Add("", "TICKETS", issues.Count, Theme.TextMain);
            Add("seguidos", "SEGUIDOS", issues.Count(i => i.IsFollowed), Theme.Gold);
            Add("vencidos", "VENCIDOS", issues.Count(i => i.DaysOverdue > 0), Theme.Down);
            Add("semana", "VENCEN EN 7 DÍAS", issues.Count(i => i.DaysOverdue is <= 0 and >= -7), Theme.Amber);
            Add("dormidos", $"DORMIDOS (≥{dormantDays} D)", issues.Count(i => !i.IsClosed && i.DaysSinceUpdate >= dormantDays), Theme.Gray);
            Add("curso", "EN CURSO", issues.Count(i => Theme.StatusColor(i.StatusName) == Theme.AccentSoft), Theme.AccentSoft);
            Add("stand by", "STAND BY", issues.Count(i => i.StatusName.Contains("stand by", StringComparison.OrdinalIgnoreCase)), Theme.Amber);
            Add("test", "EN TESTING", issues.Count(i => Theme.StatusColor(i.StatusName) == Theme.Teal), Theme.Teal);
            Add("abierto", "ABIERTOS (B-)", issues.Count(i => i.StatusName.Contains("abierto", StringComparison.OrdinalIgnoreCase)), Theme.Violet);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_items.Count == 0) return;
            int pad = 10, gap = 8;
            int w = (Width - 2 * pad - (_items.Count - 1) * gap) / _items.Count;
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                var r = new Rectangle(pad + i * (w + gap), 10, w, Height - 18);
                _items[i] = it with { Rect = r };
                bool hover = i == _hover;
                Theme.FillRound(g, r, 7, hover ? Theme.Control : Theme.Panel, Theme.Mix(it.Color, hover ? 220 : 130, Theme.Back), 1.2f);
                TextRenderer.DrawText(g, it.Caption, Theme.Caption, new Rectangle(r.X + 10, r.Y + 7, r.Width - 14, 14), Theme.TextDim, TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, it.Value.ToString(), Theme.Title, new Rectangle(r.X + 10, r.Y + 22, r.Width - 14, 26), it.Color, TextFormatFlags.SingleLine);
                if (i == 0)
                {
                    var s = $"mostrando {_shown}";
                    TextRenderer.DrawText(g, s, Theme.Tiny, new Rectangle(r.X, r.Y + 30, r.Width - 10, 16), Theme.TextDim, TextFormatFlags.Right | TextFormatFlags.SingleLine);
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = _items.FindIndex(i => i.Rect.Contains(e.Location));
            if (h != _hover) { _hover = h; Invalidate(); }
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            var it = _items.FirstOrDefault(i => i.Rect.Contains(e.Location));
            if (it.Caption != null) Clicked?.Invoke(this, it.Key);
        }
    }
}
