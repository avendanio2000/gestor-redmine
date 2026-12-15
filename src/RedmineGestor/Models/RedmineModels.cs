using System.Text.Json;
using System.Text.Json.Serialization;

namespace RedmineGestor.Models;

/// <summary>Referencia {id, name} que Redmine usa para proyecto, estado, tipo, usuario, etc.</summary>
public sealed class NamedRef
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public override string ToString() => Name;
}

public sealed class ParentRef
{
    public int Id { get; set; }
}

public sealed class CustomFieldValue
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Multiple { get; set; }
    public JsonElement Value { get; set; }

    /// <summary>Los valores crudos (una lista si el campo es múltiple), sin vacíos.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> RawValues
    {
        get
        {
            var list = new List<string>();
            switch (Value.ValueKind)
            {
                case JsonValueKind.Array:
                    foreach (var e in Value.EnumerateArray())
                    {
                        var s = e.ValueKind == JsonValueKind.String ? e.GetString() : e.ToString();
                        if (!string.IsNullOrWhiteSpace(s)) list.Add(s!.Trim());
                    }
                    break;
                case JsonValueKind.String:
                    var v = Value.GetString();
                    if (!string.IsNullOrWhiteSpace(v)) list.Add(v!.Trim());
                    break;
                case JsonValueKind.Number:
                case JsonValueKind.True:
                case JsonValueKind.False:
                    list.Add(Value.ToString());
                    break;
            }
            return list;
        }
    }
}

public sealed class Attachment
{
    public int Id { get; set; }
    public string Filename { get; set; } = "";
    public long Filesize { get; set; }
    public string? ContentType { get; set; }
    public string? Description { get; set; }
    public string? ContentUrl { get; set; }
    public NamedRef? Author { get; set; }
    public DateTime? CreatedOn { get; set; }
}

public sealed class JournalDetail
{
    public string Property { get; set; } = "";
    public string Name { get; set; } = "";
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
}

