using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace RedmineGestor.Services;

public sealed class GlPipeline
{
    public long Id { get; set; }
    public string Status { get; set; } = "";
    public string? WebUrl { get; set; }
    public string? Ref { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public sealed class GlMergeRequest
{
    public long Iid { get; set; }
    public string Title { get; set; } = "";
    public string State { get; set; } = "";
    public bool Draft { get; set; }
    public bool WorkInProgress { get; set; }
    public string? SourceBranch { get; set; }
    public string? TargetBranch { get; set; }
    public string? WebUrl { get; set; }
    public string? DetailedMergeStatus { get; set; }
    public string? MergeStatus { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? MergedAt { get; set; }
    public GlPipeline? HeadPipeline { get; set; }
    public GlPipeline? Pipeline { get; set; }
    public long ProjectId { get; set; }
    public string? Description { get; set; }
    public GlReferences? References { get; set; }
    public bool IsDraft => Draft || WorkInProgress;
}

public sealed class GlReferences
{
    /// <summary>"grupo/proyecto!211".</summary>
    public string? Full { get; set; }
}

public sealed class GlCommit
{
    public string Id { get; set; } = "";
    public string ShortId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Message { get; set; }
    public List<string>? ParentIds { get; set; }
    public string? AuthorName { get; set; }
    public DateTime? CommittedDate { get; set; }
    public string? WebUrl { get; set; }
}

public sealed class GlDiff
{
    public string OldPath { get; set; } = "";
    public string NewPath { get; set; } = "";
    public bool NewFile { get; set; }
    public bool RenamedFile { get; set; }
    public bool DeletedFile { get; set; }
    public string? Diff { get; set; }
    public bool Collapsed { get; set; }
    public bool TooLarge { get; set; }
}

public sealed class GlCompare
{
    public List<GlCommit> Commits { get; set; } = new();
    public List<GlDiff> Diffs { get; set; } = new();
}

public sealed class GlProject
{
    public long Id { get; set; }
    public string PathWithNamespace { get; set; } = "";
    public string? WebUrl { get; set; }
    public string? DefaultBranch { get; set; }
    public DateTime? LastActivityAt { get; set; }
}

/// <summary>Un envío (push) propio, como lo informa la actividad de GitLab.</summary>
public sealed class GlEvent
{
    public long ProjectId { get; set; }
    public GlPushData? PushData { get; set; }
}

public sealed class GlPushData
{
    /// <summary>Nombre de la rama o de la etiqueta.</summary>
    public string? Ref { get; set; }
    public string? RefType { get; set; }
    public string? CommitTitle { get; set; }
}

public sealed class GlBranch
{
    public string Name { get; set; } = "";
    public bool Merged { get; set; }
    public GlCommit? Commit { get; set; }
    public string? WebUrl { get; set; }
}

public sealed class GlJob
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Stage { get; set; } = "";
    public string Status { get; set; } = "";
    public string? WebUrl { get; set; }
}

public sealed class GlDeployment
{
    public long Id { get; set; }
    public string? Ref { get; set; }
    public string? Status { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public sealed class GlEnvironment
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string? State { get; set; }
    public string? ExternalUrl { get; set; }
    public GlDeployment? LastDeployment { get; set; }
}

/// <summary>GitLab siguió respondiendo 429 aun después de esperar.</summary>
public sealed class GitLabBusyException() : InvalidOperationException("GitLab siguió respondiendo 429 Too Many Requests (demasiadas consultas seguidas).");

/// <summary>
/// Cliente de la API v4 de GitLab en SOLO LECTURA (únicamente GET). El token lo carga el usuario en un archivo
/// "PRIVATE-TOKEN: &lt;token&gt;"; si no existe, la app lo indica en el panel de trabajo.
/// </summary>
public sealed class GitLabClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = RedmineClient.Json;
    private readonly HttpClient _http;

    public bool IsConfigured { get; }
    public string BaseUrl { get; }


    public GitLabClient(AppConfig config)
    {
        var url = config.GitLabUrl.Trim().TrimEnd('/');
        bool configured = url.Length > 0;
        if (!configured) url = "https://sin-configurar.invalid";
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[7..];
        BaseUrl = url;

        var handler = new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All };
        _http = new HttpClient(handler) { BaseAddress = new Uri(url + "/api/v4/"), Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (configured && Secrets.TryGitLab(config, out var name, out var value))
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation(name, value);
            IsConfigured = true;
        }
    }

    private static string P(string projectPath) => Uri.EscapeDataString(projectPath);

    // GitLab limita las consultas por minuto: las esperas suman más de un minuto para que se renueve el cupo
    private static readonly int[] RetrySeconds = { 10, 20, 35 };

    /// <summary>Se va a esperar esa cantidad de segundos porque GitLab respondió 429.</summary>
    public event Action<int>? Waiting;

    /// <summary>GET que, ante un 429, espera lo que pida GitLab (o los tiempos de arriba) y reintenta.</summary>
    private async Task<HttpResponseMessage> SendAsync(string relative, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            var resp = await _http.GetAsync(relative, ct).ConfigureAwait(false);
            if (resp.StatusCode != HttpStatusCode.TooManyRequests) return resp;
            var asked = resp.Headers.RetryAfter?.Delta?.TotalSeconds;
            resp.Dispose();
            if (attempt >= RetrySeconds.Length) throw new GitLabBusyException();
            int seconds = asked is { } s ? Math.Clamp((int)Math.Ceiling(s), 1, 60) : RetrySeconds[attempt];
            Waiting?.Invoke(seconds);
            await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
        }
    }

