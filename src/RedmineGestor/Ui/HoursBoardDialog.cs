using System.Drawing.Drawing2D;
using System.Globalization;
using RedmineGestor.Models;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Tablero estilo scrum de los tickets de una ventana de horas: una fila por ticket, una columna por estado, y en cada
/// fila las tarjetas de los estados por los que pasó (fecha de entrada, días y horas imputadas mientras estuvo ahí) unidas
/// por flechas. Con el selector de día se ve dónde estaba cada ticket ese día y qué se movió, como en una daily.
/// Todo sale del histórico de cada ticket y de las imputaciones ya leídas: no escribe nada.
/// </summary>
internal sealed class HoursBoardDialog : Form
{
    /// <summary>Un tramo en el que el ticket estuvo en un estado; <c>Hours</c> son las horas cargadas durante ese tramo.</summary>
    private sealed record Period(string Status, DateTime From, DateTime To, double Hours, bool Open, List<(string Name, double Hours)> People);

    private sealed record Lane(Issue Issue, List<Period> Periods, List<TimeEntry> Entries);

    private static readonly TimeSpan SameSave = TimeSpan.FromSeconds(5); // igual que "estado previo" de las ventanas de horas

    private readonly IssueRepository _repo;
    private readonly AppConfig _cfg;
    private readonly string _title;
    private readonly string _about;
    private readonly List<(int Id, List<TimeEntry> Entries)> _input;
    private readonly List<Lane> _lanes = new();
    private List<string> _columns = new();      // las que se muestran
    private List<string> _allColumns = new();   // todos los estados por los que pasó algún ticket
    private readonly CheckBox _hideEmpty = new()
    {
        Text = "Ocultar estados sin horas", AutoSize = true, ForeColor = Theme.Text, Font = Theme.Small, Cursor = Cursors.Hand,
        Margin = new Padding(Theme.S(14), Theme.S(6), 0, 0),
    };
    private readonly CancellationTokenSource _cts = new();

