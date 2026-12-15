using RedmineGestor.Models;

namespace RedmineGestor.Services;

/// <summary>Una imputación de horas con lo que se puede reconstruir del momento en que se cargó.</summary>
public sealed record TimeRow(TimeEntry Entry, int IssueId, string Subject, double Accumulated, string Status, string Assignee, string Note, string CurrentStatus);

/// <summary>Las horas de un ticket para la vista agrupada, con el estado que tenía en la última carga.</summary>
/// <param name="Failed">No se pudieron leer sus horas.</param>
public sealed record TicketHours(Issue Issue, List<TimeEntry> Entries, string StatusAtLast, bool Failed);

/// <summary>Arma la planilla de horas: acumulado en orden cronológico y cómo estaba el ticket en cada carga.</summary>
public static class TimeSheet
{
    // al cargar horas desde la edición del ticket, la nota y la imputación se guardan casi en el mismo instante
    private static readonly TimeSpan SameSave = TimeSpan.FromSeconds(5);

    /// <param name="issues">Detalle (con histórico) de los tickets que tienen horas; el que falte queda sin estado.</param>
    public static List<TimeRow> Build(IEnumerable<TimeEntry> entries, IReadOnlyDictionary<int, Issue> issues,
        Func<string?, string> statusName, Func<string?, string> userName)
    {
        var rows = new List<TimeRow>();
        double total = 0;
        foreach (var e in entries.OrderBy(e => e.SpentOn).ThenBy(e => e.CreatedOn).ThenBy(e => e.Id))
        {
            total += e.Hours;
            int issueId = e.Issue?.Id ?? 0;
            string subject = "", status = "", assignee = "", note = "", current = "";
            if (issues.TryGetValue(issueId, out var issue))
            {
                var moment = e.CreatedOn + SameSave;
                subject = issue.Subject;
                current = issue.Status?.Name ?? "";
                status = statusName(ValueAt(issue, "status_id", moment, issue.Status?.Id));
                var who = ValueAt(issue, "assigned_to_id", moment, issue.AssignedTo?.Id);
                assignee = string.IsNullOrEmpty(who) ? "sin asignar" : userName(who);
                note = NoteSavedWith(issue, e);
            }
            rows.Add(new TimeRow(e, issueId, subject, Math.Round(total, 2), status, assignee, note, current));
        }
        return rows;
    }

    /// <summary>La última imputación que se cargó (no necesariamente la de fecha más nueva).</summary>
    public static TimeEntry LastLoaded(IEnumerable<TimeEntry> entries) => entries.OrderBy(e => e.CreatedOn).ThenBy(e => e.Id).Last();

    /// <summary>Estado que tenía el ticket cuando se cargó esa imputación.</summary>
    public static string StatusWhen(Issue detail, TimeEntry entry, Func<string?, string> statusName)
        => statusName(ValueAt(detail, "status_id", entry.CreatedOn + SameSave, detail.Status?.Id));

    /// <summary>
    /// Valor que tenía un dato del ticket en un momento, según el histórico: el del último cambio anterior; si todos son
    /// posteriores, el que había antes del primero; si nunca cambió, el actual.
    /// </summary>
    private static string? ValueAt(Issue issue, string field, DateTime moment, int? current)
    {
        var changes = (issue.Journals ?? new()).OrderBy(j => j.CreatedOn).ThenBy(j => j.Id)
            .SelectMany(j => j.Details.Where(d => d.Property == "attr" && d.Name == field).Select(d => (j.CreatedOn, d.OldValue, d.NewValue)))
            .ToList();
        if (changes.Count == 0) return current?.ToString();
        var before = changes.Where(c => c.CreatedOn <= moment).ToList();
        return before.Count > 0 ? before[^1].NewValue : changes[0].OldValue;
    }

    private static string NoteSavedWith(Issue issue, TimeEntry e)
        => issue.Journals?
            .Where(j => !string.IsNullOrWhiteSpace(j.Notes) && j.User?.Id == e.User?.Id && (j.CreatedOn - e.CreatedOn).Duration() <= SameSave)
            .Select(j => j.Notes!.Trim())
            .FirstOrDefault() ?? "";
}
