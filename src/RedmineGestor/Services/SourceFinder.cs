using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using RedmineGestor.Models;

namespace RedmineGestor.Services;

public enum ChangeKind { Modified, Added, Deleted, Renamed }

/// <summary>Qué tan seguro es que los cambios de un grupo sean de este ticket.</summary>
public enum SourceMatch
{
    /// <summary>Commit cuyo mensaje nombra el ticket (o enlazado en una nota).</summary>
    Commit,
    /// <summary>Merge request o rama que nombra el ticket o está enlazado en sus notas.</summary>
    MergeRequest,
    /// <summary>Solo comparte la rama anotada, o su título contradice a sus commits: puede ser de otros tickets.</summary>
    Doubtful,
}

public sealed record SourceFile(string Repository, string Path, string OldPath, ChangeKind Kind, int Added, int Removed, string Diff, string? Url);

public sealed class SourceGroup
{
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string Repository { get; init; }
    public required SourceMatch Match { get; init; }
    public string? Url { get; init; }
    public DateTime? Date { get; init; }
    public List<SourceFile> Files { get; } = new();
}

/// <param name="Incomplete">GitLab frenó alguna consulta: puede faltar información y el resultado no se guarda.</param>
public sealed record SourceResult(List<SourceGroup> Groups, List<string> Warnings, List<int> Numbers, bool Incomplete);

/// <summary>
/// Busca en GitLab (solo lectura) los archivos que cambió un ticket, combinando: enlaces y ramas anotados en sus
/// notas, merge requests que nombran su número y commits de cualquier rama cuyo mensaje lo nombra. Si nada indica el
/// repositorio (rama recién subida, sin merge request ni nota), lo busca por las ramas que nombran el número.
/// </summary>
public sealed partial class SourceFinder(GitLabClient gitlab)
{
    private const string LinkedInNote = "enlazado en una nota";
    private const int MaxMergeRequests = 12, MaxCommits = 30, MaxCommitProjects = 4, MaxChildren = 10, MaxSearchedProjects = 15;

    // actividad, proyectos y ramas ya consultados: recorrer tickets sin fuentes no repite las mismas preguntas
    private static readonly TimeSpan RecentFor = TimeSpan.FromMinutes(5);
    private readonly Dictionary<string, (DateTime At, object Value)> _recent = new();

    private readonly Dictionary<int, SourceResult> _cache = new();

    [GeneratedRegex(@"https?://[^/\s]+/(?<path>[^\s)\]""'<>|]+?)/-/merge_requests/(?<iid>\d+)")]
    private static partial Regex MergeRequestLink();

    [GeneratedRegex(@"https?://[^/\s]+/(?<path>[^\s)\]""'<>|]+?)/-/commit/(?<sha>[0-9a-f]{7,40})")]
    private static partial Regex CommitLink();

    // ramas que representan ambientes: un merge request que sale de ellas arrastra cambios de muchos tickets
    [GeneratedRegex(@"(?<!\d)\d{6}(?!\d)")]
    private static partial Regex TicketNumber();

