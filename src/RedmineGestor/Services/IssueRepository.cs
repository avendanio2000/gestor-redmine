using System.Text.Json;
using RedmineGestor.Models;

namespace RedmineGestor.Services;

/// <summary>Resultado de una búsqueda: ticket a enfocar (si se buscó un número), cuántos se muestran y cuántos hay.</summary>
public sealed record SearchOutcome(int? FocusId, int Shown, int Total, bool IsNumber);

/// <summary>
/// Lo que la app sabe de Redmine: mis tickets abiertos, los que sigo o monitoreo (con sus hijos), los padres que
/// hacen falta para el árbol, catálogos y nombres de usuario. Guarda la última lista en disco para arrancar al instante.
/// </summary>
public sealed class IssueRepository
{
    private readonly RedmineClient _client;
    private readonly AppConfig _cfg;
    private readonly Dictionary<int, Issue> _details = new();
    private readonly HashSet<int> _membershipsLoaded = new();

    public List<Issue> Mine { get; private set; } = new();

    /// <summary>Tickets que no están asignados a mí pero sigo (lista local), monitoreo en Redmine o son hijos de un seguido.</summary>
    public List<Issue> Followed { get; private set; } = new();

    public List<Issue> Context { get; private set; } = new();
    public Dictionary<int, IssueStatus> Statuses { get; private set; } = new();
    public Dictionary<int, string> Priorities { get; private set; } = new();
    public Dictionary<int, string> Trackers { get; private set; } = new();
    public Dictionary<int, string> Users { get; } = new();
    public CurrentUser? Me { get; private set; }
    public DateTime? LoadedAt { get; private set; }
    public bool FromCache { get; private set; }

    public IssueRepository(RedmineClient client, AppConfig cfg)
    {
        _client = client;
        _cfg = cfg;
    }

    /// <summary>Mis tickets y los seguidos: lo que se lista en el alcance "Mis tickets".</summary>
    public IEnumerable<Issue> Working => Mine.Concat(Followed);

    /// <summary>Tickets del alcance amplio cargado (árbol de agrupadores o proyecto completo) y sus padres de contexto.</summary>
    public List<Issue> ScopeIssues { get; private set; } = new();
    public List<Issue> ScopeContext { get; private set; } = new();

    /// <summary>Títulos conocidos de los agrupadores configurados.</summary>
    public Dictionary<int, string> GrouperTitles { get; } = new();

    /// <summary>Todos los proyectos que puedo ver, por nombre.</summary>
    public List<NamedRef> Projects { get; private set; } = new();

    public IEnumerable<Issue> All => Mine.Concat(Followed).Concat(Context).Concat(ScopeIssues).Concat(ScopeContext);

