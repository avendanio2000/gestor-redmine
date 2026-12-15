using System.Data;
using System.Drawing.Drawing2D;
using RedmineGestor.Models;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Horas de los tickets que cuelgan de un nodo del árbol: una fila por ticket con su total, los datos de la última
/// carga, quiénes imputaron y en qué actividades. Doble clic en una fila abre el detalle de ese ticket.
/// </summary>
public sealed class GroupHoursDialog : HoursDialog
{
    private sealed record Share(string Name, double Total);
    private sealed record Info(TicketHours Data, List<Share> People, List<Share> Activities);

    private readonly IssueRepository _repo;
    private readonly HoursScope _scope;
    private readonly string _redmineUrl;
    private readonly Dictionary<int, Info> _tickets = new();
    private readonly Canvas _header = new() { Dock = DockStyle.Top, Height = Theme.S(180), BackColor = Theme.Back };

    // totales del encabezado; sin leer todavía ("…") o con error ("-")
    private bool _ready;
    private string _unknown = "…";
    private double _total;
    private int _withHours;
    private int _failed;
    private (TimeEntry Entry, int IssueId)? _last;
    private List<(string Name, double Total)> _people = new();
    private bool _opening;

    public GroupHoursDialog(IssueRepository repo, AppConfig cfg, HoursScope scope, string redmineUrl)
        : base(cfg, $"Horas del nodo — {scope.Title}", new Size(1360, 700), new Size(1000, 520))
    {
        _repo = repo;
        _scope = scope;
        _redmineUrl = redmineUrl;

        AddCommonData();
        Table.Columns.Add("Ticket", typeof(int));
        Table.Columns.Add("Asunto", typeof(string));
        Table.Columns.Add("Imputaron", typeof(string));
        Table.Columns.Add("Actividades", typeof(string));
        Grid.Columns.AddRange(TimeColumns());
        Grid.Columns.AddRange(
            DarkControls.Col("TICKET", "Ticket", 72),
            DarkControls.Col("ASUNTO", "Asunto", 220),
            DarkControls.Col("IMPUTARON", "Imputaron", 262),
            DarkControls.Col("ACTIVIDADES", "Actividades", 196));
        Grid.Columns.AddRange(TotalColumns(164));
        ConfigureGrid("horas-nodo", "Asunto", 220);
        Grid.CellDoubleClick += async (_, e) =>
        {
            if (e.RowIndex >= 0 && IdOf(Grid.Rows[e.RowIndex]) is int id) await OpenTicketAsync(id);
        };
        Grid.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || ChosenId is not int id) return;
            e.Handled = true;
            await OpenTicketAsync(id);
        };
        Grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || IdOf(Grid.Rows[e.RowIndex]) is not int id || !_tickets.TryGetValue(id, out var info)) return;
            var shares = Grid.Columns[e.ColumnIndex].Name switch { "Imputaron" => info.People, "Actividades" => info.Activities, _ => null };
            if (shares != null) e.ToolTipText = string.Join("\n", shares.Select(s => $"{s.Name}: {Hours(s.Total)}"));
        };

        _header.Paint += PaintHeader;
        var open = DarkControls.Button("Abrir en Redmine ↗");
        open.Click += (_, _) => { if (ChosenId is int id) DarkControls.Shell($"{_redmineUrl}/time_entries?set_filter=1&issue_id={id}"); };
        var detail = DarkControls.Button("Ver horas del ticket");
        detail.Click += async (_, _) => { if (ChosenId is int id) await OpenTicketAsync(id); };
        var board = DarkControls.Button("Tablero de estados");
        board.Click += (_, _) => OpenBoard();
        new ToolTip().SetToolTip(board, "Los estados por los que pasó cada ticket del nodo, como un tablero scrum");
        Compose(_header, null, Array.Empty<CheckBox>(), new[] { board, detail, open });
    }

    protected override async Task LoadAsync()
    {
        Cts?.Cancel();
        var cts = new CancellationTokenSource();
        Cts = cts;
        int count = _scope.Issues.Count;
        Status.ForeColor = Theme.TextDim;
        Status.Text = $"Leyendo las horas de {count} tickets…";
        ShowLoadBar();
        var progress = new Progress<int>(done =>
        {
            if (cts.IsCancellationRequested || IsDisposed || _ready) return;
            LoadStep(done, count);
            Status.Text = $"Leyendo las horas: {done} de {count} tickets…";
        });
        try
        {
            var tickets = await _repo.GetTicketHoursAsync(_scope.Issues, progress, cts.Token);
            if (cts.IsCancellationRequested || IsDisposed) return;
            Fill(tickets);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested || IsDisposed) return;
            _ready = false;
            _unknown = "-";
            _header.Invalidate();
            Status.ForeColor = Theme.Down;
            Status.Text = "No se pudieron leer las horas: " + ErrorText(ex);
        }
        finally
        {
            if (Cts == cts && !IsDisposed) HideLoadBar();
        }
    }

    private static List<Share> Shares(IEnumerable<TimeEntry> entries, Func<TimeEntry, string?> by)
        => entries.GroupBy(e => by(e) ?? "?").Select(g => new Share(g.Key, g.Sum(e => e.Hours)))
            .OrderByDescending(s => s.Total).ThenBy(s => s.Name).ToList();

    private void Fill(List<TicketHours> tickets)
    {
        var loaded = tickets.Where(t => t.Entries.Count > 0)
            .Select(t => (Ticket: t, Last: TimeSheet.LastLoaded(t.Entries)))
            .OrderBy(t => t.Last.SpentOn).ThenBy(t => t.Last.CreatedOn).ThenBy(t => t.Last.Id)
            .ToList();
        var all = tickets.SelectMany(t => t.Entries).ToList();
        _ready = true;
        _withHours = loaded.Count;
        _total = Math.Round(all.Sum(e => e.Hours), 2);
        _last = loaded.Count == 0 ? null
            : loaded.OrderBy(t => t.Last.CreatedOn).Select(t => ((TimeEntry, int)?)(t.Last, t.Ticket.Issue.Id)).Last();
        _people = Shares(all, e => e.User?.Name).Select(s => (s.Name, s.Total)).ToList();

        Refill(() =>
        {
            _tickets.Clear();
            foreach (var t in tickets)
                _tickets[t.Issue.Id] = new Info(t, Shares(t.Entries, e => e.User?.Name), Shares(t.Entries, e => e.Activity?.Name));

            // primero los que tienen horas, acumulando en el orden de su última carga; al final los que no tienen
            double sum = 0;
            for (int i = 0; i < loaded.Count; i++)
            {
                var (ticket, last) = loaded[i];
                double hours = Math.Round(ticket.Entries.Sum(e => e.Hours), 2);
                sum = Math.Round(sum + hours, 2);
                var row = NewRow(ticket.Issue, i);
                SetTime(row, last);
                row["Imputaron"] = string.Join(", ", _tickets[ticket.Issue.Id].People.Select(p => p.Name));
                row["Actividades"] = string.Join(", ", _tickets[ticket.Issue.Id].Activities.Select(a => a.Name));
                row["Horas"] = hours;
                row["Acumuladas"] = sum;
                row["Estado"] = ticket.StatusAtLast;
                row["EstadoActual"] = ticket.Issue.StatusName;
                Table.Rows.Add(row);
            }
            foreach (var t in tickets.Where(t => t.Entries.Count == 0))
                Table.Rows.Add(NewRow(t.Issue, t.Issue.Id - 1_000_000_000));
        });
        _header.Invalidate();

        int failed = _failed = tickets.Count(t => t.Failed);
        Status.ForeColor = failed > 0 ? Theme.Down : Theme.TextDim;
        if (failed > 0) Status.Text = $"No se pudieron leer las horas de {failed} de {tickets.Count} tickets.";
        else ShowLegend();
    }

    private DataRow NewRow(Issue issue, int order)
    {
        var row = Table.NewRow();
        row["Id"] = issue.Id;
        row["Orden"] = order;
        row["Ticket"] = issue.Id;
        row["Asunto"] = issue.Subject.Trim().ToUpperInvariant();
        row["Dia"] = "";
        row["Imputaron"] = "";
        row["Actividades"] = "";
        row["Estado"] = "";
        row["EstadoActual"] = issue.StatusName;
        return row;
    }

    private void ShowLegend()
        => Status.Text = "Doble clic en una fila: sus imputaciones · fecha, hora y estado son de la última carga"
                         + (ShowsLoadedColumn ? " · en naranja, cargada otro día." : ".");

    protected override void OnLoadedColumnChanged()
    {
        if (_ready) ShowLegend();
    }

    /// <summary>Tablero de estados de todos los tickets del nodo.</summary>
    private void OpenBoard()
    {
        if (!_ready || _tickets.Count == 0) return;
        using var dialog = new HoursBoardDialog(_repo, Cfg, _scope.Title, $"{_tickets.Count} tickets debajo de este nodo",
            _tickets.Values.Select(t => (t.Data.Issue.Id, t.Data.Entries)));
        dialog.ShowDialog(this);
    }

    private async Task OpenTicketAsync(int id)
    {
        if (_opening) return;
        _opening = true;
        UseWaitCursor = true;
        ShowLoadBar();
        try
        {
            var issue = await _repo.GetDetailAsync(id, Cts?.Token ?? default);
            if (IsDisposed) return;
            UseWaitCursor = false;
            HideLoadBar();
            using var dialog = new TimeEntriesDialog(_repo, Cfg, issue, _redmineUrl);
            dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            Status.ForeColor = Theme.Down;
            Status.Text = $"No se pudo abrir el #{id}: " + ErrorText(ex);
        }
        finally
        {
            _opening = false;
            if (!IsDisposed)
            {
                UseWaitCursor = false;
                HideLoadBar();
            }
        }
    }

    // ── grilla ─────────────────────────────────────────────────────────────

    protected override (double Total, double? Limit) BarScale => (_total, null);

    protected override bool Paints(string column) => column is "Imputaron" or "Actividades" or "Ticket" || base.Paints(column);

    protected override bool AlwaysFitted(string column) => column is "Asunto" or "Imputaron" or "Actividades";

    // al desplazarse de costado quedan a la vista la fecha, la hora, el día y el ticket
    protected override string FrozenThrough => "Ticket";

    private static int ChipHeight => Theme.S(18);

    private static int ChipWidth(string text, bool person)
        => TextRenderer.MeasureText(text, Theme.Tiny, Size.Empty, TextFormatFlags.NoPadding).Width + Theme.S(person ? 28 : 14);

    /// <summary>Ubica las etiquetas una al lado de la otra, bajando de renglón cuando no entran.</summary>
    private static (List<Rectangle> Places, int Lines) Flow(IReadOnlyList<Share> shares, bool person, int width)
    {
        var places = new List<Rectangle>();
        int room = Math.Max(Theme.S(30), width - Theme.S(8)), x = 0, line = 0, gap = Theme.S(4);
        foreach (var share in shares)
        {
            int w = Math.Min(room, ChipWidth(share.Name, person));
            if (x > 0 && x + w > room) { x = 0; line++; }
            places.Add(new Rectangle(x, line * (ChipHeight + gap), w, ChipHeight));
            x += w + gap;
        }
        return (places, shares.Count == 0 ? 0 : line + 1);
    }

    private static int BlockHeight(int lines) => lines * (ChipHeight + Theme.S(4)) - Theme.S(4);

    protected override void AfterRowsChanged()
    {
        foreach (DataGridViewRow row in Grid.Rows)
        {
            if (IdOf(row) is not int id || !_tickets.TryGetValue(id, out var info)) continue;
            int lines = Math.Max(Flow(info.People, true, Grid.Columns["Imputaron"]!.Width).Lines,
                                 Flow(info.Activities, false, Grid.Columns["Actividades"]!.Width).Lines);
            int height = Math.Max(Theme.S(31), BlockHeight(lines) + Theme.S(12));
            if (row.Height != height) row.Height = height;
        }
    }

    protected override void PaintContent(string column, DataRowView view, Graphics g, Rectangle cell)
    {
        if (column == "Ticket")
        {
            TextRenderer.DrawText(g, "#" + view["Ticket"], Theme.Bold, new Rectangle(cell.X + Theme.S(4), cell.Y, cell.Width - Theme.S(6), cell.Height), Theme.AccentSoft, InCell);
            return;
        }
        if (column is not ("Imputaron" or "Actividades"))
        {
            base.PaintContent(column, view, g, cell);
            return;
        }
        if (!_tickets.TryGetValue((int)view["Id"], out var info)) return;
        bool person = column == "Imputaron";
        var shares = person ? info.People : info.Activities;
        var (places, lines) = Flow(shares, person, cell.Width);
        int top = cell.Y + (cell.Height - BlockHeight(lines)) / 2;
        for (int i = 0; i < shares.Count; i++)
        {
            var r = places[i];
            r.Offset(cell.X + Theme.S(4), top);
            var name = shares[i].Name;
            var color = Theme.GroupColor(name);
            if (person)
            {
                Theme.FillRound(g, r, r.Height / 2f, Theme.Panel, Theme.Border);
                var avatar = new Rectangle(r.X + Theme.S(2), r.Y + Theme.S(2), r.Height - Theme.S(4), r.Height - Theme.S(4));
                using (var b = new SolidBrush(Theme.Mix(color, 160, Theme.Back))) g.FillEllipse(b, avatar);
                TextRenderer.DrawText(g, name, Theme.Tiny, new Rectangle(r.X + r.Height + Theme.S(2), r.Y, r.Width - r.Height - Theme.S(5), r.Height), Theme.Text,
                    InCell | TextFormatFlags.NoPadding);
            }
            else
            {
                Theme.FillRound(g, r, Theme.S(4), Theme.Mix(color, 38, Theme.Panel), Theme.Mix(color, 130, Theme.Panel));
                TextRenderer.DrawText(g, name, Theme.Tiny, r, Theme.Strong(color), Centered);
            }
        }
    }

    protected override int ContentWidth(DataGridViewRow row, string column)
    {
        if (column == "Ticket") return TextRenderer.MeasureText("#" + IdOf(row), Theme.Bold).Width + Theme.S(14);
        if (column is not ("Imputaron" or "Actividades")) return base.ContentWidth(row, column);
        if (IdOf(row) is not int id || !_tickets.TryGetValue(id, out var info)) return 0;
        // todas las etiquetas en un renglón
        bool person = column == "Imputaron";
        return (person ? info.People : info.Activities).Sum(s => ChipWidth(s.Name, person) + Theme.S(4)) + Theme.S(10);
    }

    // ── encabezado ─────────────────────────────────────────────────────────

    private void PaintHeader(object? sender, PaintEventArgs e) => PaintSummary(e.Graphics, _header.Width);

    protected override string RedmineUrl => _redmineUrl;

    protected override string ExportName => $"Horas {_scope.Title} {DateTime.Now:yyyy-MM-dd}";

    protected override string ExportScope => "fecha, hora y estado son de la última carga de cada ticket";

    // el asunto tiene un tope más corto, para que no empuje demasiado lejos a las columnas que le siguen
    protected override int ExportOneLine(string column) => column switch { "Asunto" => 85, "Imputaron" or "Actividades" => 150, _ => 0 };

    protected override string ExportWarning
        => _failed > 0 ? $"No se pudieron leer las horas de {_failed} de {_scope.Issues.Count} tickets: los totales están incompletos." : "";

    protected override Summary Summarize()
    {
        int count = _scope.Issues.Count;
        var tickets = $"{count} {(count == 1 ? "ticket" : "tickets")}";
        var pending = _ready ? null : _unknown;
        var loaded = _last is { } l ? l.Entry.CreatedOn.ToLocalTime() : (DateTime?)null;
        var tiles = new[]
        {
            new Tile("TICKETS", count.ToString(), pending == null ? $"{_withHours} con horas" : "", Theme.AccentSoft),
            new Tile("HORAS CARGADAS", pending ?? Hours(_total), "", Theme.Teal),
            new Tile("PARTICIPANTES", pending ?? _people.Count.ToString(), "", Theme.Violet),
            new Tile("ÚLTIMA CARGA", pending ?? loaded?.ToString("dd/MM/yyyy") ?? "-", loaded is { } at && _last is { } x ? $"{at:HH:mm} · #{x.IssueId}" : "", Theme.Up),
        };
        return _scope.Parent is { } parent
            ? new Summary(new[] { (parent.TrackerName.ToUpperInvariant(), Theme.TrackerColor(parent.TrackerName)), (parent.StatusName, Theme.StatusColor(parent.StatusName)) },
                $"{tickets} debajo de este nodo en el árbol", $"#{parent.Id} · {parent.Subject}", _scope.Accent, tiles, _people)
            : new Summary(new[] { ("NODO DEL ÁRBOL", _scope.Accent) }, $"{tickets} en este nodo", _scope.Title, _scope.Accent, tiles, _people);
    }
}