    [GeneratedRegex(@"^(master|main|test|testing|preprod|prod|homo|develop([_\-/].*)?|release([_\-/].*)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex EnvironmentBranch();

    public bool IsConfigured => gitlab.IsConfigured;

    public void ClearCache()
    {
        _cache.Clear();
        _recent.Clear();
    }

    /// <summary>Olvida lo de ese ticket para volver a preguntar (también lo consultado hace poco: pudo haber un envío).</summary>
    public void Forget(int issueId)
    {
        _cache.Remove(issueId);
        _recent.Clear();
    }

    private sealed class Candidate
    {
        public required string Project { get; init; }
        public required GlMergeRequest Request { get; init; }
        public List<string> FoundBy { get; } = new();
        public bool NamesTicket;
    }

    public async Task<SourceResult> FindAsync(Issue issue, IProgress<string>? progress, CancellationToken ct)
    {
        if (_cache.TryGetValue(issue.Id, out var cached)) return cached;

        void OnWaiting(int seconds) => progress?.Report($"GitLab pidió una pausa por demasiadas consultas: reintento en {seconds} s…");
        gitlab.Waiting += OnWaiting;
        try { return await SearchAsync(issue, progress, ct); }
        finally { gitlab.Waiting -= OnWaiting; }
    }

    private async Task<SourceResult> SearchAsync(Issue issue, IProgress<string>? progress, CancellationToken ct)
    {
        var numbers = new List<int> { issue.Id };
        numbers.AddRange((issue.Children ?? new()).Select(c => c.Id).Take(MaxChildren));
        var mentions = new Regex($@"(?<!\d)(?:{string.Join('|', numbers)})(?!\d)");

        var warnings = new List<string>();
        var candidates = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
        var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var commits = new Dictionary<string, (string Project, GlCommit Commit)>(StringComparer.OrdinalIgnoreCase);
        var branches = new List<(string Project, string Branch, string? Origin)>();

        bool incomplete = false;

        async Task Try(string what, Func<Task> action)
        {
            try { await action(); }
            catch (GitLabBusyException ex) { incomplete = true; warnings.Add($"{what}: {ex.Message}"); }
            catch (InvalidOperationException ex) { warnings.Add($"{what}: {ex.Message}"); }
        }

        void AddCandidate(GlMergeRequest mr, string fallbackProject, string foundBy, bool namesTicket)
        {
            var full = mr.References?.Full;
            var project = full != null && full.Contains('!') ? full[..full.LastIndexOf('!')] : fallbackProject;
            if (project.Length == 0) return;
            var key = $"{project}!{mr.Iid}";
            if (!candidates.TryGetValue(key, out var c)) candidates[key] = c = new Candidate { Project = project, Request = mr };
            if (!c.FoundBy.Contains(foundBy)) c.FoundBy.Add(foundBy);
            c.NamesTicket |= namesTicket || mentions.IsMatch($"{mr.Title}\n{mr.Description}");
        }

        void AddCommit(string project, GlCommit commit)
        {
            // los merges traen los cambios de otras ramas: no sirven para saber qué cambió el ticket
            if (commit.ParentIds is { Count: > 1 }) return;
            commits.TryAdd($"{project}@{commit.Id}", (project, commit));
        }

        // 1) lo anotado en el ticket
        progress?.Report("Leyendo las notas del ticket…");
        var texts = (issue.Journals ?? new()).Select(j => j.Notes).Append(issue.Description).Where(t => !string.IsNullOrWhiteSpace(t)).Cast<string>().ToList();
        var links = texts.SelectMany(t => MergeRequestLink().Matches(t)).Select(m => (Project: m.Groups["path"].Value, Iid: long.Parse(m.Groups["iid"].Value))).Distinct().ToList();
        var commitLinks = texts.SelectMany(t => CommitLink().Matches(t)).Select(m => (Project: m.Groups["path"].Value, Sha: m.Groups["sha"].Value)).Distinct().ToList();
        foreach (var info in texts.Select(DevNoteParser.ParseText))
            if (info.Branch != null && info.ProjectPath is { } path && !branches.Any(b => b.Project == path && b.Branch == info.Branch))
                branches.Add((path, info.Branch, info.Origin));

        foreach (var (project, iid) in links)
            await Try($"!{iid}", async () =>
            {
                progress?.Report($"Merge request !{iid}…");
                var mr = await gitlab.GetMergeRequestAsync(project, iid, ct);
                if (mr != null) AddCandidate(mr, project, LinkedInNote, namesTicket: true);
                else warnings.Add($"!{iid} de {project} no existe o no tenés acceso.");
            });

        foreach (var (project, sha) in commitLinks)
            await Try($"commit {sha}", async () =>
            {
                var commit = await gitlab.GetCommitAsync(project, sha, ct);
                if (commit != null) AddCommit(project, commit);
            });

        var branchesWithoutRequest = new List<(string Project, string Branch, string? Origin)>();
        foreach (var b in branches)
            await Try($"rama {b.Branch}", async () =>
            {
                progress?.Report($"Rama {b.Branch}…");
                projects.Add(b.Project);
                var list = await gitlab.GetMergeRequestsFromBranchAsync(b.Project, b.Branch, ct);
                foreach (var mr in list) AddCandidate(mr, b.Project, "rama anotada", namesTicket: false);
                if (list.Count == 0) branchesWithoutRequest.Add(b);
            });

        // 2) merge requests de cualquier repositorio que nombran el número
        foreach (var n in numbers)
            await Try($"búsqueda de #{n}", async () =>
            {
                progress?.Report($"Buscando merge requests que nombren #{n}…");
                foreach (var mr in await gitlab.SearchMergeRequestsAsync(n.ToString(), ct))
                    if (mentions.IsMatch($"{mr.Title}\n{mr.Description}\n{mr.SourceBranch}"))
                        AddCandidate(mr, "", $"nombra #{n}", namesTicket: true);
            });

        var groups = new List<SourceGroup>();

        // 3) archivos de cada merge request
        var ordered = candidates.Values.OrderByDescending(c => c.Request.UpdatedAt).ToList();
        if (ordered.Count > MaxMergeRequests) warnings.Add($"Hay {ordered.Count} merge requests relacionados; se muestran los {MaxMergeRequests} más recientes.");
        foreach (var c in ordered.Take(MaxMergeRequests))
        {
            var mr = c.Request;
            projects.Add(c.Project);
            if (mr.SourceBranch != null && EnvironmentBranch().IsMatch(mr.SourceBranch))
            {
                warnings.Add($"{Short(c.Project)} !{mr.Iid} es un pasaje {mr.SourceBranch} → {mr.TargetBranch}: no se listan sus archivos porque trae cambios de otros tickets.");
                continue;
            }
            await Try($"!{mr.Iid}", async () =>
            {
                progress?.Report($"Archivos de {Short(c.Project)} !{mr.Iid}…");
                var own = await gitlab.GetMergeRequestCommitsAsync(c.Project, mr.Iid, ct);
                foreach (var commit in own.Where(x => mentions.IsMatch($"{x.Title}\n{x.Message}"))) AddCommit(c.Project, commit);

                // un título puede estar mal puesto: si no está enlazado en las notas y sus commits nombran solo otros
                // tickets, no se lo cuenta como propio
                var named = own.Where(x => x.ParentIds is not { Count: > 1 })
                    .SelectMany(x => TicketNumber().Matches(x.Title).Select(m => int.Parse(m.Value))).Distinct().ToList();
                bool contradicts = c.NamesTicket && !c.FoundBy.Contains(LinkedInNote) && named.Count > 0 && !named.Any(numbers.Contains);
                var reason = contradicts ? $"ojo: sus commits nombran {string.Join(", ", named.Take(3).Select(n => "#" + n))}"
                    : c.NamesTicket ? string.Join(", ", c.FoundBy) : "solo comparte la rama";
                if (contradicts)
                    warnings.Add($"{Short(c.Project)} !{mr.Iid} se titula \"{mr.Title}\" pero sus commits nombran otro ticket: conviene revisar el título.");
                var state = mr.State switch
                {
                    "merged" => $"mergeado {mr.MergedAt?.ToLocalTime():dd/MM/yy}",
                    "opened" => mr.IsDraft ? "borrador" : "abierto",
                    "closed" => "cerrado",
                    _ => mr.State,
                };
                var group = new SourceGroup
                {
                    Title = $"!{mr.Iid}  {mr.Title}",
                    Subtitle = $"{Short(c.Project)} · {state} · → {mr.TargetBranch} · {reason}",
                    Repository = c.Project,
                    Match = c.NamesTicket && !contradicts ? SourceMatch.MergeRequest : SourceMatch.Doubtful,
                    Url = mr.WebUrl,
                    Date = mr.MergedAt ?? mr.UpdatedAt,
                };
                var diffs = await gitlab.GetMergeRequestDiffsAsync(c.Project, mr.Iid, ct);
                group.Files.AddRange(diffs.Select(d => ToFile(c.Project, d, mr.WebUrl == null ? null : mr.WebUrl + "/diffs")));
                groups.Add(group);
            });
        }

        // 4) ramas anotadas que todavía no tienen merge request
        foreach (var b in branchesWithoutRequest)
            await Try($"rama {b.Branch}", async () =>
            {
                progress?.Report($"Cambios de la rama {b.Branch}…");
                var from = b.Origin?.Split(' ')[0] ?? (await gitlab.GetProjectAsync(b.Project, ct))?.DefaultBranch ?? "master";
                var compare = await gitlab.CompareAsync(b.Project, from, b.Branch, ct);
                if (compare == null)
                {
                    warnings.Add($"La rama {b.Branch} no existe en {Short(b.Project)} (¿borrada después del merge?).");
                    return;
                }
                foreach (var commit in compare.Commits.Where(x => mentions.IsMatch($"{x.Title}\n{x.Message}"))) AddCommit(b.Project, commit);
                var url = $"{gitlab.BaseUrl}/{b.Project}/-/compare/{from}...{b.Branch}";
                var group = new SourceGroup
                {
                    Title = $"Rama {b.Branch}", Subtitle = $"{Short(b.Project)} · sin merge request · contra {from}",
                    Repository = b.Project, Match = SourceMatch.MergeRequest, Url = url,
                };
                group.Files.AddRange(compare.Diffs.Select(d => ToFile(b.Project, d, url)));
                groups.Add(group);
            });

        // 5) sin nada que indique el repositorio (ni nota, ni enlace, ni merge request): se lo busca por las ramas
        var byBranch = new List<(string Project, string Branch)>();
        if (projects.Count == 0)
            await Try("búsqueda de ramas", async () =>
            {
                progress?.Report("Sin merge request ni nota: buscando ramas que nombren el ticket…");
                byBranch = await FindBranchesAsync(mentions, issue.CreatedOn.AddDays(-2), ct);
                foreach (var found in byBranch) projects.Add(found.Project);
            });

        // 6) commits de cualquier rama que nombran el ticket, en los repositorios ya identificados
        foreach (var project in projects.Take(MaxCommitProjects).ToList())
            await Try($"commits de {Short(project)}", async () =>
            {
                progress?.Report($"Commits de {Short(project)} que nombren el ticket…");
                foreach (var commit in await gitlab.GetCommitsSinceAsync(project, issue.CreatedOn.AddDays(-2), ct))
                    if (mentions.IsMatch($"{commit.Title}\n{commit.Message}")) AddCommit(project, commit);
            });

        foreach (var (project, branch) in byBranch.Where(b => !EnvironmentBranch().IsMatch(b.Branch)))
            warnings.Add(commits.Values.Any(c => c.Project == project)
                ? $"Sin merge request ni nota en el ticket: {Short(project)} se encontró por la rama {branch}."
                : $"La rama {branch} de {Short(project)} nombra el ticket, pero sus commits no: revisala en GitLab.");

        var chosen = commits.Values.OrderByDescending(x => x.Commit.CommittedDate).ToList();
        if (chosen.Count > MaxCommits) warnings.Add($"Hay {chosen.Count} commits que nombran el ticket; se muestran los {MaxCommits} más recientes.");
        foreach (var (project, commit) in chosen.Take(MaxCommits))
            await Try($"commit {commit.ShortId}", async () =>
            {
                progress?.Report($"Commit {commit.ShortId}…");
                var diffs = await gitlab.GetCommitDiffAsync(project, commit.Id, ct);
                var group = new SourceGroup
                {
                    Title = $"{commit.ShortId}  {commit.Title}",
                    Subtitle = $"{Short(project)} · {commit.CommittedDate?.ToLocalTime():dd/MM/yy HH:mm} · {commit.AuthorName}",
                    Repository = project, Match = SourceMatch.Commit, Url = commit.WebUrl, Date = commit.CommittedDate,
                };
                group.Files.AddRange(diffs.Select(d => ToFile(project, d, commit.WebUrl)));
                groups.Add(group);
            });

        var result = new SourceResult(
            groups.OrderBy(g => g.Match).ThenByDescending(g => g.Date).ToList(), warnings, numbers, incomplete);
        ct.ThrowIfCancellationRequested();
        if (!incomplete) _cache[issue.Id] = result; // incompleto: la próxima vez se vuelve a consultar
        return result;
    }

    /// <summary>
    /// Ramas que nombran el ticket (en su nombre o en su último commit): primero entre mis envíos, que alcanzan
    /// cualquier proyecto, y después en los proyectos donde soy miembro, para lo que hayan subido otros.
    /// </summary>
    private async Task<List<(string Project, string Branch)>> FindBranchesAsync(Regex mentions, DateTime since, CancellationToken ct)
    {
        var found = new List<(string Project, string Branch)>();
        void Add(string project, string branch)
        {
            if (!found.Contains((project, branch))) found.Add((project, branch));
        }

        var mine = await Recent("proyectos", () => gitlab.GetMyProjectsAsync(ct));
        foreach (var sent in await Recent($"envíos {since:yyyy-MM-dd}", () => gitlab.GetMyPushEventsAsync(since, ct)))
        {
            if (sent.PushData is not { RefType: "branch", Ref: { } branch } push || !mentions.IsMatch($"{branch}\n{push.CommitTitle}")) continue;
            var path = mine.FirstOrDefault(p => p.Id == sent.ProjectId)?.PathWithNamespace
                ?? (await gitlab.GetProjectAsync(sent.ProjectId.ToString(), ct))?.PathWithNamespace;
            if (path != null) Add(path, branch);
        }

        // solo proyectos con actividad desde que existe el ticket
        foreach (var project in mine.Where(p => p.LastActivityAt is not { } active || active >= since).Take(MaxSearchedProjects))
            foreach (var branch in await Recent("ramas " + project.PathWithNamespace, () => gitlab.GetBranchesAsync(project.PathWithNamespace, ct)))
                if (mentions.IsMatch($"{branch.Name}\n{branch.Commit?.Title}"))
                    Add(project.PathWithNamespace, branch.Name);
        return found;
    }

    private async Task<T> Recent<T>(string key, Func<Task<T>> ask) where T : class
    {
        if (_recent.TryGetValue(key, out var known) && DateTime.UtcNow - known.At < RecentFor) return (T)known.Value;
        var value = await ask();
        _recent[key] = (DateTime.UtcNow, value);
        return value;
    }

    private static string Short(string project) => project[(project.LastIndexOf('/') + 1)..];

    private static SourceFile ToFile(string project, GlDiff d, string? pageUrl)
    {
        var kind = d.NewFile ? ChangeKind.Added : d.DeletedFile ? ChangeKind.Deleted : d.RenamedFile ? ChangeKind.Renamed : ChangeKind.Modified;
        var diff = d.Diff ?? "";
        int added = 0, removed = 0;
        foreach (var line in diff.Split('\n'))
        {
            if (line.StartsWith('+')) added++;
            else if (line.StartsWith('-')) removed++;
        }
        if (diff.Length == 0 && (d.TooLarge || d.Collapsed)) diff = "(GitLab no envía las diferencias de este archivo por su tamaño: abrilo en GitLab)";
        // el ancla de GitLab para un archivo es el SHA-1 de su ruta
        var url = pageUrl == null ? null : $"{pageUrl}#{Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(d.NewPath))).ToLowerInvariant()}";
        return new SourceFile(project, d.NewPath, d.OldPath, kind, added, removed, diff, url);
    }
}