public sealed class Journal
{
    public int Id { get; set; }
    public NamedRef? User { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedOn { get; set; }
    public bool PrivateNotes { get; set; }
    public List<JournalDetail> Details { get; set; } = new();
}

public sealed class ChildRef
{
    public int Id { get; set; }
    public NamedRef? Tracker { get; set; }
    public string Subject { get; set; } = "";
}

public sealed class Relation
{
    public int Id { get; set; }
    public int IssueId { get; set; }
    public int IssueToId { get; set; }
    public string RelationType { get; set; } = "";
}

public sealed class Issue
{
    public int Id { get; set; }
    public NamedRef? Project { get; set; }
    public NamedRef? Tracker { get; set; }
    public NamedRef? Status { get; set; }
    public NamedRef? Priority { get; set; }
    public NamedRef? Author { get; set; }
    public NamedRef? AssignedTo { get; set; }
    public ParentRef? Parent { get; set; }
    public string Subject { get; set; } = "";
    public string? Description { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? DueDate { get; set; }
    public int DoneRatio { get; set; }
    public bool IsPrivate { get; set; }
    public double? EstimatedHours { get; set; }
    public double? TotalEstimatedHours { get; set; }
    public double? SpentHours { get; set; }
    public double? TotalSpentHours { get; set; }
    public List<CustomFieldValue> CustomFields { get; set; } = new();
    public DateTime CreatedOn { get; set; }
    public DateTime UpdatedOn { get; set; }
    public DateTime? ClosedOn { get; set; }

    // solo en el detalle (include=journals,children,relations,attachments)
    public List<Attachment>? Attachments { get; set; }
    public List<Journal>? Journals { get; set; }
    public List<ChildRef>? Children { get; set; }
    public List<Relation>? Relations { get; set; }

    /// <summary>Estados a los que puede pasar según el flujo de trabajo (solo con include=allowed_statuses, Redmine 5 o más).</summary>
    public List<NamedRef>? AllowedStatuses { get; set; }

    /// <summary>true si el ticket no está asignado a mí y solo se trajo como padre (contexto del árbol).</summary>
    [JsonIgnore] public bool IsContext { get; set; }

    /// <summary>Por qué está en la lista si no es mío: seguido localmente, monitoreado en Redmine o hijo de un seguido.</summary>
    [JsonIgnore] public FollowKind Follow { get; set; }

    [JsonIgnore] public bool IsFollowed => Follow != FollowKind.None;

    /// <summary>Asignado a mí (se calcula al cargar con el usuario actual).</summary>
    [JsonIgnore] public bool IsMine { get; set; }

    /// <summary>En un estado de cierre (según el catálogo de estados): no cuenta como vencido ni dormido.</summary>
    [JsonIgnore] public bool IsClosed { get; set; }

    [JsonIgnore] public string StatusName => Status?.Name ?? "";
    [JsonIgnore] public string TrackerName => Tracker?.Name ?? "";
    [JsonIgnore] public string ProjectName => Project?.Name ?? "";

    [JsonIgnore]
    public int? DaysOverdue
    {
        get
        {
            if (DueDate is null || IsClosed) return null;
            var d = (DateTime.Today - DueDate.Value.Date).Days;
            return d;
        }
    }

    [JsonIgnore] public int DaysSinceUpdate => Math.Max(0, (DateTime.Now - UpdatedOn.ToLocalTime()).Days);
    [JsonIgnore] public int AgeDays => Math.Max(0, (DateTime.Now - CreatedOn.ToLocalTime()).Days);

    public string? CustomFieldRaw(string name)
        => CustomFields.FirstOrDefault(c => string.Equals(c.Name.Trim(), name, StringComparison.OrdinalIgnoreCase))?.RawValues.FirstOrDefault();
}

public enum FollowKind { None, Local, Watched, Child }

/// <summary>Una imputación de horas (de la issue solo viene el número). Redmine no le pone título: tiene actividad y comentario.</summary>
public sealed class TimeEntry
{
    public int Id { get; set; }
    public NamedRef? Issue { get; set; }
    public NamedRef? User { get; set; }
    public NamedRef? Activity { get; set; }
    public double Hours { get; set; }
    public string? Comments { get; set; }
    public DateTime SpentOn { get; set; }
    public DateTime CreatedOn { get; set; }
    public DateTime UpdatedOn { get; set; }
    public List<CustomFieldValue> CustomFields { get; set; } = new();
}

public sealed class IssueStatus
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsClosed { get; set; }
}

public sealed class Membership
{
    public NamedRef? User { get; set; }
    public NamedRef? Group { get; set; }
}

public sealed class CurrentUser
{
    public int Id { get; set; }
    public string Login { get; set; } = "";
    public string Firstname { get; set; } = "";
    public string Lastname { get; set; } = "";
}

// ── envoltorios de las respuestas ──────────────────────────────────────────
public sealed class IssueListResponse { public List<Issue> Issues { get; set; } = new(); public int TotalCount { get; set; } public int Offset { get; set; } public int Limit { get; set; } }
public sealed class IssueResponse { public Issue Issue { get; set; } = new(); }
public sealed class TimeEntryListResponse { public List<TimeEntry> TimeEntries { get; set; } = new(); public int TotalCount { get; set; } }
public sealed class StatusListResponse { public List<IssueStatus> IssueStatuses { get; set; } = new(); }
public sealed class TrackerListResponse { public List<NamedRef> Trackers { get; set; } = new(); }
public sealed class ActivityListResponse { public List<NamedRef> TimeEntryActivities { get; set; } = new(); }
public sealed class PriorityListResponse { public List<NamedRef> IssuePriorities { get; set; } = new(); }
public sealed class MembershipListResponse { public List<Membership> Memberships { get; set; } = new(); public int TotalCount { get; set; } }
public sealed class CurrentUserResponse { public CurrentUser User { get; set; } = new(); }
public sealed class ProjectListResponse { public List<NamedRef> Projects { get; set; } = new(); public int TotalCount { get; set; } }
public sealed class SearchHit { public int Id { get; set; } public string Title { get; set; } = ""; public string Type { get; set; } = ""; }
public sealed class SearchResponse { public List<SearchHit> Results { get; set; } = new(); public int TotalCount { get; set; } }