    private async Task<T?> GetAsync<T>(string relative, CancellationToken ct) where T : class
    {
        using var resp = await SendAsync(relative, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitLab respondió {(int)resp.StatusCode} {resp.ReasonPhrase}.");
        await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<T>(s, Json, ct).ConfigureAwait(false);
    }

    public Task<GlBranch?> GetBranchAsync(string projectPath, string branch, CancellationToken ct = default)
        => GetAsync<GlBranch>($"projects/{P(projectPath)}/repository/branches/{Uri.EscapeDataString(branch)}", ct);

    public Task<GlMergeRequest?> GetMergeRequestAsync(string projectPath, long iid, CancellationToken ct = default)
        => GetAsync<GlMergeRequest>($"projects/{P(projectPath)}/merge_requests/{iid}", ct);

    /// <summary>El merge request más reciente que sale de esa rama (cualquier estado).</summary>
    public async Task<GlMergeRequest?> GetLatestMergeRequestForBranchAsync(string projectPath, string branch, CancellationToken ct = default)
    {
        var list = await GetAsync<List<GlMergeRequest>>($"projects/{P(projectPath)}/merge_requests?source_branch={Uri.EscapeDataString(branch)}&order_by=updated_at&sort=desc&per_page=1", ct).ConfigureAwait(false);
        var first = list?.FirstOrDefault();
        return first == null ? null : await GetMergeRequestAsync(projectPath, first.Iid, ct).ConfigureAwait(false) ?? first;
    }

    public Task<List<GlJob>?> GetPipelineJobsAsync(string projectPath, long pipelineId, CancellationToken ct = default)
        => GetAsync<List<GlJob>>($"projects/{P(projectPath)}/pipelines/{pipelineId}/jobs?per_page=100", ct);

    public Task<List<GlEnvironment>?> GetEnvironmentsAsync(string projectPath, CancellationToken ct = default)
        => GetAsync<List<GlEnvironment>>($"projects/{P(projectPath)}/environments?per_page=50", ct);

    // ── archivos fuentes (pestaña "Fuentes") ───────────────────────────────
    // "project" es el id numérico o la ruta "grupo/proyecto"

    /// <summary>Todas las páginas de una lista (de a 100), con un tope.</summary>
    private async Task<List<T>> GetPagesAsync<T>(string relative, int maxPages, CancellationToken ct)
    {
        var all = new List<T>();
        char sep = relative.Contains('?') ? '&' : '?';
        for (int page = 1; page <= maxPages; page++)
        {
            var list = await GetAsync<List<T>>($"{relative}{sep}per_page=100&page={page}", ct).ConfigureAwait(false);
            if (list == null) break;
            all.AddRange(list);
            if (list.Count < 100) break;
        }
        return all;
    }

    /// <summary>Mis envíos posteriores a esa fecha, en cualquier proyecto.</summary>
    public Task<List<GlEvent>> GetMyPushEventsAsync(DateTime after, CancellationToken ct = default)
        => GetPagesAsync<GlEvent>($"events?action=pushed&after={after:yyyy-MM-dd}", 3, ct);

    /// <summary>Los proyectos donde soy miembro, los de actividad más reciente primero.</summary>
    public Task<List<GlProject>> GetMyProjectsAsync(CancellationToken ct = default)
        => GetPagesAsync<GlProject>("projects?membership=true&simple=true&order_by=last_activity_at", 1, ct);

    public Task<List<GlBranch>> GetBranchesAsync(string project, CancellationToken ct = default)
        => GetPagesAsync<GlBranch>($"projects/{P(project)}/repository/branches", 5, ct);

    public Task<GlProject?> GetProjectAsync(string project, CancellationToken ct = default)
        => GetAsync<GlProject>($"projects/{P(project)}", ct);

    /// <summary>Merge requests de cualquier repositorio que nombran el texto en el título o la descripción.</summary>
    public Task<List<GlMergeRequest>> SearchMergeRequestsAsync(string text, CancellationToken ct = default)
        => GetPagesAsync<GlMergeRequest>($"merge_requests?scope=all&state=all&search={Uri.EscapeDataString(text)}&in=title,description", 1, ct);

    public Task<List<GlMergeRequest>> GetMergeRequestsFromBranchAsync(string project, string branch, CancellationToken ct = default)
        => GetPagesAsync<GlMergeRequest>($"projects/{P(project)}/merge_requests?state=all&source_branch={Uri.EscapeDataString(branch)}", 1, ct);

    public Task<List<GlCommit>> GetMergeRequestCommitsAsync(string project, long iid, CancellationToken ct = default)
        => GetPagesAsync<GlCommit>($"projects/{P(project)}/merge_requests/{iid}/commits", 3, ct);

    public Task<List<GlDiff>> GetMergeRequestDiffsAsync(string project, long iid, CancellationToken ct = default)
        => GetPagesAsync<GlDiff>($"projects/{P(project)}/merge_requests/{iid}/diffs", 5, ct);

    /// <summary>Commits de todas las ramas desde una fecha (la búsqueda de GitLab solo mira la rama principal).</summary>
    public Task<List<GlCommit>> GetCommitsSinceAsync(string project, DateTime since, CancellationToken ct = default)
        => GetPagesAsync<GlCommit>($"projects/{P(project)}/repository/commits?all=true&since={Uri.EscapeDataString(since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"))}", 8, ct);

    public Task<GlCommit?> GetCommitAsync(string project, string sha, CancellationToken ct = default)
        => GetAsync<GlCommit>($"projects/{P(project)}/repository/commits/{Uri.EscapeDataString(sha)}", ct);

    public Task<List<GlDiff>> GetCommitDiffAsync(string project, string sha, CancellationToken ct = default)
        => GetPagesAsync<GlDiff>($"projects/{P(project)}/repository/commits/{Uri.EscapeDataString(sha)}/diff", 3, ct);

    /// <summary>Lo que la rama cambió respecto de su origen.</summary>
    public Task<GlCompare?> CompareAsync(string project, string from, string to, CancellationToken ct = default)
        => GetAsync<GlCompare>($"projects/{P(project)}/repository/compare?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}", ct);

    public void Dispose() => _http.Dispose();
}