    private async Task EnsureCatalogsAsync(CancellationToken ct)
    {
        if (Me != null && Statuses.Count > 0 && Priorities.Count > 0 && Trackers.Count > 0 && Projects.Count > 0) return;
        Me = (await _client.GetCurrentUserAsync(ct)).User;
        Statuses = (await _client.GetStatusesAsync(ct)).ToDictionary(s => s.Id);
        Priorities = (await _client.GetPrioritiesAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
        Trackers = (await _client.GetTrackersAsync(ct)).ToDictionary(t => t.Id, t => t.Name);
        Projects = (await _client.GetProjectsAsync(ct)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private bool IsClosedStatus(Issue i) => i.Status != null && Statuses.TryGetValue(i.Status.Id, out var s) && s.IsClosed;

    private void Mark(Issue i)
    {
        i.IsMine = i.AssignedTo?.Id == Me?.Id;
        i.IsClosed = IsClosedStatus(i);
    }

    /// <summary>Padres que faltan para armar el árbol, subiendo hasta la raíz (como máximo 6 niveles).</summary>
    private async Task<List<Issue>> LoadContextAsync(List<Issue> listed, CancellationToken ct)
    {
        var context = new List<Issue>();
        var known = listed.Select(i => i.Id).ToHashSet();
        var pending = listed.Where(i => i.Parent != null).Select(i => i.Parent!.Id).Where(id => !known.Contains(id)).ToHashSet();
        for (int level = 0; level < 6 && pending.Count > 0; level++)
        {
            var parents = await _client.GetIssuesByIdsAsync(pending, ct);
            foreach (var p in parents) { p.IsContext = true; Mark(p); context.Add(p); known.Add(p.Id); }
            pending = parents.Where(p => p.Parent != null).Select(p => p.Parent!.Id).Where(id => !known.Contains(id)).ToHashSet();
        }
        return context;
    }

    /// <summary>
    /// Carga el árbol completo de uno o más agrupadores (la raíz y todos sus descendientes, en cualquier nivel).
    /// </summary>
    public async Task LoadGroupersAsync(IReadOnlyCollection<int> rootIds, bool includeClosed, CancellationToken ct = default)
    {
        await EnsureCatalogsAsync(ct);
        var map = new Dictionary<int, Issue>();
        foreach (var root in await _client.GetIssuesByIdsAsync(rootIds, ct))
        {
            map[root.Id] = root;
            GrouperTitles[root.Id] = root.Subject;
        }
        foreach (var id in rootIds)
            foreach (var d in await _client.GetDescendantsAsync(id, includeClosed, ct))
                map.TryAdd(d.Id, d);
        await SetScopeAsync(map.Values.ToList(), ct);
    }

    /// <summary>Carga todos los tickets abiertos de un proyecto, de cualquier asignado.</summary>
    public async Task LoadProjectAsync(int projectId, CancellationToken ct = default)
    {
        await EnsureCatalogsAsync(ct);
        await SetScopeAsync(await _client.GetProjectOpenIssuesAsync(projectId, ct), ct);
    }

    private async Task SetScopeAsync(List<Issue> list, CancellationToken ct)
    {
        foreach (var i in list) Mark(i);
        var context = await LoadContextAsync(list, ct);
        ct.ThrowIfCancellationRequested();
        ScopeIssues = list;
        ScopeContext = context;
        RemarkScope();
        foreach (var i in list.Concat(context)) Remember(i.Author, i.AssignedTo);
    }

    /// <summary>Vuelve a marcar en el alcance amplio cuáles sigo (después de seguir o dejar de seguir).</summary>
    public void RemarkScope()
    {
        var follow = Followed.ToDictionary(f => f.Id, f => f.Follow);
        foreach (var i in ScopeIssues) i.Follow = follow.TryGetValue(i.Id, out var k) ? k : FollowKind.None;
    }

    public void ClearScope()
    {
        ScopeIssues = new();
        ScopeContext = new();
    }

    // ── búsqueda en todo Redmine (alcance "Todos") ─────────────────────────

    public const int SearchLimit = 200;

    /// <summary>
    /// Busca como la caja de búsqueda de Redmine. Un número abre ese ticket (con sus subtareas); un texto busca en
    /// asunto, descripción y notas de todos los tickets, abiertos y cerrados.
    /// </summary>
    public async Task<SearchOutcome> LoadSearchAsync(string query, CancellationToken ct = default)
    {
        await EnsureCatalogsAsync(ct);
        var q = query.Trim();
        var number = q.TrimStart('#').Trim();
        if (number.Length > 0 && number.All(char.IsAsciiDigit) && int.TryParse(number, out var id))
        {
            var found = await _client.GetIssuesByIdsAsync(new[] { id }, ct);
            if (found.Count > 0) found.AddRange((await _client.GetDescendantsAsync(id, includeClosed: true, ct)).Where(d => d.Id != id));
            await SetScopeAsync(found, ct);
            return new SearchOutcome(found.Count > 0 ? id : null, found.Count, found.Count, IsNumber: true);
        }

        var (ids, total) = await _client.SearchIssuesAsync(q, SearchLimit, ct);
        var list = ids.Count > 0 ? await _client.GetIssuesByIdsAsync(ids, ct) : new List<Issue>();
        await SetScopeAsync(list, ct);
        return new SearchOutcome(null, list.Count, total, IsNumber: false);
    }

    public Issue? Find(int id) => All.FirstOrDefault(i => i.Id == id);

    // ── seguir / dejar de seguir (solo la configuración local, nada se escribe en Redmine) ──

    public bool IsFollowedLocally(int id) => _cfg.FollowedIssues.Contains(id);

    public void SetFollowed(int id, bool follow)
    {
        if (follow && !_cfg.FollowedIssues.Contains(id)) _cfg.FollowedIssues.Add(id);
        if (!follow) _cfg.FollowedIssues.Remove(id);
        _cfg.Save();
    }

    private static string CacheFile => Path.Combine(AppConfig.CacheDir, "tickets.json");

    private sealed class CacheData
    {
        public DateTime LoadedAt { get; set; }
        public List<Issue> Mine { get; set; } = new();
        public List<Issue> Followed { get; set; } = new();
        public Dictionary<int, FollowKind> FollowKinds { get; set; } = new();
        public List<Issue> Context { get; set; } = new();
        public Dictionary<int, string> Users { get; set; } = new();
        public Dictionary<int, IssueStatus> Statuses { get; set; } = new();
        public Dictionary<int, string> Priorities { get; set; } = new();
        public Dictionary<int, string> Trackers { get; set; } = new();
        public CurrentUser? Me { get; set; }
        public List<NamedRef> Projects { get; set; } = new();
    }

    public bool LoadCache()
    {
        try
        {
            if (!File.Exists(CacheFile)) return false;
            var data = JsonSerializer.Deserialize<CacheData>(File.ReadAllText(CacheFile), RedmineClient.Json);
            if (data == null) return false;
            Mine = data.Mine;
            foreach (var m in Mine) m.IsMine = true;
            Followed = data.Followed;
            foreach (var f in Followed) f.Follow = data.FollowKinds.TryGetValue(f.Id, out var k) ? k : FollowKind.Local;
            Context = data.Context;
            foreach (var c in Context) c.IsContext = true;
            Statuses = data.Statuses;
            Priorities = data.Priorities;
            Trackers = data.Trackers;
            foreach (var kv in data.Users) Users[kv.Key] = kv.Value;
            Me = data.Me;
            Projects = data.Projects;
            foreach (var i in Mine.Concat(Followed).Concat(Context)) i.IsClosed = IsClosedStatus(i);
            LoadedAt = data.LoadedAt;
            FromCache = true;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void SaveCache()
    {
        try
        {
            Directory.CreateDirectory(AppConfig.CacheDir);
            var data = new CacheData
            {
                LoadedAt = LoadedAt ?? DateTime.Now, Mine = Mine, Followed = Followed, Context = Context, Users = Users,
                FollowKinds = Followed.ToDictionary(f => f.Id, f => f.Follow),
                Statuses = Statuses, Priorities = Priorities, Trackers = Trackers, Me = Me, Projects = Projects,
            };
            File.WriteAllText(CacheFile, JsonSerializer.Serialize(data, RedmineClient.Json));
        }
        catch
        {
            // la caché es opcional
        }
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await EnsureCatalogsAsync(ct);

        var mine = await _client.GetMyOpenIssuesAsync(ct);
        foreach (var m in mine) { m.IsMine = true; m.IsClosed = IsClosedStatus(m); }
        var ids = mine.Select(i => i.Id).ToHashSet();

        // seguidos: lista local (cualquier estado) + monitoreados abiertos + hijos abiertos de los locales
        var followed = new Dictionary<int, Issue>();
        void AddFollowed(IEnumerable<Issue> list, FollowKind kind)
        {
            foreach (var i in list)
            {
                if (ids.Contains(i.Id) || followed.ContainsKey(i.Id)) continue;
                i.Follow = kind;
                followed[i.Id] = i;
            }
        }
        if (_cfg.FollowedIssues.Count > 0)
            AddFollowed(await _client.GetIssuesByIdsAsync(_cfg.FollowedIssues, ct), FollowKind.Local);
        if (_cfg.IncludeWatched)
            AddFollowed(await _client.GetWatchedOpenIssuesAsync(ct), FollowKind.Watched);

        // hijos abiertos de los seguidos locales, hasta 3 niveles
        var toExpand = _cfg.FollowedIssues.ToList();
        var expanded = new HashSet<int>();
        for (int level = 0; level < 3 && toExpand.Count > 0; level++)
        {
            var next = new List<int>();
            foreach (var pid in toExpand.Where(expanded.Add))
            {
                var kids = await _client.GetOpenChildrenAsync(pid, ct);
                AddFollowed(kids, FollowKind.Child);
                next.AddRange(kids.Select(k => k.Id));
            }
            toExpand = next;
        }

        foreach (var f in followed.Values) Mark(f);
        var context = await LoadContextAsync(mine.Concat(followed.Values).ToList(), ct);
        ct.ThrowIfCancellationRequested();

        Mine = mine;
        Followed = followed.Values.ToList();
        Context = context;
        _details.Clear();
        foreach (var i in All) Remember(i.Author, i.AssignedTo);
        LoadedAt = DateTime.Now;
        FromCache = false;
        SaveCache();
    }

    private void Remember(params NamedRef?[] refs)
    {
        foreach (var r in refs)
            if (r != null && r.Id > 0 && !string.IsNullOrEmpty(r.Name)) Users[r.Id] = r.Name;
    }

    public async Task<Issue> GetDetailAsync(int id, CancellationToken ct = default)
    {
        if (_details.TryGetValue(id, out var cached)) return cached;
        var issue = await _client.GetIssueDetailAsync(id, ct);
        var known = Find(id);
        issue.IsContext = known?.IsContext ?? false;
        issue.Follow = known?.Follow ?? FollowKind.None;
        Mark(issue);
        Remember(issue.Author, issue.AssignedTo);
        foreach (var j in issue.Journals ?? new()) Remember(j.User);
        foreach (var a in issue.Attachments ?? new()) Remember(a.Author);

        // los campos de tipo usuario vienen como número: traer los miembros del proyecto una sola vez
        if (issue.Project != null && _membershipsLoaded.Add(issue.Project.Id))
        {
            try
            {
                foreach (var m in await _client.GetMembershipsAsync(issue.Project.Id, ct)) Remember(m.User);
                SaveCache();
            }
            catch (RedmineException)
            {
                // sin permiso para ver miembros: se muestran los números
            }
        }
        _details[id] = issue;
        return issue;
    }

    // ── edición (la única escritura en Redmine; la confirma el usuario en la ventana de edición) ──

    /// <summary>El ticket tal como está ahora en Redmine, para editarlo.</summary>
    public Task<Issue> GetForEditAsync(int id, CancellationToken ct = default) => _client.GetIssueForEditAsync(id, ct);

    /// <summary>Usuarios y grupos del proyecto a quienes se puede asignar (vacío si no hay permiso para ver los miembros).</summary>
    public async Task<List<NamedRef>> GetAssigneesAsync(int projectId, CancellationToken ct = default)
    {
        try
        {
            var all = new List<NamedRef>();
            foreach (var m in await _client.GetMembershipsAsync(projectId, ct))
                if ((m.User ?? m.Group) is { } who && all.All(a => a.Id != who.Id)) all.Add(who);
            return all.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (RedmineException)
        {
            return new List<NamedRef>();
        }
    }

    public Task UpdateIssueAsync(int id, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default)
        => _client.UpdateIssueAsync(id, fields, ct);

    // ── imputación de horas (la otra escritura, también confirmada por el usuario) ──

    public Task<List<NamedRef>> GetActivitiesAsync(CancellationToken ct = default) => _client.GetActivitiesAsync(ct);

    public Task<List<(int Id, string Name, List<string> Values)>> GetTimeEntryFieldsAsync(int projectId, CancellationToken ct = default)
        => _client.GetTimeEntryFieldsAsync(projectId, ct);

    public Task CreateTimeEntryAsync(int issueId, double hours, DateTime spentOn, int activityId, string comments,
        IReadOnlyList<(int Id, string Value)> custom, CancellationToken ct = default)
        => _client.CreateTimeEntryAsync(issueId, hours, spentOn, activityId, comments, custom, ct);

    /// <summary>Descarta el detalle guardado de un ticket para volver a leerlo (por ejemplo, después de imputarle horas).</summary>
    public void ForgetDetail(int id) => _details.Remove(id);

    /// <summary>Después de guardar: copia los datos nuevos a las listas en memoria y descarta el detalle guardado.</summary>
    public void ApplyEdit(Issue fresh)
    {
        _details.Remove(fresh.Id);
        Remember(fresh.AssignedTo);
        foreach (var list in new[] { Mine, Followed, Context, ScopeIssues, ScopeContext })
            foreach (var i in list.Where(i => i.Id == fresh.Id))
            {
                i.Status = fresh.Status;
                i.Priority = fresh.Priority;
                i.AssignedTo = fresh.AssignedTo;
                i.StartDate = fresh.StartDate;
                i.DueDate = fresh.DueDate;
                i.DoneRatio = fresh.DoneRatio;
                i.EstimatedHours = fresh.EstimatedHours;
                i.UpdatedOn = fresh.UpdatedOn;
                Mark(i);
            }
        SaveCache();
    }

    // tope de tickets (con subtareas) a los que se les lee el histórico para saber su estado en cada imputación
    private const int MaxTimeSheetIssues = 40;

    /// <summary>Horas imputadas a un ticket (y a sus subtareas si se pide), siempre leídas de nuevo.</summary>
    public async Task<List<TimeRow>> GetTimeSheetAsync(int issueId, bool withSubtasks, CancellationToken ct = default)
    {
        var entries = await _client.GetTimeEntriesAsync(issueId, withSubtasks, ct);
        var issues = new Dictionary<int, Issue>();
        foreach (var id in entries.Select(e => e.Issue?.Id ?? 0).Where(id => id > 0).Distinct().Take(MaxTimeSheetIssues))
        {
            try
            {
                var detail = await _client.GetIssueDetailAsync(id, ct);
                Remember(detail.AssignedTo);
                foreach (var j in detail.Journals ?? new()) Remember(j.User);
                issues[id] = detail;
            }
            catch (RedmineException)
            {
                // ticket que no puedo leer: sus filas quedan sin estado
            }
        }
        foreach (var e in entries) Remember(e.User);
        return TimeSheet.Build(entries, issues, StatusName, UserName);
    }

    // consultas simultáneas al leer las horas de muchos tickets: Redmine solo las entrega de a un ticket
    private const int ParallelReads = 5;

    /// <summary>Horas de cada uno de esos tickets (sin sus subtareas). <paramref name="progress"/> avisa cuántos van.</summary>
    public async Task<List<TicketHours>> GetTicketHoursAsync(IReadOnlyList<Issue> issues, IProgress<int>? progress, CancellationToken ct = default)
    {
        using var gate = new SemaphoreSlim(ParallelReads);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int done = 0;
        var tasks = issues.Select(async issue =>
        {
            await gate.WaitAsync(stop.Token);
            try
            {
                var entries = await _client.GetTimeEntriesAsync(issue.Id, withSubtasks: false, stop.Token);
                var status = "";
                if (entries.Count > 0)
                {
                    foreach (var e in entries) Remember(e.User);
                    try
                    {
                        var detail = await _client.GetIssueDetailAsync(issue.Id, stop.Token);
                        status = TimeSheet.StatusWhen(detail, TimeSheet.LastLoaded(entries), StatusName);
                    }
                    catch (RedmineException)
                    {
                        // sin acceso al histórico: la fila queda sin estado
                    }
                }
                return new TicketHours(issue, entries, status, Failed: false);
            }
            catch (RedmineException)
            {
                return new TicketHours(issue, new List<TimeEntry>(), "", Failed: true);
            }
            catch
            {
                stop.Cancel(); // sin conexión: no seguir intentando con el resto
                throw;
            }
            finally
            {
                gate.Release();
                progress?.Report(++done);
            }
        }).ToList();
        return (await Task.WhenAll(tasks)).ToList();
    }

    public string StatusName(string? raw) => int.TryParse(raw, out var id) && Statuses.TryGetValue(id, out var s) ? s.Name : raw ?? "";
    public string PriorityName(string? raw) => int.TryParse(raw, out var id) && Priorities.TryGetValue(id, out var s) ? s : raw ?? "";
    public string TrackerName(string? raw) => int.TryParse(raw, out var id) && Trackers.TryGetValue(id, out var s) ? s : raw ?? "";
    public string UserName(string? raw) => int.TryParse(raw, out var id) && Users.TryGetValue(id, out var s) ? s : raw ?? "";
    public string ProjectName(string? raw) => int.TryParse(raw, out var id) ? All.FirstOrDefault(i => i.Project?.Id == id)?.ProjectName ?? raw! : raw ?? "";

    /// <summary>Texto legible de un campo personalizado: lista configurada → nombre de usuario → valor crudo.</summary>
    public string CustomFieldText(AppConfig cfg, CustomFieldValue cf)
    {
        var parts = cf.RawValues.Select(v =>
        {
            if (cfg.HasListMapping(cf.Name, v)) return cfg.ListLabel(cf.Name, v);
            if (int.TryParse(v, out var n) && Users.TryGetValue(n, out var u)) return u;
            return v switch { "1" when cf.Name.TrimStart().StartsWith('¿') => "Sí", "0" when cf.Name.TrimStart().StartsWith('¿') => "No", _ => v };
        });
        return string.Join(", ", parts);
    }
}
