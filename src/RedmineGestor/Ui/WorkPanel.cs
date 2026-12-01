using RedmineGestor.Models;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Panel derecho: datos de trabajo del ticket. Carpeta local, bloque "Desarrollo" de las notas, rama y merge
/// request en GitLab (si hay token) y estado de publicación por ambiente.
/// </summary>
public sealed class WorkPanel : UserControl
{
    private readonly FlowLayoutPanel _flow = new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
        BackColor = Theme.Back, Padding = new Padding(10, 10, 4, 10),
    };

    private readonly InfoCard _folderCard = new("Carpeta local", "LOCAL", Theme.Up);
    private readonly InfoCard _devCard = new("Desarrollo", "NOTA", Theme.Violet);
    private readonly InfoCard _gitCard = new("GitLab", "NUBE", Theme.AccentSoft);
    private readonly InfoCard _envCard = new("Ambientes", "ORIGEN A DEFINIR", Theme.Amber);

    private readonly AppConfig _cfg;
    private readonly GitLabClient _gitlab;
    private Issue? _issue;
    private DevInfo _dev = new();
    private GlMergeRequest? _mr;
    private List<GlEnvironment>? _envs;
    private CancellationTokenSource? _cts;

    public event EventHandler<string>? Status;

    public WorkPanel(AppConfig cfg, GitLabClient gitlab)
    {
        _cfg = cfg;
        _gitlab = gitlab;
        BackColor = Theme.Back;
        _flow.Controls.AddRange(new Control[] { _folderCard, _devCard, _gitCard, _envCard });
        _flow.Resize += (_, _) => FitCards();
        Controls.Add(_flow);
        ShowEmpty();
    }

    private void FitCards()
    {
        // se deja siempre lugar para la barra vertical, así nunca aparece la horizontal
        int w = _flow.Width - _flow.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth;
        if (w < 100) return;
        _flow.SuspendLayout();
        _flow.AutoScroll = false; // al reactivarlo se recalcula el área desplazable desde cero
        foreach (Control c in _flow.Controls)
            if (c is InfoCard card) card.Fit(w);
        _flow.AutoScroll = true;
        _flow.ResumeLayout();
    }

    private void ShowEmpty()
    {
        foreach (var c in new[] { _folderCard, _devCard, _gitCard, _envCard }) c.ClearBody();
        _folderCard.AddText("Elegí un ticket.");
        FitCards();
    }

    public void SetIssue(Issue? issue)
    {
        _cts?.Cancel();
        _issue = issue;
        _mr = null;
        _envs = null;
        if (issue == null) { ShowEmpty(); return; }
        _dev = DevNoteParser.Parse(issue);
        RenderFolder();
        RenderDev();
        RenderEnvironments();
        _ = LoadGitLabAsync();
    }

    // ── carpeta local ──────────────────────────────────────────────────────

    public void RefreshFolder()
    {
        if (_issue == null) return;
        RenderFolder();
        FitCards();
    }

    private void RenderFolder()
    {
        var issue = _issue!;
        var folder = _cfg.WorkFolderFor(issue.Id);
        bool exists = Directory.Exists(folder);
        _folderCard.ClearBody();
        _folderCard.Accent = exists ? Theme.Mix(Theme.Up, 170, Theme.Back) : Theme.Border;
        _folderCard.AddRow("Ruta", folder, onClick: exists ? () => DarkControls.Shell(folder) : null);

        var open = DarkControls.Button("Abrir carpeta", primary: true);
        open.Click += (_, _) => DarkControls.Shell(folder);
        var create = DarkControls.Button("Crear carpeta");
        create.Click += (_, _) => CreateFolder();
        var refresh = DarkControls.Button("↻");
        refresh.Click += (_, _) => RefreshFolder();

        if (exists)
        {
            var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(folder, f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            var byType = files.GroupBy(f => Path.GetExtension(f).TrimStart('.').ToLowerInvariant())
                .OrderByDescending(g => g.Count()).Take(5).Select(g => $"{g.Count()} {(g.Key.Length == 0 ? "sin ext." : g.Key)}");
            _folderCard.AddRow("Contenido", files.Count == 0 ? "vacía" : $"{files.Count} archivos · {string.Join(", ", byType)}");
            if (files.Count > 0) _folderCard.AddControl(FileList(folder, files));
            _folderCard.AddButtons(open, refresh);
        }
        else
        {
            _folderCard.AddText("Todavía no existe. Se crea con las subcarpetas docs, sql, img y adjuntos y un README con los datos del ticket.");
            _folderCard.AddButtons(create, refresh);
        }
    }

    // una lista nueva cada vez: al vaciar la tarjeta se descarta todo lo que tenía
    private static ListBox FileList(string folder, List<string> files)
    {
        var list = new ListBox
        {
            BorderStyle = BorderStyle.None, BackColor = Theme.Back, ForeColor = Theme.Text, Font = Theme.Small,
            IntegralHeight = false, HorizontalScrollbar = true, Height = Math.Min(160, Math.Max(40, files.Count * 16 + 4)),
        };
        list.Items.AddRange(files.Cast<object>().ToArray());
        list.DoubleClick += (_, _) =>
        {
            if (list.SelectedItem is string rel) DarkControls.Shell(Path.Combine(folder, rel));
        };
        return list;
    }

    private void CreateFolder()
    {
        if (_issue == null) return;
        var folder = _cfg.WorkFolderFor(_issue.Id);
        try
        {
            foreach (var sub in new[] { "docs", "sql", "img", "adjuntos" }) Directory.CreateDirectory(Path.Combine(folder, sub));
            var readme = Path.Combine(folder, "README.txt");
            if (!File.Exists(readme))
                File.WriteAllText(readme,
                    $"#{_issue.Id} {_issue.Subject}\r\n{_cfg.RedmineUrl.TrimEnd('/')}/issues/{_issue.Id}\r\n" +
                    $"Proyecto: {_issue.ProjectName}\r\nTipo: {_issue.TrackerName}\r\nCreada: {DateTime.Now:dd/MM/yyyy HH:mm}\r\n" +
                    (_dev.Branch != null ? $"Rama: {_dev.Branch}\r\n" : "") + (_dev.MergeRequestUrl != null ? $"MR: {_dev.MergeRequestUrl}\r\n" : ""));
            Status?.Invoke(this, $"Carpeta creada: {folder}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"No se pudo crear la carpeta:\n{ex.Message}", "Carpeta de trabajo", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        RefreshFolder();
    }

    // ── bloque Desarrollo ──────────────────────────────────────────────────

    private void RenderDev()
    {
        _devCard.ClearBody();
        if (_dev.IsEmpty)
        {
            _devCard.Accent = Theme.Border;
            _devCard.AddText("No hay un bloque \"Desarrollo\" en las notas (Origin / Branch / Repositorio / Merge Request).");
            return;
        }
        _devCard.Accent = Theme.Mix(Theme.Violet, 170, Theme.Back);
        if (_dev.Origin != null) _devCard.AddRow("Origin", _dev.Origin);
        if (_dev.Branch != null) _devCard.AddRow("Rama", _dev.Branch, Theme.TextMain);
        if (_dev.Repository != null) _devCard.AddRow("Repositorio", _dev.ProjectPath ?? _dev.Repository, onClick: () => DarkControls.Shell(_dev.Repository));
        if (_dev.MergeRequestUrl != null) _devCard.AddRow("Merge request", _dev.MergeRequestIid is int iid ? $"!{iid}" : _dev.MergeRequestUrl, onClick: () => DarkControls.Shell(_dev.MergeRequestUrl));
        if (_dev.Applications.Count > 0) _devCard.AddRow("Aplicaciones", string.Join(", ", _dev.Applications));
        _devCard.AddText("Fuente: " + _dev.Source);
    }

    // ── GitLab ─────────────────────────────────────────────────────────────

    private async Task LoadGitLabAsync()
    {
        _gitCard.ClearBody();
        _gitCard.Accent = Theme.Border;
        if (!_gitlab.IsConfigured)
        {
            _gitCard.Badge = "SIN TOKEN";
            _gitCard.BadgeColor = Theme.Amber;
            _gitCard.AddText("Falta el token de GitLab (solo lectura). Cuando lo cargues, acá se ven la rama, el último merge request, si es borrador y el estado del pipeline/Sonar.");
            _gitCard.AddRow("Cargarlo en", "Configuración → Conexiones y claves…", Theme.TextMain);
            FitCards();
            return;
        }
        _gitCard.Badge = "NUBE";
        _gitCard.BadgeColor = Theme.AccentSoft;
        var path = _dev.ProjectPath;
        if (path == null)
        {
            _gitCard.AddText("No se conoce el repositorio: falta el bloque \"Desarrollo\" o el campo Link a Repositorio.");
            FitCards();
            return;
        }

        _gitCard.AddText("Consultando GitLab…");
        FitCards();
        var cts = new CancellationTokenSource();
        _cts = cts;
        var issueId = _issue!.Id;
        try
        {
            GlBranch? branch = _dev.Branch != null ? await _gitlab.GetBranchAsync(path, _dev.Branch, cts.Token) : null;
            GlMergeRequest? mr = _dev.MergeRequestIid is int iid
                ? await _gitlab.GetMergeRequestAsync(path, iid, cts.Token)
                : _dev.Branch != null ? await _gitlab.GetLatestMergeRequestForBranchAsync(path, _dev.Branch, cts.Token) : null;
            GlJob? sonar = null;
            var pipe = mr?.HeadPipeline ?? mr?.Pipeline;
            if (pipe != null)
            {
                var jobs = await _gitlab.GetPipelineJobsAsync(path, pipe.Id, cts.Token);
                sonar = jobs?.FirstOrDefault(j => j.Name.Contains("sonar", StringComparison.OrdinalIgnoreCase) || j.Stage.Contains("sonar", StringComparison.OrdinalIgnoreCase));
            }
            List<GlEnvironment>? envs = null;
            try { envs = await _gitlab.GetEnvironmentsAsync(path, cts.Token); } catch { /* sin permiso para environments */ }
            if (cts.IsCancellationRequested || _issue?.Id != issueId) return;

            _mr = mr;
            _envs = envs;
            _gitCard.ClearBody();
            if (branch != null)
            {
                _gitCard.AddRow("Rama", branch.Name + (branch.Merged ? " (mergeada)" : ""), Theme.TextMain, branch.WebUrl != null ? () => DarkControls.Shell(branch.WebUrl!) : null);
                if (branch.Commit != null)
                    _gitCard.AddRow("Último commit", $"{branch.Commit.ShortId} · {branch.Commit.Title} · {branch.Commit.CommittedDate?.ToLocalTime():dd/MM HH:mm}");
            }
            else if (_dev.Branch != null) _gitCard.AddRow("Rama", $"{_dev.Branch} — no existe en GitLab (¿borrada tras el merge?)", Theme.Amber);

            if (mr != null)
            {
                var color = mr.State switch { "merged" => Theme.Up, "opened" => mr.IsDraft ? Theme.Amber : Theme.AccentSoft, "closed" => Theme.Down, _ => Theme.Text };
                _gitCard.AddRow("Merge request", $"!{mr.Iid} {mr.Title}", onClick: mr.WebUrl != null ? () => DarkControls.Shell(mr.WebUrl!) : null);
                _gitCard.AddRow("Estado", StateText(mr) + (mr.IsDraft ? " · BORRADOR (draft)" : ""), color);
                _gitCard.AddRow("Destino", $"{mr.SourceBranch} → {mr.TargetBranch}");
                if (mr.DetailedMergeStatus != null && mr.State == "opened") _gitCard.AddRow("Mergeable", mr.DetailedMergeStatus);
                if (pipe != null)
                    _gitCard.AddRow("Pipeline", $"#{pipe.Id} {PipeText(pipe.Status)}", PipeColor(pipe.Status), pipe.WebUrl != null ? () => DarkControls.Shell(pipe.WebUrl!) : null);
                _gitCard.AddRow("Sonar", sonar != null ? $"{sonar.Name}: {PipeText(sonar.Status)}" : "sin job de Sonar en el pipeline", sonar != null ? PipeColor(sonar.Status) : Theme.TextDim,
                    sonar?.WebUrl != null ? () => DarkControls.Shell(sonar.WebUrl!) : null);
                _gitCard.Accent = Theme.Mix(color, 170, Theme.Back);
            }
            else _gitCard.AddRow("Merge request", "no encontrado", Theme.TextDim);
            Status?.Invoke(this, "GitLab actualizado");
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (_issue?.Id != issueId) return;
            _gitCard.ClearBody();
            _gitCard.AddText("No se pudo consultar GitLab: " + ex.Message, Theme.Down);
        }
        RenderEnvironments();
        FitCards();
    }

    private static string StateText(GlMergeRequest mr) => mr.State switch
    {
        "opened" => "abierto",
        "merged" => $"mergeado {mr.MergedAt?.ToLocalTime():dd/MM/yyyy HH:mm}",
        "closed" => "cerrado",
        "locked" => "bloqueado",
        _ => mr.State,
    };

    private static string PipeText(string s) => s switch
    {
        "success" => "OK",
        "failed" => "falló",
        "running" => "corriendo",
        "pending" => "pendiente",
        "canceled" => "cancelado",
        "skipped" => "omitido",
        "manual" => "manual",
        "created" => "creado",
        _ => s,
    };

    private static Color PipeColor(string s) => s switch
    {
        "success" => Theme.Up,
        "failed" => Theme.Down,
        "running" or "pending" or "created" => Theme.AccentSoft,
        "manual" => Theme.Amber,
        _ => Theme.TextDim,
    };

    // ── ambientes ──────────────────────────────────────────────────────────

    private void RenderEnvironments()
    {
        if (_issue == null) return;
        _envCard.ClearBody();
        var list = EnvironmentStatusService.Build(_cfg, _issue, _dev, _mr, _envs);
        foreach (var e in list)
        {
            var (mark, color) = e.State switch
            {
                EnvState.Published => ("● publicado", Theme.Up),
                EnvState.Pending => ("◐ pendiente", Theme.Amber),
                _ => ("○ sin datos", Theme.TextDim),
            };
            var detail = e.State == EnvState.Unknown && e.Detail == "sin datos" ? mark : $"{mark} · {e.Detail}" + (e.Source.Length > 0 ? $" ({e.Source})" : "");
            _envCard.AddRow(e.Name, detail, color);
        }
        _envCard.AddText("Hoy se infiere del estado del ticket y de los campos de pasaje de Redmine y, con token, de los environments de GitLab. Falta definir la fuente oficial.");
    }
}