    private readonly Panel _header = new() { Dock = DockStyle.Top, Height = Theme.S(86), BackColor = Theme.Back };
    private readonly FlowLayoutPanel _bar = new()
    {
        Dock = DockStyle.Top, Height = Theme.S(40), BackColor = Theme.Back, WrapContents = false, Padding = new Padding(Theme.S(12), Theme.S(6), 0, 0),
    };
    private readonly Panel _scroller = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Back };
    private readonly Panel _canvas = new() { Location = Point.Empty, BackColor = Theme.Back };
    private readonly DateTimePicker _day = new() { Format = DateTimePickerFormat.Short, Width = Theme.S(120), Font = Theme.UiFont, Margin = new Padding(0, Theme.S(2), Theme.S(6), 0) };
    private readonly Label _summary = new()
    {
        AutoSize = true, ForeColor = Theme.TextDim, Font = Theme.Small, Margin = new Padding(Theme.S(14), Theme.S(6), 0, 0),
    };
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Font = Theme.Small, ForeColor = Theme.TextDim };
    private readonly LoadBar _loadBar = new() { Dock = DockStyle.Top, Surface = Theme.Back };
    private readonly Panel _loadArea = new() { Dock = DockStyle.Left, Width = Theme.S(184), BackColor = Theme.Back, Padding = new Padding(0, Theme.S(17), Theme.S(14), 0) };

    private static int LabelW => Theme.S(200);
    private static int HeadH => Theme.S(42);
    private static int LaneH => Theme.S(108); // las tarjetas arriba y, debajo, el carril de las flechas de vuelta

    // ancho de cada columna de estado: se reparte el lugar disponible, sin pasar de un mínimo y un máximo compactos
    private int _colW = Theme.S(128);
    private int ColW => _colW;

    // tarjetas dibujadas en pantalla, para mostrar quiénes imputaron al pasar el mouse
    private readonly List<(Rectangle Rect, string Text)> _hits = new();
    private readonly ToolTip _tip = new() { InitialDelay = 250, ShowAlways = true };
    private string _tipText = "";
    private readonly Panel _head = new() { Dock = DockStyle.Top, Height = Theme.S(42), BackColor = Theme.Back };

    public HoursBoardDialog(IssueRepository repo, AppConfig cfg, string title, string about, IEnumerable<(int Id, List<TimeEntry> Entries)> tickets)
    {
        _repo = repo;
        _cfg = cfg;
        _title = title;
        _about = about;
        _input = tickets.ToList();

        Text = "Tablero de estados — " + title;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Font = Theme.UiFont;
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Min(Theme.S(1240), work.Width - Theme.S(30)), Math.Min(Theme.S(660), work.Height - Theme.S(50)));
        MinimumSize = new Size(Math.Min(Theme.S(820), work.Width), Math.Min(Theme.S(460), work.Height));

        Buffered(_header);
        Buffered(_head);
        Buffered(_canvas);
        _header.Paint += PaintHeader;
        _head.Paint += (_, e) => PaintHead(e.Graphics);
        _canvas.Paint += (_, e) => PaintBoard(e.Graphics);
        _canvas.LocationChanged += (_, _) => _head.Invalidate();   // al desplazar de costado, los títulos siguen a las columnas
        _canvas.MouseMove += (_, e) => ShowPeople(e.Location);
        _canvas.MouseLeave += (_, _) => ShowPeople(new Point(-1, -1));
        _scroller.Resize += (_, _) => { if (_lanes.Count > 0) Relayout(); };

        var previous = DarkControls.Button("◀");
        var next = DarkControls.Button("▶");
        var today = DarkControls.Button("Hoy");
        previous.Margin = new Padding(0, 0, Theme.S(6), 0);
        next.Margin = new Padding(Theme.S(0), 0, Theme.S(6), 0);
        previous.Click += (_, _) => Step(-1);
        next.Click += (_, _) => Step(1);
        today.Click += (_, _) => SetDay(DateTime.Today);
        _day.ValueChanged += (_, _) => Recompute();
        var label = DarkControls.Label("Ver el día:", Theme.Small, Theme.TextDim);
        label.Margin = new Padding(0, Theme.S(8), Theme.S(8), 0);
        _hideEmpty.Checked = cfg.BoardHideEmpty;
        _hideEmpty.CheckedChanged += (_, _) =>
        {
            _cfg.BoardHideEmpty = _hideEmpty.Checked;
            _cfg.Save();
            Recompute();
        };
        new ToolTip().SetToolTip(_hideEmpty, "Sin las tarjetas de los estados donde no se imputaron horas: las flechas pasan directo al siguiente estado con horas");
        _bar.Controls.AddRange(new Control[] { label, previous, _day, next, today, _hideEmpty, _summary });
        new ToolTip().SetToolTip(_day, "Día en que se quiere ver el tablero: dónde estaba cada ticket y qué horas se imputaron");

        _scroller.Controls.Add(_canvas);

        var close = DarkControls.Button("Cerrar", primary: true);
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Padding = new Padding(0, Theme.S(7), 0, 0) };
        buttons.Controls.Add(close);
        var footer = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(46), BackColor = Theme.Back, Padding = new Padding(Theme.S(14), 0, Theme.S(6), 0) };
        _loadBar.Height = Theme.S(12);
        _loadArea.Controls.Add(_loadBar);
        footer.Controls.Add(_status);
        footer.Controls.Add(_loadArea);
        footer.Controls.Add(buttons);

        Controls.Add(_scroller);
        Controls.Add(_head); // la fila de estados queda fija arriba
        Controls.Add(_bar);
        Controls.Add(_header);
        Controls.Add(footer);
        FormClosed += (_, _) => _cts.Cancel();
        SetBarEnabled(false);
    }

    private static void Buffered(Control control)
        => typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(control, true);

    private void SetBarEnabled(bool on)
    {
        foreach (Control c in _bar.Controls) c.Enabled = on;
    }

    // ── lectura ────────────────────────────────────────────────────────────

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loadBar.SetIndeterminate();
        _status.Text = $"Leyendo el histórico de {_input.Count} {(_input.Count == 1 ? "ticket" : "tickets")}…";
        int done = 0, failed = 0;
        using var gate = new SemaphoreSlim(4);
        try
        {
            var tasks = _input.Select(async item =>
            {
                await gate.WaitAsync(_cts.Token);
                try
                {
                    return (Issue: (Issue?)await _repo.GetDetailAsync(item.Id, _cts.Token), item.Entries);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    return (Issue: (Issue?)null, item.Entries);
                }
                finally
                {
                    gate.Release();
                    _loadBar.SetProgress(++done, _input.Count);
                }
            }).ToList();
            var loaded = await Task.WhenAll(tasks);
            if (IsDisposed) return;
            foreach (var (issue, entries) in loaded.Where(l => l.Issue != null).OrderBy(l => l.Issue!.Id))
                _lanes.Add(new Lane(issue!, BuildPeriods(issue!, entries), entries));
            var used = _lanes.SelectMany(l => l.Periods).Select(p => p.Status).Where(s => s.Length > 0).Distinct().ToList();
            var order = _repo.Statuses.Values.Select(s => s.Name).ToList();
            _allColumns = order.Where(used.Contains).Concat(used.Except(order)).ToList();
            _columns = _allColumns.ToList();

            if (_lanes.Count > 0)
            {
                var first = _lanes.Min(l => l.Periods[0].From.Date);
                _day.MinDate = first > DateTime.Today ? DateTime.Today : first;
                _day.MaxDate = DateTime.Today;
            }
            _day.Value = DateTime.Today;
            SetBarEnabled(_lanes.Count > 0);
            Relayout();
            Recompute();
            _status.ForeColor = failed > 0 ? Theme.Down : Theme.TextDim;
            _status.Text = failed > 0
                ? $"No se pudo leer el histórico de {failed} de {_input.Count} tickets: no aparecen en el tablero."
                : "Cada fila es un ticket: las tarjetas son los estados por los que pasó (entrada, días y horas cargadas ahí) y las flechas, su recorrido. "
                  + "Borde blanco: dónde estaba ese día · punteada: todavía no había llegado.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _status.ForeColor = Theme.Down;
            _status.Text = "No se pudo armar el tablero: " + (ex is HttpRequestException ? "sin conexión con Redmine (¿VPN?)." : ex.Message);
        }
        finally
        {
            if (!IsDisposed) _loadArea.Visible = false;
        }
    }

    /// <summary>Los estados por los que pasó el ticket, según su histórico, con las horas cargadas mientras estuvo en cada uno.</summary>
    private List<Period> BuildPeriods(Issue issue, List<TimeEntry> entries)
    {
        var changes = (issue.Journals ?? new()).OrderBy(j => j.CreatedOn).ThenBy(j => j.Id)
            .SelectMany(j => j.Details.Where(d => d.Property == "attr" && d.Name == "status_id").Select(d => (At: j.CreatedOn.ToLocalTime(), d.OldValue, d.NewValue)))
            .ToList();
        var steps = new List<(string Status, DateTime From)>();
        var created = issue.CreatedOn == default ? DateTime.Today : issue.CreatedOn.ToLocalTime();
        if (changes.Count == 0) steps.Add((issue.StatusName, created));
        else
        {
            steps.Add((_repo.StatusName(changes[0].OldValue), created));
            steps.AddRange(changes.Select(c => (_repo.StatusName(c.NewValue), c.At)));
        }

        var periods = new List<Period>();
        for (int i = 0; i < steps.Count; i++)
        {
            bool last = i == steps.Count - 1;
            var from = steps[i].From;
            var to = last ? DateTime.Now : steps[i + 1].From;
            var inside = entries.Where(e =>
            {
                var moment = e.CreatedOn.ToLocalTime() + SameSave;
                return (i == 0 || moment >= from) && (last || moment < to);
            }).ToList();
            // quiénes cargaron horas mientras estuvo en este estado (cualquier persona, no solo yo)
            var people = inside.GroupBy(e => e.User?.Name ?? "?").Select(g => (g.Key, Math.Round(g.Sum(e => e.Hours), 2)))
                .OrderByDescending(p => p.Item2).ToList();
            periods.Add(new Period(steps[i].Status, from, to, Math.Round(inside.Sum(e => e.Hours), 2), last, people));
        }
        return periods;
    }

    // ── el día elegido ─────────────────────────────────────────────────────

    private void SetDay(DateTime day)
    {
        if (day < _day.MinDate) day = _day.MinDate;
        if (day > _day.MaxDate) day = _day.MaxDate;
        _day.Value = day;
    }

    private void Step(int days) => SetDay(_day.Value.Date.AddDays(days));

    private DateTime EndOfDay => _day.Value.Date.AddDays(1).AddTicks(-1);

    /// <summary>Dónde estaba el ticket al final del día elegido (si ya existía).</summary>
    private Period? PositionAt(Lane lane) => lane.Periods.LastOrDefault(p => p.From <= EndOfDay);

    /// <summary>
    /// Con "ocultar estados sin horas", la tarjeta de un estado se muestra si se imputaron horas ahí o si es donde estaba el
    /// ticket el día elegido; las columnas que quedan sin ninguna tarjeta también se van.
    /// </summary>
    private bool CellShown(Lane lane, string status, Period? here)
        => !_hideEmpty.Checked || here?.Status == status || lane.Periods.Where(p => p.Status == status).Sum(p => p.Hours) > 0;

    private void ApplyColumns()
    {
        _columns = _hideEmpty.Checked
            ? _allColumns.Where(c => _lanes.Any(l => l.Periods.Any(p => p.Status == c) && CellShown(l, c, PositionAt(l)))).ToList()
            : _allColumns.ToList();
        Relayout();
    }

    private void Recompute()
    {
        ApplyColumns();
        _canvas.Invalidate();
        _head.Invalidate();
        if (_lanes.Count == 0)
        {
            _summary.Text = "";
            return;
        }
        var day = _day.Value.Date;
        int moved = _lanes.Sum(l => l.Periods.Skip(1).Count(p => p.From.Date == day));
        double hours = _lanes.Sum(l => l.Entries.Where(e => e.SpentOn.Date == day).Sum(e => e.Hours));
        int existing = _lanes.Count(l => PositionAt(l) != null);
        _summary.Text = $"{existing} {(existing == 1 ? "ticket" : "tickets")} · {moved} {(moved == 1 ? "cambió" : "cambiaron")} de estado ese día · "
                        + $"{hours.ToString("0.##", CultureInfo.CurrentCulture)} h imputadas ese día";
    }

    // ── dibujo ─────────────────────────────────────────────────────────────

    private void Relayout()
    {
        int room = _scroller.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - LabelW - Theme.S(10);
        _colW = Math.Clamp(room / Math.Max(1, _columns.Count), Theme.S(118), Theme.S(160));
        _canvas.Size = new Size(LabelW + _columns.Count * ColW + Theme.S(10), _lanes.Count * LaneH + Theme.S(10));
        _canvas.Invalidate();
        _head.Invalidate();
    }

    private void PaintHeader(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new Rectangle(Theme.S(12), Theme.S(10), _header.Width - Theme.S(24), Theme.S(66));
        // el mismo color de fondo que se eligió para la tarjeta del ticket
        Color? custom = HeaderColors.Parse(_cfg.HeaderColor);
        var ink = custom is { } chosen ? HeaderColors.TextOn(chosen) : Theme.TextMain;
        var dim = custom is { } under ? Theme.Mix(ink, 215, under) : Theme.TextDim;
        if (custom is { } fill) Theme.FillRound(g, card, 8, fill, Theme.Mix(ink, 70, fill), 1.4f);
        else Theme.FillRound(g, card, 8, Theme.Mix(Theme.AccentSoft, 28, Theme.Panel), Theme.Mix(Theme.AccentSoft, 210, Theme.Back), 1.4f);
        float x = card.X + Theme.S(12), y = card.Y + Theme.S(9);
        x += Theme.DrawBadge(g, "TABLERO DE ESTADOS", Theme.Caption, Theme.AccentSoft, x, y).Width + 6;
        TextRenderer.DrawText(g, _about, Theme.Small, new Rectangle((int)x + 4, (int)y, card.Right - (int)x - Theme.S(14), Theme.S(19)), dim, Line);
        TextRenderer.DrawText(g, _title, Theme.Title, new Rectangle(card.X + Theme.S(9), card.Y + Theme.S(33), card.Width - Theme.S(18), Theme.S(28)), ink, Line);
    }

    private const TextFormatFlags Line = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;

    private Rectangle CardRect(int lane, int column)
        => new(LabelW + column * ColW + Theme.S(12), lane * LaneH + Theme.S(2) + Theme.S(9), ColW - Theme.S(24), Theme.S(60));

    private void PaintBoard(Graphics g)
    {
        g.Clear(Theme.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_lanes.Count == 0)
        {
            TextRenderer.DrawText(g, _loadArea.Visible ? "Leyendo…" : "No hay tickets para mostrar", Theme.UiFont, new Rectangle(0, Theme.S(40), _scroller.Width, Theme.S(30)),
                Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine);
            return;
        }
        var eod = EndOfDay;
        var day = _day.Value.Date;
        int width = LabelW + _columns.Count * ColW;

        _hits.Clear();

        for (int r = 0; r < _lanes.Count; r++)
        {
            var lane = _lanes[r];
            int top = r * LaneH;
            var laneRect = new Rectangle(Theme.S(4), top + Theme.S(2), width - Theme.S(8), LaneH - Theme.S(4));
            Theme.FillRound(g, laneRect, Theme.S(8), Theme.Panel, Theme.Border);
            // columnas bien separadas: franjas alternadas y una línea entre cada una
            using (var path = Theme.RoundRect(laneRect, Theme.S(8)))
            {
                var saved = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                using (var stripe = new SolidBrush(Theme.Mix(Theme.Control, 90, Theme.Panel)))
                    for (int c = 1; c < _columns.Count; c += 2)
                        g.FillRectangle(stripe, LabelW + c * ColW, laneRect.Y, ColW, laneRect.Height);
                using (var line = new Pen(Theme.Line, 1f))
                    for (int c = 0; c <= _columns.Count; c++)
                        g.DrawLine(line, LabelW + c * ColW, laneRect.Y, LabelW + c * ColW, laneRect.Bottom);
                g.Restore(saved);
            }
            using (var edge = new Pen(Theme.Border, 1f)) g.DrawPath(edge, Theme.RoundRect(laneRect, Theme.S(8)));
            PaintLaneLabel(g, lane, top, day);

            // por columna: las visitas del ticket a ese estado
            var visits = _columns.Select(col => lane.Periods.Where(p => p.Status == col).ToList()).ToList();
            var here = PositionAt(lane);

            // recorrido: flechas entre un estado y el siguiente (debajo de las tarjetas); si pasó varias veces por la misma, se cuenta (×2, ×3…)
            var steps = lane.Periods.Where(p => _columns.Contains(p.Status) && CellShown(lane, p.Status, here)).Select(p => _columns.IndexOf(p.Status)).ToList();
            var edges = new List<(int From, int To, int Count)>();
            for (int i = 0; i + 1 < steps.Count; i++)
            {
                int a = steps[i], b = steps[i + 1];
                if (a == b) continue;
                int k = edges.FindIndex(e => e.From == a && e.To == b);
                if (k < 0) edges.Add((a, b, 1));
                else edges[k] = (a, b, edges[k].Count + 1);
            }
            var counts = new List<(int Count, Point Center)>();
            int returns = 0;
            using (var pen = new Pen(Theme.Mix(Theme.TextDim, 190, Theme.Panel), 1.8f) { CustomEndCap = new AdjustableArrowCap(3.5f, 4.5f) })
            using (var back = new Pen(Theme.Mix(Theme.TextDim, 150, Theme.Panel), 1.7f) { CustomEndCap = new AdjustableArrowCap(3.5f, 4.5f) }) // las curvas, un poco más suaves
                foreach (var (a, b, count) in edges)
                {
                    var from = CardRect(r, a);
                    var to = CardRect(r, b);
                    if (b > a)
                    {
                        int y = from.Y + from.Height / 2;
                        g.DrawLine(pen, from.Right + 1, y, to.X - 2, to.Y + to.Height / 2);
                        if (count > 1) counts.Add((count, new Point(to.X - Theme.S(12), y - Theme.S(11)))); // sobre la flecha, pegada a su destino
                    }
                    else
                    {
                        // vuelta atrás (se reabrió): una curva por debajo de las tarjetas, con lugar de sobra hasta el borde de la fila
                        int dip = Theme.S(18) + (returns++ % 2) * Theme.S(7);
                        var p1 = new Point(from.X + from.Width / 2, from.Bottom + 1);
                        var p2 = new Point(to.X + to.Width / 2, to.Bottom + 2);
                        g.DrawBezier(back, p1, new Point(p1.X, p1.Y + dip), new Point(p2.X, p2.Y + dip), p2);
                        // el punto medio de la curva es (p1 + 3·c1 + 3·c2 + p2) / 8: el contador va justo debajo
                        if (count > 1) counts.Add((count, new Point((p1.X + p2.X) / 2, (p1.Y + p2.Y) / 2 + dip * 3 / 4 + Theme.S(9))));
                    }
                }

            for (int c = 0; c < _columns.Count; c++)
                if (visits[c].Count > 0 && CellShown(lane, _columns[c], here))
                {
                    var rect = CardRect(r, c);
                    PaintCard(g, rect, _columns[c], visits[c], here, eod, lane.Issue.IsClosed);
                    _hits.Add((rect, PeopleText(lane.Issue, _columns[c], visits[c])));
                }
            foreach (var (count, center) in counts) PaintCount(g, count, center);
        }
    }

    /// <summary>Cuántas veces pasó por esa flecha (solo si fue más de una).</summary>
    private static void PaintCount(Graphics g, int count, Point center)
    {
        var text = "×" + count;
        var size = TextRenderer.MeasureText(text, Theme.SmallBold, Size.Empty, TextFormatFlags.NoPadding);
        var rect = new Rectangle(center.X - size.Width / 2 - Theme.S(4), center.Y - size.Height / 2 - Theme.S(1), size.Width + Theme.S(8), size.Height + Theme.S(2));
        Theme.FillRound(g, rect, Theme.S(5), Theme.Panel, Theme.Border);
        TextRenderer.DrawText(g, text, Theme.SmallBold, rect, Theme.TextMain,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }

    private void PaintLaneLabel(Graphics g, Lane lane, int top, DateTime day)
    {
        var issue = lane.Issue;
        int x = Theme.S(14), w = LabelW - Theme.S(22);
        TextRenderer.DrawText(g, "#" + issue.Id, Theme.Bold, new Rectangle(x, top + Theme.S(7), Theme.S(60), Theme.S(18)), Theme.AccentSoft, Line | TextFormatFlags.NoPadding);
        var who = issue.AssignedTo?.Name ?? "sin asignar";
        int idW = TextRenderer.MeasureText("#" + issue.Id, Theme.Bold, Size.Empty, TextFormatFlags.NoPadding).Width + Theme.S(8);
        TextRenderer.DrawText(g, who, Theme.Tiny, new Rectangle(x + idW, top + Theme.S(8), w - idW, Theme.S(16)), Theme.TextDim, Line | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, issue.Subject, Theme.Small, new Rectangle(x, top + Theme.S(27), w, Theme.S(32)), Theme.TextMain,
            TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        double hours = lane.Entries.Where(e => e.SpentOn.Date == day).Sum(e => e.Hours);
        if (hours > 0)
            Theme.DrawBadge(g, $"+{hours.ToString("0.##", CultureInfo.CurrentCulture)} h ese día", Theme.Tiny, Theme.Teal, x, top + LaneH - Theme.S(21));
    }

    private void PaintCard(Graphics g, Rectangle r, string status, List<Period> visits, Period? here, DateTime eod, bool closedIssue)
    {
        var color = Theme.StatusColor(status);
        bool isHere = here != null && visits.Contains(here);
        bool future = visits.All(p => p.From > eod);
        var rf = new RectangleF(r.X, r.Y, r.Width, r.Height);
        if (isHere)
            Theme.FillRound(g, rf, Theme.S(7), Theme.Mix(color, 95, Theme.Panel), Theme.Highlight, 2.6f);
        else if (future)
        {
            using var path = Theme.RoundRect(rf, Theme.S(7));
            using var pen = new Pen(Theme.Mix(color, 110, Theme.Panel), 1.2f) { DashStyle = DashStyle.Dash };
            g.DrawPath(pen, path);
        }
        else
            Theme.FillRound(g, rf, Theme.S(7), Theme.Mix(color, 42, Theme.Panel), Theme.Mix(color, 150, Theme.Panel), 1.2f);

        var ink = future ? Theme.TextDim : Theme.TextMain;
        var first = visits[0];
        var line1 = first.Open && visits.Count == 1 ? $"desde {first.From:dd/MM}" : $"{first.From:dd/MM} → {first.To:dd/MM}";
        if (visits.Count > 1) line1 = $"desde {first.From:dd/MM}";
        TextRenderer.DrawText(g, line1, Theme.SmallBold, new Rectangle(r.X + Theme.S(9), r.Y + Theme.S(6), r.Width - Theme.S(12) - (visits.Count > 1 ? Theme.S(28) : 0), Theme.S(18)), ink, Line | TextFormatFlags.NoPadding);
        if (visits.Count > 1)
            Theme.DrawBadge(g, $"×{visits.Count}", Theme.Tiny, color, r.Right - Theme.S(8), r.Y + Theme.S(6), alignRight: true);

        double hours = visits.Sum(p => p.Hours);
        // el último tramo de un ticket cerrado no tiene días que contar
        double days = visits.Where(p => !(p.Open && closedIssue)).Sum(p => (p.To - p.From).TotalDays);
        var parts = new List<string>();
        if (!(visits.Count == 1 && visits[0].Open && closedIssue)) parts.Add($"{Math.Max(0, Math.Round(days)):0} d");
        parts.Add($"{hours.ToString("0.##", CultureInfo.CurrentCulture)} h");
        TextRenderer.DrawText(g, string.Join(" · ", parts), Theme.Small, new Rectangle(r.X + Theme.S(9), r.Y + Theme.S(25), r.Width - Theme.S(14), Theme.S(18)),
            future ? Theme.TextDim : Theme.Text, Line | TextFormatFlags.NoPadding);
        // quiénes imputaron horas en este estado (el detalle, al pasar el mouse)
        var people = visits.SelectMany(p => p.People).GroupBy(x => x.Name).Select(g => (Name: g.Key, Hours: g.Sum(x => x.Hours))).OrderByDescending(x => x.Hours).ToList();
        int size = Theme.S(17), px = r.X + Theme.S(9), py = r.Y + Theme.S(41);
        for (int i = 0; i < Math.Min(4, people.Count); i++)
        {
            var avatar = new Rectangle(px + i * (size - Theme.S(3)), py, size, size);
            using (var b = new SolidBrush(Theme.Mix(Theme.GroupColor(people[i].Name), 170, Theme.Back))) g.FillEllipse(b, avatar);
            using (var ring = new Pen(isHere ? Theme.Mix(color, 95, Theme.Panel) : Theme.Mix(color, 42, Theme.Panel), 1.5f)) g.DrawEllipse(ring, avatar);
            TextRenderer.DrawText(g, Theme.Initials(people[i].Name), Theme.Tiny, avatar, Theme.TextMain,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        if (people.Count > 4)
            TextRenderer.DrawText(g, $"+{people.Count - 4}", Theme.Tiny, new Rectangle(px + 4 * (size - Theme.S(3)) + Theme.S(4), py, Theme.S(26), size), Theme.TextDim,
                Line | TextFormatFlags.NoPadding);
    }

    /// <summary>Fila fija de estados: acompaña a las columnas al desplazar de costado y no se mueve al bajar.</summary>
    private void PaintHead(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Back);
        if (_lanes.Count == 0) return;
        int offset = _scroller.AutoScrollPosition.X; // cero o negativo
        TextRenderer.DrawText(g, "TICKET", Theme.Caption, new Rectangle(offset + Theme.S(14), 0, LabelW - Theme.S(20), HeadH), Theme.TextDim, Line);
        using (var line = new Pen(Theme.Line, 1f))
            for (int c = 0; c <= _columns.Count; c++)
                g.DrawLine(line, offset + LabelW + c * ColW, Theme.S(6), offset + LabelW + c * ColW, HeadH - Theme.S(6));
        for (int c = 0; c < _columns.Count; c++)
        {
            var color = Theme.StatusColor(_columns[c]);
            var head = new Rectangle(offset + LabelW + c * ColW + Theme.S(6), Theme.S(5), ColW - Theme.S(12), HeadH - Theme.S(10));
            Theme.FillRound(g, head, Theme.S(6), Theme.Mix(color, 40, Theme.Panel), Theme.Mix(color, 140, Theme.Panel));
            // cuántos tickets estaban en ese estado el día elegido
            int count = _lanes.Count(l => PositionAt(l)?.Status == _columns[c]);
            var counter = count.ToString();
            int cw = TextRenderer.MeasureText(counter, Theme.SmallBold, Size.Empty, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(g, _columns[c], Theme.SmallBold, new Rectangle(head.X + Theme.S(7), head.Y, head.Width - cw - Theme.S(18), head.Height), Theme.Strong(color), Line | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, counter, Theme.SmallBold, new Rectangle(head.Right - cw - Theme.S(7), head.Y, cw + 2, head.Height),
                count > 0 ? Theme.Strong(color) : Theme.TextDim, Line | TextFormatFlags.NoPadding);
        }
        using var under = new Pen(Theme.Border, 1f);
        g.DrawLine(under, 0, HeadH - 1, _head.Width, HeadH - 1);
    }

    private static string PeopleText(Issue issue, string status, List<Period> visits)
    {
        var lines = new List<string> { $"#{issue.Id} · {status}" };
        foreach (var p in visits)
            lines.Add($"{p.From:dd/MM/yyyy} → {(p.Open ? "hoy" : p.To.ToString("dd/MM/yyyy"))}");
        var people = visits.SelectMany(p => p.People).GroupBy(x => x.Name).Select(g => (Name: g.Key, Hours: g.Sum(x => x.Hours))).OrderByDescending(x => x.Hours).ToList();
        lines.Add(people.Count == 0 ? "Sin horas imputadas en este estado" : "Horas imputadas en este estado:");
        lines.AddRange(people.Select(x => $"  {x.Name}: {x.Hours.ToString("0.##", CultureInfo.CurrentCulture)} h"));
        return string.Join("\n", lines);
    }

    private void ShowPeople(Point at)
    {
        var hit = _hits.FirstOrDefault(h => h.Rect.Contains(at));
        var text = hit.Text ?? "";
        if (text == _tipText) return;
        _tipText = text;
        _tip.SetToolTip(_canvas, text.Length > 0 ? text : null);
    }
}
