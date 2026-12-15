using System.Data;
using System.Drawing.Drawing2D;
using RedmineGestor.Models;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Horas imputadas a un ticket: una fila por imputación, con el acumulado y el estado que tenía el ticket cuando se
/// cargó. Solo lectura: para cargar o corregir horas se abre Redmine.
/// </summary>
public sealed class TimeEntriesDialog : HoursDialog
{
    private readonly IssueRepository _repo;
    private readonly Issue _issue;
    private readonly string _redmineUrl;
    private readonly Dictionary<int, TimeRow> _rows = new();
    private readonly Canvas _header = new() { Dock = DockStyle.Top, Height = Theme.S(180), BackColor = Theme.Back };
    private readonly Canvas _detail = new()
    {
        Dock = DockStyle.Bottom, Height = Theme.S(140), BackColor = Theme.Back,
        Padding = new Padding(Theme.S(24), Theme.S(46), Theme.S(18), Theme.S(12)),
    };
    private readonly TextBox _text = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.None, BorderStyle = BorderStyle.None,
        BackColor = Theme.Panel, ForeColor = Theme.Text, Font = Theme.UiFont, TabStop = false,
    };
    private readonly CheckBox _subtasks = Option("Incluir subtareas");

    // totales del encabezado; sin cantidad mientras se leen ("…") o si no se pudieron leer ("-")
    private int? _count;
    private string _unknown = "…";
    private double _total;
    private double? _estimated;
    private List<(string Name, double Total)> _people = new();

    public TimeEntriesDialog(IssueRepository repo, AppConfig cfg, Issue issue, string redmineUrl)
        : base(cfg, $"Horas imputadas — #{issue.Id}", new Size(1220, 680), new Size(900, 520))
    {
        _repo = repo;
        _issue = issue;
        _redmineUrl = redmineUrl;

        AddCommonData();
        Table.Columns.Add("Imputo", typeof(string));
        Table.Columns.Add("Ticket", typeof(int));
        Table.Columns.Add("Actividad", typeof(string));
        Table.Columns.Add("Descripcion", typeof(string));
        Grid.Columns.AddRange(TimeColumns());
        Grid.Columns.AddRange(
            DarkControls.Col("IMPUTÓ", "Imputo", 184),
            DarkControls.Col("TICKET", "Ticket", 70),
            DarkControls.Col("ACTIVIDAD", "Actividad", 118),
            DarkControls.Col("DESCRIPCIÓN", "Descripcion", 200));
        Grid.Columns.AddRange(TotalColumns(176));
        Grid.Columns["Ticket"]!.Visible = false;
        ConfigureGrid("horas-ticket", "Descripcion", 140);

        _header.Paint += PaintHeader;
        _detail.Controls.Add(_text);
        _detail.Paint += PaintDetail;
        _text.SizeChanged += (_, _) => FitScroll();

        var open = DarkControls.Button("Abrir en Redmine ↗");
        open.Click += (_, _) => DarkControls.Shell($"{redmineUrl}/time_entries?set_filter=1&issue_id={(_subtasks.Checked ? "~" : "")}{_issue.Id}");
        _subtasks.CheckedChanged += async (_, _) => await LoadAsync();
        var board = DarkControls.Button("Tablero de estados");
        board.Click += (_, _) => OpenBoard();
        new ToolTip().SetToolTip(board, "Los estados por los que pasó el ticket, como un tablero scrum");
        Compose(_header, _detail, new[] { _subtasks }, new[] { board, open });
    }

    protected override async Task LoadAsync()
    {
        Cts?.Cancel();
        var cts = new CancellationTokenSource();
        Cts = cts;
        bool withSubtasks = _subtasks.Checked;
        Status.ForeColor = Theme.TextDim;
        Status.Text = "Leyendo las horas de Redmine…";
        ShowLoadBar();
        try
        {
            var rows = await _repo.GetTimeSheetAsync(_issue.Id, withSubtasks, cts.Token);
            if (cts.IsCancellationRequested || IsDisposed) return;
            Fill(rows, withSubtasks);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested || IsDisposed) return;
            Fill(new List<TimeRow>(), withSubtasks);
            _count = null; // no se sabe cuántas hay
            _unknown = "-";
            _header.Invalidate();
            Status.ForeColor = Theme.Down;
            Status.Text = "No se pudieron leer las horas: " + ErrorText(ex);
        }
        finally
        {
            // si ya empezó otra lectura (se tocó "Incluir subtareas"), la barra sigue por esa
            if (Cts == cts && !IsDisposed) HideLoadBar();
        }
    }

    private void Fill(List<TimeRow> rows, bool withSubtasks)
    {
        _count = rows.Count;
        _total = rows.Count > 0 ? rows[^1].Accumulated : 0;
        var estimated = withSubtasks ? _issue.TotalEstimatedHours ?? _issue.EstimatedHours : _issue.EstimatedHours;
        _estimated = estimated is > 0 ? estimated : null;
        _people = rows.GroupBy(r => r.Entry.User?.Name ?? "?")
            .Select(g => (Name: g.Key, Total: g.Sum(r => r.Entry.Hours)))
            .OrderByDescending(p => p.Total)
            .ToList();

        Grid.Columns["Ticket"]!.Visible = withSubtasks;
        Refill(() =>
        {
            _rows.Clear();
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var e = r.Entry;
                _rows[e.Id] = r;
                var about = !string.IsNullOrWhiteSpace(e.Comments) ? e.Comments : r.Note.Length > 0 ? "Nota: " + r.Note : "";
                var row = Table.NewRow();
                row["Id"] = e.Id;
                row["Orden"] = i;
                SetTime(row, e);
                row["Imputo"] = e.User?.Name ?? "?";
                row["Ticket"] = r.IssueId;
                row["Actividad"] = e.Activity?.Name ?? "";
                row["Descripcion"] = about!.ReplaceLineEndings(" ");
                row["Horas"] = e.Hours;
                row["Acumuladas"] = r.Accumulated;
                row["Estado"] = r.Status;
                row["EstadoActual"] = r.CurrentStatus;
                Table.Rows.Add(row);
            }
        });
        _header.Invalidate();

        Status.ForeColor = Theme.TextDim;
        if (rows.Count > 0) ShowLegend();
        else if (!withSubtasks && _issue.TotalSpentHours > (_issue.SpentHours ?? 0))
            Status.Text = "No hay horas en este ticket: están en sus subtareas (tildá \"Incluir subtareas\").";
        else if (_issue.SpentHours > 0 || _issue.TotalSpentHours > 0)
            Status.Text = "Redmine informa horas pero no devolvió el detalle: puede faltar permiso para verlo.";
        else Status.Text = "Todavía no hay horas imputadas.";
    }

    private void ShowLegend()
        => Status.Text = "Día: el de la fecha imputada · " + (ShowsLoadedColumn ? "en naranja, cargada otro día · " : "")
                         + "el estado es el que tenía el ticket al cargarla.";

    protected override void OnLoadedColumnChanged()
    {
        if (_rows.Count > 0) ShowLegend();
    }

    /// <summary>Tablero de estados del ticket (y de las subtareas con horas, si están incluidas).</summary>
    private void OpenBoard()
    {
        var byTicket = _rows.Values.GroupBy(r => r.IssueId).ToDictionary(g => g.Key, g => g.Select(r => r.Entry).ToList());
        if (!byTicket.ContainsKey(_issue.Id)) byTicket[_issue.Id] = new List<TimeEntry>();
        using var dialog = new HoursBoardDialog(_repo, Cfg, $"#{_issue.Id} {_issue.Subject}",
            _subtasks.Checked ? "ticket y subtareas con horas" : "ticket", byTicket.Select(t => (t.Key, t.Value)));
        dialog.ShowDialog(this);
    }

    private TimeRow? SelectedTimeRow() => ChosenId is int id && _rows.TryGetValue(id, out var r) ? r : null;

    protected override void OnChosenChanged()
    {
        _detail.Invalidate();
        if (SelectedTimeRow() is not { } r)
        {
            _text.Text = "";
            FitScroll();
            return;
        }
        var e = r.Entry;
        var lines = new List<string>
        {
            $"#{r.IssueId} {r.Subject}".Trim(),
            $"Estado en ese momento: {Or(r.Status)} · asignado a: {Or(r.Assignee)}"
                + (e.UpdatedOn - e.CreatedOn > TimeSpan.FromMinutes(1) ? $" · modificada el {e.UpdatedOn.ToLocalTime():dd/MM/yyyy HH:mm}" : ""),
        };
        foreach (var field in e.CustomFields.Where(f => f.RawValues.Count > 0))
            lines.Add($"{field.Name.Trim()}: {string.Join(", ", field.RawValues)}");
        lines.Add("");
        lines.Add("Comentario: " + (string.IsNullOrWhiteSpace(e.Comments) ? "(sin comentario)" : e.Comments.Trim()));
        if (r.Note.Length > 0) lines.Add("Nota cargada en el mismo momento: " + r.Note);
        _text.Text = string.Join("\n", lines).ReplaceLineEndings(Environment.NewLine);
        FitScroll();
    }

    /// <summary>La barra del texto de abajo solo aparece si no entra.</summary>
    private void FitScroll()
    {
        var needed = TextRenderer.MeasureText(_text.Text, _text.Font, new Size(Math.Max(10, _text.Width - Theme.S(6)), int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height;
        var bars = needed > _text.Height ? ScrollBars.Vertical : ScrollBars.None;
        if (_text.ScrollBars != bars) _text.ScrollBars = bars;
    }

    // ── grilla ─────────────────────────────────────────────────────────────

    protected override (double Total, double? Limit) BarScale => (_total, _estimated);

    protected override bool Paints(string column) => column is "Imputo" or "Actividad" || base.Paints(column);

    protected override void PaintContent(string column, DataRowView view, Graphics g, Rectangle cell)
    {
        switch (column)
        {
            case "Imputo":
                var who = (string)view["Imputo"];
                int size = Theme.S(21);
                PaintAvatar(g, who, new Rectangle(cell.X + Theme.S(5), cell.Y + (cell.Height - size) / 2, size, size));
                TextRenderer.DrawText(g, who, Theme.UiFont, new Rectangle(cell.X + size + Theme.S(11), cell.Y, cell.Width - size - Theme.S(13), cell.Height), Theme.Text, InCell);
                break;
            case "Actividad":
                if (view["Actividad"] is string { Length: > 0 } activity) Pill(g, cell, activity, Theme.GroupColor(activity));
                break;
            default:
                base.PaintContent(column, view, g, cell);
                break;
        }
    }

    protected override int ContentWidth(DataGridViewRow row, string column) => column switch
    {
        "Imputo" => TextRenderer.MeasureText(row.Cells[column].FormattedValue?.ToString(), Theme.UiFont).Width + Theme.S(36),
        "Actividad" => PillWidth(row.Cells[column].FormattedValue?.ToString() ?? ""),
        _ => base.ContentWidth(row, column),
    };

    // ── encabezado y detalle ───────────────────────────────────────────────

    private void PaintHeader(object? sender, PaintEventArgs e) => PaintSummary(e.Graphics, _header.Width);

    protected override string RedmineUrl => _redmineUrl;

    protected override string ExportName => $"Horas #{_issue.Id} {DateTime.Now:yyyy-MM-dd}";

    protected override string ExportScope => _subtasks.Checked ? "incluye subtareas" : "";

    protected override (object? Value, XlsxSheet.Style Style, string? Link) ExportCell(string column, DataRowView view, XlsxSheet.Style plain)
        => column == "Actividad" && view["Actividad"] is string { Length: > 0 } activity
            ? (activity, Badge(plain, Theme.GroupColor(activity)), null)
            : base.ExportCell(column, view, plain);

    protected override Summary Summarize()
    {
        var statusColor = Theme.StatusColor(_issue.StatusName);
        var pending = _count == null ? _unknown : null;
        double? balance = _estimated is { } est ? Math.Round(est - _total, 2) : null;
        var tiles = new[]
        {
            new Tile("IMPUTACIONES", pending ?? _count!.Value.ToString(),
                pending == null && _people.Count > 0 ? $"{_people.Count} {(_people.Count == 1 ? "persona" : "personas")}" : "", Theme.AccentSoft),
            new Tile("HORAS CARGADAS", pending ?? Hours(_total), pending == null && _estimated is { } of ? $"{_total / of * 100:0} % de lo estimado" : "",
                Theme.Teal, pending == null && _estimated is { } limit ? _total / limit : null),
            new Tile("HORAS ESTIMADAS", _estimated is { } value ? Hours(value) : "-", _estimated == null ? "sin estimación" : "", Theme.Violet),
            new Tile(balance < 0 ? "EXCEDIDO EN" : "QUEDAN", pending ?? (balance is { } b ? Hours(Math.Abs(b)) : "-"), "",
                balance < 0 ? Theme.Down : balance == null ? Theme.Gray : Theme.Up),
        };
        return new Summary(new[] { (_issue.TrackerName.ToUpperInvariant(), Theme.TrackerColor(_issue.TrackerName)), (_issue.StatusName, statusColor) },
            $"#{_issue.Id} · {_issue.ProjectName}", _issue.Subject, statusColor, tiles, _people);
    }

    private void PaintDetail(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new Rectangle(Theme.S(12), Theme.S(8), _detail.Width - Theme.S(24), _detail.Height - Theme.S(11));
        Theme.FillRound(g, card, 8, Theme.Panel, Theme.Border);
        if (SelectedTimeRow() is not { } r)
        {
            TextRenderer.DrawText(g, "Sin imputación elegida", Theme.Small, card, Theme.TextDim, Line | TextFormatFlags.HorizontalCenter);
            return;
        }
        var entry = r.Entry;
        var who = entry.User?.Name ?? "?";
        int size = Theme.S(22), x = card.X + Theme.S(12), y = card.Y + Theme.S(8);
        PaintAvatar(g, who, new Rectangle(x, y, size, size));
        x += size + Theme.S(8);

        float right = card.Right - Theme.S(10);
        right -= Theme.DrawBadge(g, Hours(entry.Hours), Theme.SmallBold, Theme.Accent, right, y + Theme.S(2), alignRight: true).Width + 6;
        if (entry.Activity?.Name is { Length: > 0 } activity)
            right -= Theme.DrawBadge(g, activity, Theme.Small, Theme.GroupColor(activity), right, y + Theme.S(2), alignRight: true).Width + 6;

        int nameW = TextRenderer.MeasureText(g, who, Theme.Bold, Size.Empty, TextFormatFlags.NoPadding).Width;
        TextRenderer.DrawText(g, who, Theme.Bold, new Rectangle(x, y, nameW + Theme.S(4), size), Theme.TextMain, Line | TextFormatFlags.NoPadding);
        x += nameW + Theme.S(12);
        var loaded = entry.CreatedOn.ToLocalTime();
        TextRenderer.DrawText(g, $"{DayName(entry.SpentOn)} {entry.SpentOn:dd/MM/yyyy} · cargada el {loaded:dd/MM/yyyy} a las {loaded:HH:mm}", Theme.Small,
            new Rectangle(x, y, Math.Max(0, (int)right - x), size), Theme.TextDim, Line);
    }

    private static string Or(string? s) => string.IsNullOrEmpty(s) ? "-" : s;
}
