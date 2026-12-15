using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using RedmineGestor.Models;

namespace RedmineGestor.Services;

/// <summary>
/// Cliente de la API REST de Redmine. Todo es lectura (GET) salvo dos escrituras que solo se llaman desde la ventana de
/// edición, después de que el usuario confirma: <see cref="UpdateIssueAsync"/> (modifica campos de un ticket, PUT) y
/// <see cref="CreateTimeEntryAsync"/> (imputa horas, POST). No hay ningún método que use PATCH ni DELETE. La clave es la cargada en la app o la del archivo de header (ver <see cref="Secrets"/>) y viaja solo por https.
/// </summary>
public sealed class RedmineClient : IDisposable
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
    };

    private readonly HttpClient _http;
    private readonly Uri _base;

    public bool HasKey { get; }

    public RedmineClient(AppConfig config)
    {
        var url = config.RedmineUrl.Trim().TrimEnd('/');
        bool configured = url.Length > 0;
        if (!configured) url = "https://sin-configurar.invalid"; // todavía no se cargó: no se consulta nada
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[7..];
        _base = new Uri(url + "/");

        // sin redirecciones automáticas: Redmine redirige a /login por http y no queremos seguirlo con la clave
        var handler = new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All };
        _http = new HttpClient(handler) { BaseAddress = _base, Timeout = TimeSpan.FromSeconds(45) };
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("RedmineGestor/0.1");
        if (configured && Secrets.TryRedmine(config, out var name, out var value))
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation(name, value);
            HasKey = true;
        }
    }

    public string BaseUrl => _base.ToString().TrimEnd('/');
    public string IssueUrl(int id) => $"{BaseUrl}/issues/{id}";

    private async Task<T> GetAsync<T>(string relative, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(relative, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if ((int)resp.StatusCode is >= 300 and < 400)
            throw new RedmineException($"Redmine respondió {(int)resp.StatusCode} (redirección a login): revisá la clave de API.", resp.StatusCode);
        if (!resp.IsSuccessStatusCode)
            throw new RedmineException($"Redmine respondió {(int)resp.StatusCode} {resp.ReasonPhrase} en /{relative.Split('?')[0]}.", resp.StatusCode);
        await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var result = await JsonSerializer.DeserializeAsync<T>(s, Json, ct).ConfigureAwait(false);
        return result ?? throw new RedmineException("Respuesta vacía de Redmine.", resp.StatusCode);
    }

    public Task<CurrentUserResponse> GetCurrentUserAsync(CancellationToken ct = default)
        => GetAsync<CurrentUserResponse>("users/current.json", ct);

    /// <summary>Avance de las consultas paginadas (traídos, total), para la barra de carga.</summary>
    public IProgress<(int Done, int Total)>? Progress { get; set; }

    /// <summary>Todos mis tickets abiertos (paginado de a 100).</summary>
    public Task<List<Issue>> GetMyOpenIssuesAsync(CancellationToken ct = default)
        => GetAllPagesAsync("assigned_to_id=me&status_id=open&sort=updated_on:desc", 5000, ct);

    /// <summary>Todas las páginas de una consulta de issues (de a 100), con un tope de seguridad.</summary>
    private async Task<List<Issue>> GetAllPagesAsync(string query, int max, CancellationToken ct)
    {
        var all = new List<Issue>();
        int offset = 0;
        while (all.Count < max)
        {
            var page = await GetAsync<IssueListResponse>($"issues.json?{query}&limit=100&offset={offset}", ct).ConfigureAwait(false);
            all.AddRange(page.Issues);
            offset += page.Issues.Count;
            Progress?.Report((offset, page.TotalCount));
            if (page.Issues.Count == 0 || offset >= page.TotalCount) break;
        }
        return all;
    }

    /// <summary>Todos los descendientes de un ticket, en cualquier nivel (filtro parent_id=~id).</summary>
    public Task<List<Issue>> GetDescendantsAsync(int rootId, bool includeClosed, CancellationToken ct = default)
        => GetAllPagesAsync($"parent_id=~{rootId}&status_id={(includeClosed ? "*" : "open")}&sort=id", 2000, ct);

    /// <summary>
    /// Tickets abiertos de un proyecto (con sus subproyectos), como la lista de Redmine.
    /// Con projectId menor o igual a cero trae los de todos los proyectos.
    /// </summary>
    public Task<List<Issue>> GetProjectOpenIssuesAsync(int projectId, CancellationToken ct = default)
        => GetAllPagesAsync((projectId > 0 ? $"project_id={projectId}&" : "") + "status_id=open&sort=updated_on:desc", 5000, ct);

    /// <summary>Proyectos que puedo ver.</summary>
    public async Task<List<NamedRef>> GetProjectsAsync(CancellationToken ct = default)
    {
        var all = new List<NamedRef>();
        int offset = 0;
        while (true)
        {
            var page = await GetAsync<ProjectListResponse>($"projects.json?limit=100&offset={offset}", ct).ConfigureAwait(false);
            all.AddRange(page.Projects);
            offset += page.Projects.Count;
            if (page.Projects.Count == 0 || offset >= page.TotalCount) break;
        }
        return all;
    }

    /// <summary>
    /// La búsqueda de Redmine (la misma de su caja "Búsqueda") limitada a tickets: asunto, descripción y notas,
    /// abiertos y cerrados. Devuelve hasta <paramref name="max"/> números y el total encontrado.
    /// </summary>
    public async Task<(List<int> Ids, int Total)> SearchIssuesAsync(string text, int max, CancellationToken ct = default)
    {
        var ids = new List<int>();
        int total = 0;
        while (ids.Count < max)
        {
            var page = await GetAsync<SearchResponse>($"search.json?q={Uri.EscapeDataString(text)}&issues=1&limit=100&offset={ids.Count}", ct).ConfigureAwait(false);
            total = page.TotalCount;
            ids.AddRange(page.Results.Select(r => r.Id));
            Progress?.Report((ids.Count, Math.Min(total, max)));
            if (page.Results.Count == 0 || ids.Count >= total) break;
        }
        return (ids.Distinct().Take(max).ToList(), total);
    }

    /// <summary>Tickets abiertos que monitoreo (watcher) en Redmine.</summary>
    public async Task<List<Issue>> GetWatchedOpenIssuesAsync(CancellationToken ct = default)
        => (await GetAsync<IssueListResponse>("issues.json?watcher_id=me&status_id=open&limit=100", ct).ConfigureAwait(false)).Issues;

    /// <summary>Hijos abiertos de un ticket (un nivel).</summary>
    public async Task<List<Issue>> GetOpenChildrenAsync(int parentId, CancellationToken ct = default)
        => (await GetAsync<IssueListResponse>($"issues.json?parent_id={parentId}&status_id=open&limit=100", ct).ConfigureAwait(false)).Issues;

    /// <summary>Tickets por número, en cualquier estado (para los padres que no están asignados a mí).</summary>
    public async Task<List<Issue>> GetIssuesByIdsAsync(IEnumerable<int> ids, CancellationToken ct = default)
    {
        var result = new List<Issue>();
        foreach (var chunk in ids.Distinct().Chunk(50))
        {
            var page = await GetAsync<IssueListResponse>($"issues.json?issue_id={string.Join(',', chunk)}&status_id=*&limit=100", ct).ConfigureAwait(false);
            result.AddRange(page.Issues);
        }
        return result;
    }

    public async Task<Issue> GetIssueDetailAsync(int id, CancellationToken ct = default)
        => (await GetAsync<IssueResponse>($"issues/{id}.json?include=journals,children,relations,attachments", ct).ConfigureAwait(false)).Issue;

    /// <summary>
    /// Horas imputadas a un ticket; con <paramref name="withSubtasks"/> también las de todas sus subtareas
    /// (filtro issue_id=~id). Sin permiso para verlas, Redmine devuelve la lista vacía.
    /// </summary>
    public async Task<List<TimeEntry>> GetTimeEntriesAsync(int issueId, bool withSubtasks, CancellationToken ct = default)
    {
        var all = new List<TimeEntry>();
        var filter = (withSubtasks ? "~" : "") + issueId;
        while (all.Count < 5000)
        {
            var page = await GetAsync<TimeEntryListResponse>($"time_entries.json?issue_id={filter}&limit=100&offset={all.Count}", ct).ConfigureAwait(false);
            all.AddRange(page.TimeEntries);
            if (page.TimeEntries.Count == 0 || all.Count >= page.TotalCount) break;
        }
        return all;
    }

    /// <summary>El ticket tal como está ahora, con los estados permitidos (si la versión de Redmine los informa) y sus hijos.</summary>
    public async Task<Issue> GetIssueForEditAsync(int id, CancellationToken ct = default)
        => (await GetAsync<IssueResponse>($"issues/{id}.json?include=allowed_statuses,children", ct).ConfigureAwait(false)).Issue;

    /// <summary>
    /// Modifica campos de un ticket (PUT /issues/{id}.json). Solo viajan los campos que se pasan: un valor vacío
    /// ("") limpia fechas y horas. Redmine contesta 204 sin cuerpo; si rechaza algo (422) se devuelve su motivo.
    /// </summary>
    public async Task UpdateIssueAsync(int id, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object?> { ["issue"] = fields });
        using var body = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var resp = await _http.PutAsync($"issues/{id}.json", body, ct).ConfigureAwait(false);
        await EnsureWrittenAsync(resp, "modificar este ticket", "los cambios", ct).ConfigureAwait(false);
    }

    /// <summary>Imputa horas a un ticket (POST /time_entries.json). Los campos personalizados van como (id, valor).</summary>
    public async Task CreateTimeEntryAsync(int issueId, double hours, DateTime spentOn, int activityId, string comments,
        IReadOnlyList<(int Id, string Value)> custom, CancellationToken ct = default)
    {
        var entry = new Dictionary<string, object?>
        {
            ["issue_id"] = issueId,
            ["spent_on"] = spentOn.ToString("yyyy-MM-dd"),
            ["hours"] = hours,
            ["activity_id"] = activityId,
            ["comments"] = comments,
        };
        if (custom.Count > 0)
            entry["custom_fields"] = custom.Select(c => new Dictionary<string, object?> { ["id"] = c.Id, ["value"] = c.Value }).ToList();
        var json = JsonSerializer.Serialize(new Dictionary<string, object?> { ["time_entry"] = entry });
        using var body = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync("time_entries.json", body, ct).ConfigureAwait(false);
        await EnsureWrittenAsync(resp, "imputar horas en este ticket", "las horas", ct).ConfigureAwait(false);
    }

    private static async Task EnsureWrittenAsync(HttpResponseMessage resp, string action, string what, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        if ((int)resp.StatusCode is >= 300 and < 400)
            throw new RedmineException($"Redmine respondió {(int)resp.StatusCode} (redirección a login): revisá la clave de API.", resp.StatusCode);
        var reason = await ErrorsOf(resp, ct).ConfigureAwait(false);
        throw resp.StatusCode switch
        {
            HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => new RedmineException($"Redmine no te deja {action} (sin permiso).", resp.StatusCode),
            HttpStatusCode.NotFound => new RedmineException("Redmine no encontró el ticket.", resp.StatusCode),
            HttpStatusCode.UnprocessableEntity => new RedmineException($"Redmine rechazó {what}:\n" + (reason.Length > 0 ? reason : "sin detalle"), resp.StatusCode),
            _ => new RedmineException($"Redmine respondió {(int)resp.StatusCode} {resp.ReasonPhrase} al guardar.", resp.StatusCode),
        };
    }

    /// <summary>Actividades que se pueden elegir al imputar horas.</summary>
    public async Task<List<NamedRef>> GetActivitiesAsync(CancellationToken ct = default)
        => (await GetAsync<ActivityListResponse>("enumerations/time_entry_activities.json", ct).ConfigureAwait(false)).TimeEntryActivities;

    /// <summary>
    /// Campos personalizados de las imputaciones (id, nombre y valores que ya se vieron), sacados de imputaciones existentes:
    /// primero las mías y, si faltan, las del proyecto. Redmine no los informa de otra forma sin ser administrador.
    /// </summary>
    public async Task<List<(int Id, string Name, List<string> Values)>> GetTimeEntryFieldsAsync(int projectId, CancellationToken ct = default)
    {
        var seen = new Dictionary<int, (string Name, List<string> Values)>();
        foreach (var query in new[] { "time_entries.json?user_id=me&limit=100", $"time_entries.json?project_id={projectId}&limit=100" })
        {
            try
            {
                var page = await GetAsync<TimeEntryListResponse>(query, ct).ConfigureAwait(false);
                foreach (var field in page.TimeEntries.SelectMany(e => e.CustomFields))
                {
                    if (!seen.TryGetValue(field.Id, out var known)) seen[field.Id] = known = (field.Name.Trim(), new List<string>());
                    foreach (var v in field.RawValues) if (!known.Values.Contains(v)) known.Values.Add(v);
                }
            }
            catch (RedmineException)
            {
                // esa consulta no se pudo: se sigue con la otra
            }
            if (seen.Count > 0) break;
        }
        return seen.Select(s => (s.Key, s.Value.Name, s.Value.Values)).ToList();
    }

    // {"errors": ["Fecha de fin no puede ser anterior…", …]}
    private static async Task<string> ErrorsOf(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
                return string.Join("\n", errors.EnumerateArray().Select(e => "• " + e.GetString()));
        }
        catch (JsonException) { /* sin cuerpo o no es JSON */ }
        return "";
    }

    public async Task<List<IssueStatus>> GetStatusesAsync(CancellationToken ct = default)
        => (await GetAsync<StatusListResponse>("issue_statuses.json", ct).ConfigureAwait(false)).IssueStatuses;

    public async Task<List<NamedRef>> GetTrackersAsync(CancellationToken ct = default)
        => (await GetAsync<TrackerListResponse>("trackers.json", ct).ConfigureAwait(false)).Trackers;

    public async Task<List<NamedRef>> GetPrioritiesAsync(CancellationToken ct = default)
        => (await GetAsync<PriorityListResponse>("enumerations/issue_priorities.json", ct).ConfigureAwait(false)).IssuePriorities;

    /// <summary>Miembros de un proyecto: sirven para traducir los campos personalizados de tipo usuario.</summary>
    public async Task<List<Membership>> GetMembershipsAsync(int projectId, CancellationToken ct = default)
    {
        var all = new List<Membership>();
        int offset = 0;
        while (true)
        {
            var page = await GetAsync<MembershipListResponse>($"projects/{projectId}/memberships.json?limit=100&offset={offset}", ct).ConfigureAwait(false);
            all.AddRange(page.Memberships);
            offset += page.Memberships.Count;
            if (page.Memberships.Count == 0 || offset >= page.TotalCount) break;
        }
        return all;
    }

    /// <summary>
    /// Descarga un adjunto. La URL se arma con la base https configurada (no se usa content_url, que Redmine
    /// devuelve con http:// y expondría la clave).
    /// </summary>
    public async Task DownloadAttachmentAsync(Attachment att, string destination, CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync($"attachments/download/{att.Id}", HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new RedmineException($"No se pudo descargar \"{att.Filename}\" ({(int)resp.StatusCode}).", resp.StatusCode);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var tmp = destination + ".part";
        await using (var fs = File.Create(tmp))
            await resp.Content.CopyToAsync(fs, ct).ConfigureAwait(false);
        File.Move(tmp, destination, overwrite: true);
    }

    public void Dispose() => _http.Dispose();
}

public sealed class RedmineException(string message, HttpStatusCode status) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}
