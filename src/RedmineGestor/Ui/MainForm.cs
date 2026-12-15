using System.Diagnostics;
using System.Runtime.InteropServices;
using RedmineGestor.Models;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Ventana principal. Izquierda: árbol de tickets. Centro: detalle y, abajo, adjuntos. Derecha: panel de trabajo y
/// vista previa. La pestaña Tablero reemplaza la vista de árbol por la grilla general con filtros. Solo lectura, salvo la edición confirmada de campos del ticket.
/// </summary>
public sealed class MainForm : Form
{
    private const int MaxRecentSearches = 12;


    private readonly AppConfig _cfg;
    private readonly RedmineClient _client;
    private readonly GitLabClient _gitlab;
    private readonly IssueRepository _repo;

    private readonly ToolStrip _tools = new() { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(8, 4, 8, 4), ImageScalingSize = new Size(16, 16) };
    private readonly ToolStripButton _btnRefresh = new("↻  Actualizar") { ToolTipText = "Volver a leer Redmine (F5)" };
    private readonly ToolStripButton _btnTree = new("Árbol") { Checked = true, ToolTipText = "Árbol y detalle (Ctrl+1)" };
    private readonly ToolStripButton _btnBoard = new("Tablero") { ToolTipText = "Tablero general con filtros (Ctrl+2)" };
    private readonly ToolStripComboBox _scope = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110, FlatStyle = FlatStyle.Flat, ToolTipText = "Qué tickets se listan en el árbol y el tablero" };
    private readonly ToolStripComboBox _scopeTarget = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250, FlatStyle = FlatStyle.Flat, Visible = false };
    private readonly ToolStripButton _btnClosed = new("Con cerrados") { CheckOnClick = true, Visible = false, ToolTipText = "Incluir los tickets cerrados del agrupador" };
    private readonly ToolStripComboBox _group = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100, FlatStyle = FlatStyle.Flat };
    private readonly ToolStripComboBox _search = new()
    {
        DropDownStyle = ComboBoxStyle.DropDown, AutoSize = false, Width = 280, FlatStyle = FlatStyle.Flat, MaxDropDownItems = MaxRecentSearches,
        ToolTipText = "Filtrar por número o texto (Ctrl+F). Enter busca en todo Redmine; ▾ muestra las búsquedas recientes",
    };
    private readonly ToolStripButton _btnClearSearch = new("✕") { ToolTipText = "Borrar la búsqueda (Esc)", Enabled = false };
    private readonly ToolStripButton _btnOpen = new("Abrir en Redmine ↗");
    private readonly ToolStripButton _btnBack = new("\uE72B") { Enabled = false }, _btnForward = new("\uE72A") { Enabled = false };
    private readonly Font _arrows = new("Segoe MDL2 Assets", 10F);
    private readonly List<int> _visited = new(); // tickets vistos, para ir atrás y adelante
    private int _visitedAt = -1;
    // empuja las flechas hasta el divisor que separa el panel central del derecho
    private readonly ToolStripLabel _historyGap = new() { AutoSize = false, Width = 0, Margin = Padding.Empty };
    private bool _aligning;
    private readonly ToolStripButton _btnFollow = new("＋ Seguir…") { ToolTipText = "Seguir tickets que no están asignados a mí (lista local, no escribe en Redmine)" };
    private readonly ToolStripDropDownButton _btnConfig = new("Configuración");
    private readonly ToolStripLabel _who = new() { Alignment = ToolStripItemAlignment.Right, ForeColor = Theme.TextDim };

    private readonly StatusStrip _statusBar = new() { SizingGrip = false };
    private readonly LoadBar _loadBar = new();
    private ToolStripControlHost _progress = null!;
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.TextDim };
    private readonly ToolStripStatusLabel _count = new() { ForeColor = Theme.TextDim };
    private readonly ToolStripStatusLabel _gitState = new() { ForeColor = Theme.TextDim };

    private readonly SplitContainer _main = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, SplitterWidth = 5 };
    private readonly SplitContainer _rightSplit = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2, SplitterWidth = 5 };
    private readonly SplitContainer _centerSplit = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2, SplitterWidth = 5 };
    private readonly SectionHeader _treeHeader = new("Mis tickets");
    private readonly IssueTreeView _tree = new() { Dock = DockStyle.Fill };
    private readonly IssueDetailPanel _detail;
    private readonly AttachmentsPanel _attachments;
    private readonly WorkPanel _work;
    private readonly PreviewPane _preview;
    private readonly SourceFinder _finder;
    private readonly SourcesPane _sources;
    private readonly RightPanel _right;
    private readonly ReadAloudButtons _readAloud;
    private readonly SummaryPanel _summary;
    private readonly SplitContainer _summarySplit; // vista previa arriba, resumen abajo
    private bool _summaryPlaced;
    private string _detailReading = "";   // "desc" o "nota:N" mientras se lee algo del detalle
    private readonly Button _summaryButton;
    private readonly BoardView _board = new() { Dock = DockStyle.Fill, Visible = false };

    private enum ScopeKind { Mios, Agrupadores, Proyecto, Todos }

    private sealed record ScopeItem(int Id, string Text)
    {
        public override string ToString() => Text;
    }

    private const int AllProjects = -1;

    private CancellationTokenSource? _detailCts;
    private CancellationTokenSource? _loadCts;
    private bool _mineLoaded;
    private string _loadingText = "";
    private string _query = "";          // búsqueda ejecutada en el alcance "Todos"
    private bool _scopeEventsOff;
    private bool _searchEventsOff;
    private ScopeKind? _targetKind;      // a qué alcance pertenecen los ítems del segundo combo
    private readonly ViewState _view = ViewState.Load(); // cómo quedó la pantalla la vez anterior
    private bool _viewRestored;          // recién entonces se puede guardar sin perder lo anterior
    private bool _summaryOpen;           // Visible no sirve: da false mientras la pestaña no está a la vista
    private bool _userChose;             // el usuario ya eligió un ticket: no reponerle el anterior

    private ScopeKind Kind => (ScopeKind)Math.Max(0, _scope.SelectedIndex);
    private bool Loading => _loadCts != null;

    public MainForm(AppConfig cfg)
    {
        _cfg = cfg;
        _client = new RedmineClient(cfg);
        _gitlab = new GitLabClient(cfg);
        _repo = new IssueRepository(_client, cfg);
        var cache = new AttachmentCache(_client);
        _detail = new IssueDetailPanel(_repo, cfg) { Dock = DockStyle.Fill };
        _attachments = new AttachmentsPanel(cache, cfg) { Dock = DockStyle.Fill };
        _work = new WorkPanel(cfg, _gitlab);
        _preview = new PreviewPane(cache, cfg);
        _finder = new SourceFinder(_gitlab);
        _sources = new SourcesPane(_finder, cfg);
        _right = new RightPanel(("Trabajo", _work), ("Vista previa", _preview), ("Fuentes", _sources)) { Dock = DockStyle.Fill };
        _readAloud = new ReadAloudButtons(_preview, cfg);
        _right.AddTabActions(1, _readAloud);
        _summary = new SummaryPanel(_preview, cfg);
        _summarySplit = _preview.AttachBottomPanel(_summary);
        _summaryButton = _readAloud.AddButton("\uE8FD", "Resumen del documento");
        _tree.DormantDays = _board.DormantDays = cfg.DormantDays;
        ApplyTreeColor();

        Text = "Gestor Redmine";
        using (var icon = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico")!)
            Icon = new Icon(icon);
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1600, 960);
        MinimumSize = new Size(1100, 650);
        WindowState = FormWindowState.Maximized;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Font = Theme.UiFont;
        KeyPreview = true;

        BuildToolbar();
        BuildLayout();
        BuildStatusBar();
        WireEvents();
    }

    // ── construcción ───────────────────────────────────────────────────────

    private void BuildToolbar()
    {
        _tools.Renderer = Theme.Renderer;
        _tools.BackColor = Theme.Panel;
        _tools.ForeColor = Theme.Text;
        _tools.Font = Theme.UiFont;
        var title = new ToolStripLabel("GESTOR REDMINE") { Font = Theme.Bold, ForeColor = Theme.TextMain, Margin = new Padding(0, 1, 14, 2) };
        foreach (var c in new[] { _scope, _scopeTarget, _group, _search })
        {
            c.ComboBox.BackColor = Theme.Control;
            c.ComboBox.ForeColor = Theme.Text;
        }
        _group.Items.AddRange(Enum.GetNames<GroupMode>());
        _group.SelectedIndex = Math.Max(0, _group.Items.IndexOf(_view.GroupMode));
        FillRecentSearches();

        _btnConfig.DropDownItems.Add("Conexiones y claves…", null, (_, _) => EditConnections());
        _btnConfig.DropDownItems.Add("Abrir config.json", null, (_, _) => DarkControls.Shell(AppConfig.ConfigPath));
        _btnConfig.DropDownItems.Add("Abrir carpeta de configuración", null, (_, _) => DarkControls.Shell(AppConfig.ConfigDir));
        _btnConfig.DropDownItems.Add("Abrir carpeta raíz de trabajo", null, (_, _) =>
        {
            var root = AppConfig.Expand(_cfg.WorkRoot);
            if (Directory.Exists(root)) DarkControls.Shell(root);
            else SetStatus($"La carpeta raíz de trabajo no existe todavía: {root}");
        });
        _btnConfig.DropDownItems.Add("Editar agrupadores…", null, async (_, _) => await EditGroupersAsync());
        _btnConfig.DropDownItems.Add("Borrar búsquedas recientes", null, (_, _) =>
        {
            _cfg.RecentSearches.Clear();
            _cfg.Save();
            FillRecentSearches();
        });
        var appearance = new ToolStripMenuItem("Apariencia");
        appearance.DropDownItems.Add(new ToolStripMenuItem("Modo oscuro", null, (_, _) => ChangeAppearance(light: false)) { Checked = !Theme.IsLight, ForeColor = Theme.Text });
        appearance.DropDownItems.Add(new ToolStripMenuItem("Modo claro", null, (_, _) => ChangeAppearance(light: true)) { Checked = Theme.IsLight, ForeColor = Theme.Text });
        _btnConfig.DropDownItems.Add(appearance);
        _btnConfig.DropDownItems.Add(new ToolStripSeparator());
        _btnConfig.DropDownItems.Add("Releer configuración (reiniciar)", null, (_, _) => Application.Restart());

        _scope.Items.AddRange(new object[] { "Mis tickets", "Agrupadores", "Proyecto", "Todos" });
        _scopeEventsOff = true;
        // "Todos" no lista nada sin una búsqueda: si no quedó ninguna, en vez de una pantalla vacía van "Mis tickets"
        _scope.SelectedIndex = Enum.TryParse<ScopeKind>(_cfg.LastScope, out var k) && (k != ScopeKind.Todos || _view.Search.Length > 0) ? (int)k : 0;
        _btnClosed.Checked = _cfg.IncludeClosed;
        _scopeEventsOff = false;

        // Expandir / Contraer van en el encabezado del árbol para dejar lugar al selector de alcance
        var expand = DarkControls.Button("+");
        var collapse = DarkControls.Button("−");
        expand.Click += (_, _) => _tree.ExpandAll(true);
        collapse.Click += (_, _) => _tree.ExpandAll(false);
        new ToolTip().SetToolTip(expand, "Expandir todo");
        new ToolTip().SetToolTip(collapse, "Contraer todo");
        _treeHeader.Buttons.Controls.AddRange(new Control[] { expand, collapse });
        var ro = new ToolStripLabel("LECTURA")
        {
            Alignment = ToolStripItemAlignment.Right, ForeColor = Theme.Up, Font = Theme.Caption, Margin = new Padding(8, 1, 0, 2),
            ToolTipText = "La app solo lee de Redmine y GitLab. La única escritura es el lápiz de la tarjeta del ticket, y pide confirmación antes de enviar.",
        };
        _tools.Items.AddRange(new ToolStripItem[]
        {
            title, _btnRefresh, new ToolStripSeparator(), _btnTree, _btnBoard, new ToolStripSeparator(),
            new ToolStripLabel("Alcance:") { ForeColor = Theme.TextDim }, _scope, _scopeTarget, _btnClosed, new ToolStripSeparator(),
            new ToolStripLabel("Agrupar:") { ForeColor = Theme.TextDim }, _group, _search, _btnClearSearch,
            new ToolStripSeparator(), _btnFollow, _btnOpen, _btnConfig, _historyGap, _btnBack, _btnForward, ro, _who,
        });
        foreach (var (button, step) in new[] { (_btnBack, -1), (_btnForward, 1) })
        {
            button.Font = _arrows;
            button.Click += async (_, _) => await StepVisitedAsync(step);
        }
        PaintHistoryButtons();
        // si no entra todo, primero se esconden el título y los datos de la derecha
        foreach (ToolStripItem item in _tools.Items)
            item.Overflow = item == title || item == ro || item == _who ? ToolStripItemOverflow.AsNeeded : ToolStripItemOverflow.Never;
    }

    private void BuildLayout()
    {
        foreach (var s in new[] { _main, _rightSplit, _centerSplit })
        {
            s.BackColor = Theme.Border;
            s.Panel1.BackColor = Theme.Back;
            s.Panel2.BackColor = Theme.Back;
        }
        _treeHeader.BackColor = Theme.TreeBack;
        var leftPanel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.TreeBack };
        leftPanel.Controls.Add(_tree);
        leftPanel.Controls.Add(_treeHeader);
        _main.Panel1.Controls.Add(leftPanel);
        _main.Panel2.Controls.Add(_rightSplit);
        _rightSplit.Panel1.Controls.Add(_centerSplit);
        _rightSplit.Panel2.Controls.Add(_right);
        _centerSplit.Panel1.Controls.Add(_detail);
        _centerSplit.Panel2.Controls.Add(_attachments);

        var content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back };
        content.Controls.Add(_main);
        content.Controls.Add(_board);
        Controls.Add(content);
        Controls.Add(_tools);
    }

    private void BuildStatusBar()
    {
        _statusBar.Renderer = Theme.Renderer;
        _statusBar.BackColor = Theme.Panel;
        _statusBar.Font = Theme.Small;
        _progress = new ToolStripControlHost(_loadBar) { AutoSize = false, Size = new Size(170, 14), Visible = false, Margin = new Padding(2, 3, 6, 2) };
        _statusBar.Items.AddRange(new ToolStripItem[] { _progress, _status, _count, _gitState });
        Controls.Add(_statusBar);
        _gitState.Text = _gitlab.IsConfigured ? "GitLab: token cargado" : "GitLab: falta token";
        _gitState.ForeColor = _gitlab.IsConfigured ? Theme.Up : Theme.Amber;
    }

    private void WireEvents()
    {
        _btnRefresh.Click += async (_, _) => await RefreshAsync();
        _btnTree.Click += (_, _) => ShowBoard(false);
        _btnBoard.Click += (_, _) => ShowBoard(true);
        _group.SelectedIndexChanged += (_, _) => RenderTree();
        _btnOpen.Click += (_, _) => { if (_detail.Issue is { } i) DarkControls.Shell(_client.IssueUrl(i.Id)); };

        _search.TextChanged += (_, _) => OnSearchTextChanged();
        _search.ComboBox.SelectionChangeCommitted += (_, _) => BeginInvoke(async () =>
        {
            OnSearchTextChanged();
            if (Kind == ScopeKind.Todos) await SubmitSearchAsync();
        });
        _search.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; await SubmitSearchAsync(); }
        };
        _btnClearSearch.Click += (_, _) => { ClearSearch(); _search.Focus(); };

        _tree.IssueSelected += async (_, issue) => await ShowIssueAsync(issue.Id);
        _tree.IssuePicked += (_, _) => { _userChose = true; RememberSearch(); };
        _tree.IssueActivated += (_, issue) => DarkControls.Shell(_client.IssueUrl(issue.Id));
        _detail.IssueLinkClicked += async (_, id) => { _userChose = true; await GoToIssueAsync(id); };
        _detail.OpenInBrowser += (_, issue) => DarkControls.Shell(_client.IssueUrl(issue.Id));
        _detail.FollowRequested += async (_, req) => await SetFollowedAsync(new[] { req.Id }, req.Follow);
        _detail.TimeRequested += (_, issue) => ShowTimeEntries(issue);
        _detail.EditRequested += async (_, issue) => await EditIssueAsync(issue);
        _detail.ColorsChanged += (_, _) => ApplyTreeColor();
        _board.IssueChosen += async (_, id) => { _userChose = true; ShowBoard(false); await GoToIssueAsync(id); };
        _attachments.Status += (_, s) => SetStatus(s);
        _attachments.WorkFolderChanged += (_, _) => _work.RefreshFolder();
        _attachments.AttachmentSelected += (_, s) => _preview.SetAttachment(s.IssueId, s.Attachment);
        _attachments.AttachmentClicked += (_, _) => _right.ShowTab(1);
        _work.Status += (_, s) => SetStatus(s);
        _sources.Status += (_, s) => SetStatus(s);
        _readAloud.Status += (_, s) => SetStatus(s);
        // cambiar de adjunto corta la lectura, salvo la del detalle (esa se corta al cambiar de ticket)
        _preview.ContentChanged += (_, _) => { if (_detailReading.Length == 0) _readAloud.Stop(); };
        _detail.ReadRequested += (_, request) => ToggleDetailReading(request.Key, request.Text);

        _summary.Status += (_, s) => SetStatus(s);
        _summary.Generated += (_, _) => PaintSummaryButton();
        // la cruz del resumen cierra el del panel; si está prestado a la ventana de lectura, lo atiende ella
        _summary.CloseRequested += (_, _) => { if (_summary.Parent == _summarySplit.Panel2) ShowSummary(false); };
        _summary.SpeakRequested += (_, req) => _readAloud.Speak(req.Text, "el resumen", req.Highlight, req.Finish);
        _summary.StopRequested += (_, _) => { if (_readAloud.Speaking == "el resumen") _readAloud.Stop(); };
        _preview.AttachmentChanged += (_, _) => PaintSummaryButton();
        _preview.ReaderRequested += (_, _) => OpenReader();
        _summaryButton.Click += async (_, _) =>
        {
            if (_summaryOpen) { ShowSummary(false); return; }
            ShowSummary(true);
            // pedirlo con el botón lo genera si no había; si ya está guardado, solo se muestra
            if (!_summary.HasSummary && _summary.StartsByItself) await _summary.GenerateAsync();
        };
        _summarySplit.SizeChanged += (_, _) => { if (_summaryOpen && !_summaryPlaced) PlaceSummary(); };
        // al arrastrar los divisores que tocan la vista previa, la ventana de Word no se interpone
        void Realign() { if (IsHandleCreated) BeginInvoke(AlignHistoryButtons); }
        _rightSplit.SplitterMoved += (_, _) => Realign();
        _rightSplit.SizeChanged += (_, _) => Realign();
        _main.SplitterMoved += (_, _) => Realign();
        _tools.Layout += (_, _) => { if (!_aligning) Realign(); };
        Shown += (_, _) => Realign();
        foreach (var split in new[] { _rightSplit, _summarySplit })
        {
            split.MouseDown += (_, _) => _preview.SuspendWord();
            split.MouseUp += (_, _) => split.BeginInvoke(_preview.ResumeWord);
        }
        _summarySplit.OnUserMove(() => { _cfg.SummaryHeight = _summarySplit.Panel2.Height; _cfg.Save(); });

        _tree.IsFollowedLocally = _repo.IsFollowedLocally;
        _tree.IsHighlighted = _cfg.HighlightedIssues.Contains;
        _tree.HighlightRequested += (_, req) =>
        {
            if (!req.On) _cfg.HighlightedIssues.Remove(req.Id);
            else if (!_cfg.HighlightedIssues.Contains(req.Id)) _cfg.HighlightedIssues.Add(req.Id);
            _cfg.Save();
            _tree.Invalidate();
        };
        _tree.HoursRequested += (_, scope) => ShowNodeHours(scope);
        _tree.FollowRequested += async (_, req) => await SetFollowedAsync(new[] { req.Id }, req.Follow);
        _btnFollow.Click += async (_, _) => await AskFollowAsync();

        _scope.SelectedIndexChanged += async (_, _) =>
        {
            if (_scopeEventsOff) return;
            FillScopeTargets();
            await OnScopeChangedAsync();
        };
        _scopeTarget.SelectedIndexChanged += async (_, _) => await OnScopeChangedAsync();
        _btnClosed.CheckedChanged += async (_, _) => await OnScopeChangedAsync();
    }

    /// <summary>Lee la descripción o una nota marcando por dónde va; si ya la está leyendo, la detiene.</summary>
    private void ToggleDetailReading(string key, string text)
    {
        bool same = _detailReading == key;
        _readAloud.Stop();
        if (same) return;
        _detailReading = key;
        _detail.BeginReading(key);
        _readAloud.Speak(text, key == "desc" ? "la descripción" : "la nota",
            (start, length) => _detail.Highlight(key, start, length),
            () => { _detailReading = ""; _detail.EndReading(); });
    }

    private void ShowSummary(bool show)
    {
        _summaryOpen = show;
        _summarySplit.Panel2Collapsed = !show;
        _summaryPlaced = false;
        if (show) PlaceSummary();
        PaintSummaryButton();
    }

    /// <summary>Pone el divisor del resumen. Si la pestaña todavía no tiene su tamaño, queda para cuando lo tenga.</summary>
    private void PlaceSummary()
    {
        if (_summarySplit.Height < Theme.S(260)) return;
        int wanted = _cfg.SummaryHeight > 0 ? _cfg.SummaryHeight : Theme.S(230);
        int height = Math.Clamp(wanted, Theme.S(90), _summarySplit.Height - Theme.S(140));
        _summarySplit.Place(_summarySplit.Height - _summarySplit.SplitterWidth - height);
        _summaryPlaced = true;
    }

    // lo que muestra la vista previa en una ventana grande; lo que se estuviera leyendo de otra parte se corta
    private void OpenReader()
    {
        if (!_preview.CanEnlarge) return;
        if (_readAloud.Speaking.Length > 0) _readAloud.Stop();
        using var reader = new PageReader(_preview, _readAloud, _summary, _summaryOpen, _cfg, _preview.AttachmentName, this);
        reader.ShowDialog(this);
        Activate();
        PaintSummaryButton(); // pudo haberse generado un resumen desde allá
    }

    /// <summary>Botón del resumen: relleno si el panel está abierto; con borde de color si el adjunto ya tiene resumen.</summary>
    private void PaintSummaryButton()
    {
        _summaryButton.BackColor = _summaryOpen ? Theme.Accent : Theme.Control;
        _summaryButton.ForeColor = _summaryOpen ? Color.White : Theme.Text;
        _summaryButton.FlatAppearance.BorderColor = _summaryOpen || _summary.HasSummary ? Theme.Accent : Theme.Border;
    }

    private void ApplyTreeColor() => _tree.LeafColor = _cfg.ColorTreeLeaves ? HeaderColors.Parse(_cfg.HeaderColor) : null;

    // ── arranque y teclado ─────────────────────────────────────────────────

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, string lParam);

    private const int CbSetCueBanner = 0x1703;

    private void ShowSearchHint() => SendMessage(_search.ComboBox.Handle, CbSetCueBanner, IntPtr.Zero, "Buscar #id o texto");

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        PlaceSplitters();
        _right.ShowTab(Math.Clamp(_view.RightTab, 0, 2));
        if (_view.SummaryOpen) ShowSummary(true); // muestra lo guardado; no genera nada
        ShowSearchHint();
        _client.Progress = new Progress<(int Done, int Total)>(OnLoadProgress);

        // argumentos de alcance (antes de la primera carga): --mios, --agrupadores, --proyecto=95, --buscar=texto
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        bool scopeFromArgs = args.Any(a => a.StartsWith("--buscar=", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--proyecto=", StringComparison.OrdinalIgnoreCase)
                                           || a.Equals("--mios", StringComparison.OrdinalIgnoreCase) || a.Equals("--agrupadores", StringComparison.OrdinalIgnoreCase));
        bool issueFromArgs = args.Any(a => int.TryParse(a.TrimStart('#'), out _));
        if (!scopeFromArgs)
        {
            SetSearchText(_view.Search);
            if (Kind == ScopeKind.Todos) _query = _view.Search;
        }
        _tree.Collapsed = _view.Collapsed;
        _board.FilterState = _view.BoardFilters;

        foreach (var arg in args)
        {
            if (arg.Equals("--agrupadores", StringComparison.OrdinalIgnoreCase)) SetScopeSilently(ScopeKind.Agrupadores);
            else if (arg.StartsWith("--proyecto=", StringComparison.OrdinalIgnoreCase) && int.TryParse(arg[11..], out var pid))
            {
                _cfg.LastProject = pid;
                SetScopeSilently(ScopeKind.Proyecto);
            }
            else if (arg.Equals("--mios", StringComparison.OrdinalIgnoreCase)) SetScopeSilently(ScopeKind.Mios);
            else if (arg.StartsWith("--buscar=", StringComparison.OrdinalIgnoreCase))
            {
                SetScopeSilently(ScopeKind.Todos);
                _query = arg[9..].Trim();
                SetSearchText(_query);
            }
            else if (arg.Equals("--vista-previa", StringComparison.OrdinalIgnoreCase)) _right.ShowTab(1);
            else if (arg.Equals("--fuentes", StringComparison.OrdinalIgnoreCase)) _right.ShowTab(2);
        }

        if (_repo.LoadCache())
        {
            FillScopeTargets();
            RenderAll();
            _tree.ScrollPosition = _view.TreeScroll;
            SetStatus($"Mostrando la copia local del {_repo.LoadedAt:dd/MM/yyyy HH:mm}; actualizando desde Redmine…");
        }
        if (_view.Board && !issueFromArgs) ShowBoard(true);
        var startScope = Kind;
        await RefreshAsync();

        // vuelve al ticket de la vez anterior, salvo que mientras cargaba ya se haya elegido otra cosa
        if (!issueFromArgs && !_userChose && Kind == startScope) await RestoreSelectionAsync();
        _viewRestored = true;

        // "RedmineGestor.exe 1234" abre ese ticket; "--tablero" arranca en el tablero
        foreach (var arg in args)
        {
            if (int.TryParse(arg.TrimStart('#'), out var id)) await GoToIssueAsync(id);
            else if (arg.Equals("--tablero", StringComparison.OrdinalIgnoreCase)) ShowBoard(true);
        }
    }

    /// <summary>Selecciona el ticket y el adjunto anteriores, dejando el árbol plegado y desplazado como estaba.</summary>
    private async Task RestoreSelectionAsync()
    {
        if (_view.Issue > 0)
        {
            _attachments.SelectWhenShown(_view.Issue, _view.Attachment);
            if (!_tree.SelectIssue(_view.Issue)) await ShowIssueAsync(_view.Issue); // no está en el árbol
        }
        // seleccionar abre las ramas hasta el ticket: se repone lo que estaba plegado
        _tree.Collapsed = _view.Collapsed;
        _tree.ScrollPosition = _view.TreeScroll;
    }

    private void SaveView()
    {
        if (!_viewRestored) return; // cerrada antes de terminar de abrir: queda lo guardado la vez anterior
        _view.GroupMode = _group.SelectedItem as string ?? "";
        _view.Search = Kind == ScopeKind.Todos ? _query : _search.Text.Trim();
        _view.Issue = _detail.Issue?.Id ?? 0;
        _view.Attachment = _attachments.SelectedId;
        _view.Board = _btnBoard.Checked;
        _view.RightTab = _right.Current;
        _view.SummaryOpen = _summaryOpen;
        _view.Collapsed = _tree.Collapsed;
        _view.TreeScroll = _tree.ScrollPosition;
        _view.BoardFilters = _board.FilterState;
        _view.Save();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_preview.OpeningWord)
        {
            e.Cancel = true;
            SetStatus("Word todavía está abriendo el documento: cerrá de nuevo en unos segundos.");
        }
        if (e.Cancel) return;
        SaveView();
        Hide(); // cerrar Word tarda unos instantes: la ventana se va enseguida, sin dejar a la vista el panel vacío
        _preview.CloseWord();
    }

    /// <summary>Deja los divisores donde el usuario los puso la última vez y recuerda cada cambio.</summary>
    private void PlaceSplitters()
    {
        _main.Panel1MinSize = 260;
        _main.Place(_cfg.LeftPanelWidth > 0 ? _cfg.LeftPanelWidth : 400);
        _rightSplit.Panel2MinSize = 415; // pestañas más los botones de resumen y lectura
        _rightSplit.Place(_cfg.RightPanelWidth > 0
            ? _rightSplit.Width - _rightSplit.SplitterWidth - _cfg.RightPanelWidth
            : Math.Max(400, _rightSplit.Width - 420));
        _centerSplit.Place(_cfg.AttachmentsHeight > 0
            ? _centerSplit.Height - _centerSplit.SplitterWidth - _cfg.AttachmentsHeight
            : Math.Max(250, _centerSplit.Height - 210));

        _main.OnUserMove(() => { _cfg.LeftPanelWidth = _main.Panel1.Width; _cfg.Save(); });
        _rightSplit.OnUserMove(() => { _cfg.RightPanelWidth = _rightSplit.Panel2.Width; _cfg.Save(); });
        _centerSplit.OnUserMove(() => { _cfg.AttachmentsHeight = _centerSplit.Panel2.Height; _cfg.Save(); });
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Esc en el buscador lo vacía (la barra de herramientas se queda con la tecla, por eso va acá)
        if (keyData == Keys.Escape && Control.FromChildHandle(msg.HWnd) == _search.ComboBox && !_search.DroppedDown)
        {
            ClearSearch();
            return true;
        }
        switch (keyData)
        {
            case Keys.F5: _ = RefreshAsync(); return true;
            case Keys.Control | Keys.F: ShowBoard(false); _search.Focus(); _search.SelectAll(); return true;
            case Keys.Control | Keys.D1: ShowBoard(false); return true;
            case Keys.Control | Keys.D2: ShowBoard(true); return true;
            case Keys.Alt | Keys.Left: _ = StepVisitedAsync(-1); return true;
            case Keys.Alt | Keys.Right: _ = StepVisitedAsync(1); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>
    /// Guarda el modo elegido y reinicia: los controles toman los colores al crearse. Vuelve al mismo ticket,
    /// vista, pestaña y búsqueda.
    /// </summary>
    private void ChangeAppearance(bool light)
    {
        if (light == Theme.IsLight) return;
        _cfg.Appearance = light ? "Claro" : "Oscuro";
        _cfg.Save();
        SaveView(); // antes de abrir la copia nueva, para que ya lo encuentre
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (_detail.Issue is { } issue) start.ArgumentList.Add(issue.Id.ToString());
        if (_board.Visible) start.ArgumentList.Add("--tablero");
        if (Kind == ScopeKind.Todos && _query.Length > 0) start.ArgumentList.Add("--buscar=" + _query);
        if (_right.Current == 1) start.ArgumentList.Add("--vista-previa");
        if (_right.Current == 2) start.ArgumentList.Add("--fuentes");
        Process.Start(start);
        Close();
    }

    // ── buscador ───────────────────────────────────────────────────────────

    private void SetSearchText(string text)
    {
        _searchEventsOff = true;
        _search.Text = text;
        _searchEventsOff = false;
        _btnClearSearch.Enabled = text.Length > 0;
    }

    private void OnSearchTextChanged()
    {
        if (_searchEventsOff) return;
        var text = _search.Text.Trim();
        _btnClearSearch.Enabled = _search.Text.Length > 0;
        if (Kind != ScopeKind.Todos)
        {
            RenderTree();
            return;
        }
        // en "Todos" se consulta a Redmine recién con Enter
        if (text.Length == 0)
        {
            _query = "";
            _repo.ClearScope();
            RenderAll();
            SetStatus("Escribí un número o un texto y apretá Enter para buscar en todo Redmine.");
        }
        else if (text != _query && !Loading) SetStatus($"Enter para buscar «{text}» en todo Redmine");
    }

    private void ClearSearch()
    {
        SetSearchText("");
        _search.ComboBox.SelectedIndex = -1;
        OnSearchTextChanged();
    }

    /// <summary>Enter en el buscador: consulta en Redmine (en "Todos", o si no hay coincidencias en el alcance actual).</summary>
    private async Task SubmitSearchAsync()
    {
        var text = _search.Text.Trim();
        if (text.Length == 0) return;
        ShowBoard(false);
        if (Kind != ScopeKind.Todos)
        {
            if (_tree.MatchCount > 0) return; // ya está filtrado en el árbol
            SetScopeSilently(ScopeKind.Todos);
            _cfg.Save();
            FillScopeTargets();
        }
        _query = text;
        _repo.ClearScope();
        await LoadAsync(reloadMine: false);
    }

    /// <summary>Una búsqueda cuenta como hecha cuando después se elige un ticket en el árbol.</summary>
    private void RememberSearch()
    {
        var text = _search.Text.Trim();
        var recent = _cfg.RecentSearches;
        if (text.Length < 2 || (recent.Count > 0 && recent[0] == text)) return;
        recent.RemoveAll(s => s.Equals(text, StringComparison.CurrentCultureIgnoreCase));
        recent.Insert(0, text);
        if (recent.Count > MaxRecentSearches) recent.RemoveRange(MaxRecentSearches, recent.Count - MaxRecentSearches);
        _cfg.Save();
        FillRecentSearches();
    }

    private void FillRecentSearches()
    {
        var text = _search.Text;
        _searchEventsOff = true;
        _search.Items.Clear();
        _search.Items.AddRange(_cfg.RecentSearches.Cast<object>().ToArray());
        _search.Text = text;
        _searchEventsOff = false;
    }

    private void ShowTimeEntries(Issue issue)
    {
        using var dialog = new TimeEntriesDialog(_repo, _cfg, issue, _client.BaseUrl);
        dialog.ShowDialog(this);
    }

    // con más tickets que esto se avisa antes: hay una consulta a Redmine por cada uno
    private const int ManyTickets = 150;

    private void ShowNodeHours(HoursScope scope)
    {
        if (scope.Issues.Count > ManyTickets && MessageBox.Show(this,
                $"Este nodo tiene {scope.Issues.Count} tickets y hay que consultar las horas de cada uno; puede demorar.\n\n¿Seguir?",
                "Horas del nodo", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        using var dialog = new GroupHoursDialog(_repo, _cfg, scope, _client.BaseUrl);
        dialog.ShowDialog(this);
    }

    // ── seguir ─────────────────────────────────────────────────────────────

    /// <summary>Pide uno o más números de ticket para seguir (propone el ticket abierto si no es mío).</summary>
    private async Task AskFollowAsync()
    {
        var suggestion = _detail.Issue is { } cur && _repo.Mine.All(m => m.Id != cur.Id) && !_repo.IsFollowedLocally(cur.Id) ? cur.Id.ToString() : "";
        using var dlg = new FollowDialog(suggestion, _cfg.FollowedIssues);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (dlg.ToFollow.Count > 0) await SetFollowedAsync(dlg.ToFollow, true);
        if (dlg.ToUnfollow.Count > 0) await SetFollowedAsync(dlg.ToUnfollow, false);
    }

    private async Task SetFollowedAsync(IReadOnlyCollection<int> ids, bool follow)
    {
        var current = _detail.Issue?.Id;
        foreach (var id in ids) _repo.SetFollowed(id, follow);
        _detail.Invalidate(true);
        var what = string.Join(", ", ids.Select(i => "#" + i));
        SetStatus(follow ? $"Siguiendo {what}; actualizando…" : $"Dejaste de seguir {what}; actualizando…");
        // el alcance amplio no cambia: solo se vuelven a marcar los seguidos (salvo que se estuviera cargando)
        await LoadAsync(reloadMine: true, reloadScope: Loading);
        if (follow && ids.Count == 1 && ids.First() != current) await GoToIssueAsync(ids.First());
        else if (current is int c) await ShowIssueAsync(c);
    }

    // ── datos ──────────────────────────────────────────────────────────────

    private Task RefreshAsync()
    {
        _finder.ClearCache();
        return LoadAsync(reloadMine: true);
    }

    /// <summary>
    /// Carga lo que pide el alcance actual. Una carga nueva cancela la anterior, así se puede cambiar de alcance sin esperar.
    /// </summary>
    private async Task LoadAsync(bool reloadMine, bool reloadScope = true)
    {
        if (!_client.HasKey)
        {
            SetStatus("Falta conectar Redmine (dirección y clave): Configuración → Conexiones y claves.", error: true);
            return;
        }
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        SetBusy(true);
        if (Kind != ScopeKind.Mios && _repo.ScopeIssues.Count == 0) RenderTree(); // muestra "Cargando…"
        try
        {
            if (reloadMine || !_mineLoaded)
            {
                SetLoading("Leyendo mis tickets de Redmine…");
                await _repo.RefreshAsync(cts.Token);
                _mineLoaded = true;
            }
            FillScopeTargets();
            SearchOutcome? outcome = null;
            if (reloadScope) outcome = await LoadScopeDataAsync(cts.Token);
            else _repo.RemarkScope();
            cts.Token.ThrowIfCancellationRequested();

            _loadCts = null;
            SetBusy(false);
            FillScopeTargets();
            RenderAll();
            SetStatus(Summary(outcome));
            if (outcome?.FocusId is int focus) await GoToIssueAsync(focus);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (HttpRequestException ex)
        {
            FailLoad(cts, $"No se pudo conectar con Redmine (¿VPN?): {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            FailLoad(cts, "Redmine no respondió a tiempo (¿VPN?).");
        }
        catch (Exception ex)
        {
            FailLoad(cts, ex.Message);
        }
        finally
        {
            if (_loadCts == cts) _loadCts = null;
            if (_loadCts == null) SetBusy(false);
        }
    }

    private void FailLoad(CancellationTokenSource cts, string message)
    {
        if (cts.IsCancellationRequested) return;
        _loadCts = null;
        RenderAll();
        SetStatus(message, error: true);
    }

    private async Task<SearchOutcome?> LoadScopeDataAsync(CancellationToken ct)
    {
        var target = _scopeTarget.SelectedItem as ScopeItem;
        switch (Kind)
        {
            case ScopeKind.Agrupadores when target != null:
                SetLoading("Leyendo el árbol del agrupador…");
                var roots = target.Id == 0 ? _cfg.Groupers.ToList() : new List<int> { target.Id };
                await _repo.LoadGroupersAsync(roots, _btnClosed.Checked, ct);
                return null;
            case ScopeKind.Proyecto when target != null:
                SetLoading(target.Id == AllProjects ? "Leyendo los tickets de todos los proyectos…" : "Leyendo los tickets del proyecto…");
                await _repo.LoadProjectAsync(target.Id, ct);
                return null;
            case ScopeKind.Todos:
                if (_query.Length == 0)
                {
                    _repo.ClearScope();
                    return null;
                }
                SetLoading($"Buscando «{_query}» en Redmine…");
                return await _repo.LoadSearchAsync(_query, ct);
            default:
                return null;
        }
    }

    private string Summary(SearchOutcome? outcome)
    {
        int count = _repo.ScopeIssues.Count, mine = _repo.ScopeIssues.Count(i => i.IsMine);
        switch (Kind)
        {
            case ScopeKind.Mios:
                return $"Actualizado {DateTime.Now:HH:mm} · {_repo.Mine.Count} asignados · {_repo.Followed.Count} seguidos · {_repo.Context.Count} padres de contexto";
            case ScopeKind.Agrupadores:
                return $"{_scopeTarget.SelectedItem}: {count} tickets ({mine} míos) · {(_btnClosed.Checked ? "con cerrados" : "solo abiertos")}";
            case ScopeKind.Proyecto:
                return $"{_scopeTarget.SelectedItem}: {count} tickets abiertos ({mine} míos)";
            default:
                if (_query.Length == 0) return "Escribí un número o un texto y apretá Enter para buscar en todo Redmine.";
                if (outcome == null) return $"«{_query}»: {count} {(count == 1 ? "ticket" : "tickets")} ({mine} míos)";
                if (outcome.IsNumber)
                    return outcome.Shown == 0 ? $"El #{_query.TrimStart('#')} no existe o no tenés permiso para verlo."
                        : outcome.Shown == 1 ? $"#{outcome.FocusId} encontrado" : outcome.Shown == 2 ? $"#{outcome.FocusId} encontrado · 1 subtarea" : $"#{outcome.FocusId} encontrado · {outcome.Shown - 1} subtareas";
                return $"«{_query}»: {outcome.Total} resultados" + (outcome.Total > outcome.Shown ? $" · se muestran los {outcome.Shown} más recientes" : "");
        }
    }

    // ── barra de carga ─────────────────────────────────────────────────────

    private void SetBusy(bool busy)
    {
        _progress.Visible = busy;
        if (busy) _loadBar.SetIndeterminate();
    }

    private void SetLoading(string text)
    {
        _loadingText = text;
        _loadBar.SetIndeterminate();
        SetStatus(text);
    }

    private void OnLoadProgress((int Done, int Total) p)
    {
        if (!Loading || p.Total <= 100) return; // una sola página: queda la barra continua
        _loadBar.SetProgress(p.Done, p.Total);
        SetStatus($"{_loadingText} {Math.Min(p.Done, p.Total)} de {p.Total}");
    }

    // ── vista ──────────────────────────────────────────────────────────────

    /// <summary>Tickets listados y padres de contexto según el alcance elegido.</summary>
    private (List<Issue> Listed, List<Issue> Context) CurrentData()
        => Kind == ScopeKind.Mios ? (_repo.Working.ToList(), _repo.Context) : (_repo.ScopeIssues, _repo.ScopeContext);

    private void RenderAll()
    {
        var me = _repo.Me;
        _who.Text = me != null ? $"{me.Firstname} {me.Lastname} ({me.Login})" : "";
        RenderTree();
        var (listed, _) = CurrentData();
        _board.SetIssues(listed);
        int overdue = listed.Count(i => i.DaysOverdue > 0);
        int dormant = listed.Count(i => !i.IsClosed && i.DaysSinceUpdate >= _cfg.DormantDays);
        int mine = listed.Count(i => i.IsMine);
        if (Kind == ScopeKind.Mios)
        {
            _count.Text = $"{_repo.Mine.Count} asignados · {_repo.Followed.Count} seguidos · {overdue} vencidos · {dormant} dormidos";
            _treeHeader.SetTitle(_repo.Followed.Count > 0 ? $"Mis tickets ({_repo.Mine.Count} + {_repo.Followed.Count} seguidos)" : $"Mis tickets ({_repo.Mine.Count})");
        }
        else
        {
            var what = Kind == ScopeKind.Todos
                ? (_query.Length > 0 ? $"Búsqueda «{_query}»" : "Todo Redmine")
                : _scopeTarget.SelectedItem?.ToString() ?? "";
            _count.Text = $"{listed.Count} tickets · {mine} míos · {overdue} vencidos · {dormant} dormidos";
            _treeHeader.SetTitle(listed.Count > 0 ? $"{what} ({listed.Count} · {mine} míos)" : what);
        }
        if (_detail.Issue is { } current) _tree.SelectIssue(current.Id, raise: false);
    }

    private void RenderTree()
    {
        var mode = Enum.TryParse<GroupMode>(_group.SelectedItem as string, out var m) ? m : GroupMode.Proyecto;
        var (listed, context) = CurrentData();
        var text = _search.Text.Trim();
        _tree.HighlightMine = Kind != ScopeKind.Mios;
        if (Loading && listed.Count == 0) _tree.EmptyMessage = "Cargando…";
        else if (Kind == ScopeKind.Todos)
            _tree.EmptyMessage = _query.Length == 0
                ? "Escribí un número o un texto en el buscador y apretá Enter para buscar en todo Redmine."
                : $"Sin resultados para «{_query}» en Redmine.";
        else
            _tree.EmptyMessage = text.Length > 0
                ? $"Ningún ticket coincide con «{text}» en este alcance.\n\nApretá Enter para buscarlo en todo Redmine."
                : "Sin tickets para mostrar";
        // en "Todos" el texto ya se usó para consultar a Redmine: no se vuelve a filtrar
        _tree.SetData(listed, context, mode, Kind == ScopeKind.Todos ? null : text);
        if (_detail.Issue is { } current) _tree.SelectIssue(current.Id, raise: false);
    }

    // ── alcance ────────────────────────────────────────────────────────────

    private void SetScopeSilently(ScopeKind kind)
    {
        _scopeEventsOff = true;
        _scope.SelectedIndex = (int)kind;
        _scopeEventsOff = false;
        _cfg.LastScope = kind.ToString();
    }

    /// <summary>Llena el segundo combo según el alcance: agrupadores configurados o proyectos.</summary>
    private void FillScopeTargets()
    {
        _scopeEventsOff = true;
        try
        {
            int? previous = _targetKind == Kind ? (_scopeTarget.SelectedItem as ScopeItem)?.Id : null;
            _targetKind = Kind;
            _scopeTarget.Items.Clear();
            _scopeTarget.Visible = Kind is ScopeKind.Agrupadores or ScopeKind.Proyecto;
            _btnClosed.Visible = Kind == ScopeKind.Agrupadores;
            switch (Kind)
            {
                case ScopeKind.Agrupadores:
                    if (_cfg.Groupers.Count > 1) _scopeTarget.Items.Add(new ScopeItem(0, "Todos los agrupadores"));
                    foreach (var id in _cfg.Groupers)
                    {
                        var title = _repo.GrouperTitles.TryGetValue(id, out var t) ? t : _repo.Find(id)?.Subject;
                        _scopeTarget.Items.Add(new ScopeItem(id, title != null ? $"#{id} {title}" : $"#{id}"));
                    }
                    // instalación nueva: todavía no se indicó ninguno
                    if (_cfg.Groupers.Count == 0) _scopeTarget.Items.Add(new ScopeItem(0, "Sin agrupadores: ver Configuración"));
                    Select(previous ?? _cfg.LastGrouper);
                    break;
                case ScopeKind.Proyecto:
                    _scopeTarget.Items.Add(new ScopeItem(AllProjects, "Todos los proyectos"));
                    foreach (var p in _repo.Projects) _scopeTarget.Items.Add(new ScopeItem(p.Id, p.Name));
                    // sin elección previa: el proyecto donde tengo más tickets (no cargar todo sin pedirlo)
                    var usual = _repo.Mine.Where(i => i.Project != null).GroupBy(i => i.Project!.Id).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
                    Select(previous ?? (_cfg.LastProject != 0 ? _cfg.LastProject : usual ?? AllProjects));
                    break;
            }
        }
        finally
        {
            _scopeEventsOff = false;
        }

        void Select(int id)
        {
            var item = _scopeTarget.Items.Cast<ScopeItem>().FirstOrDefault(i => i.Id == id);
            if (item != null) _scopeTarget.SelectedItem = item;
            else if (_scopeTarget.Items.Count > 0) _scopeTarget.SelectedIndex = _scopeTarget.Items.Count > 1 && Kind == ScopeKind.Proyecto ? 1 : 0;
        }
    }

    private async Task OnScopeChangedAsync()
    {
        if (_scopeEventsOff) return;
        _cfg.LastScope = Kind.ToString();
        _cfg.IncludeClosed = _btnClosed.Checked;
        if (_scopeTarget.SelectedItem is ScopeItem t)
        {
            if (Kind == ScopeKind.Agrupadores) _cfg.LastGrouper = t.Id;
            if (Kind == ScopeKind.Proyecto) _cfg.LastProject = t.Id;
        }
        _cfg.Save();
        _query = Kind == ScopeKind.Todos ? _search.Text.Trim() : "";
        _repo.ClearScope();
        if (Kind == ScopeKind.Mios && _mineLoaded)
        {
            _loadCts?.Cancel();
            _loadCts = null;
            SetBusy(false);
            FillScopeTargets();
            RenderAll();
            SetStatus($"Mis tickets: {_repo.Mine.Count} asignados · {_repo.Followed.Count} seguidos");
            return;
        }
        RenderAll();
        await LoadAsync(reloadMine: false);
    }

    private async Task EditGroupersAsync()
    {
        var suggestion = _detail.Issue is { } cur && !_cfg.Groupers.Contains(cur.Id) && cur.TrackerName.Contains("Agrupador", StringComparison.OrdinalIgnoreCase) ? cur.Id.ToString() : "";
        using var dlg = new FollowDialog(suggestion, _cfg.Groupers, "Agrupadores",
            "Números de los tickets agrupadores cuyo árbol completo querés explorar (por ejemplo 1234). Solo cambia tu configuración local.",
            "AGRUPADORES ACTUALES · destildá para quitar");
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        foreach (var id in dlg.ToUnfollow) _cfg.Groupers.Remove(id);
        foreach (var id in dlg.ToFollow) if (!_cfg.Groupers.Contains(id)) _cfg.Groupers.Add(id);
        _cfg.Save();
        if (Kind == ScopeKind.Agrupadores)
        {
            FillScopeTargets();
            await OnScopeChangedAsync();
        }
    }

    // ── detalle ────────────────────────────────────────────────────────────

    private async Task GoToIssueAsync(int id)
    {
        if (!_tree.SelectIssue(id))
        {
            if (Kind != ScopeKind.Todos && _search.Text.Length > 0 && _repo.Find(id) != null)
            {
                ClearSearch();
                if (_tree.SelectIssue(id)) return;
            }
            await ShowIssueAsync(id); // no está en el árbol: se muestra igual
        }
    }

    /// <summary>Abre la ventana de edición; si se guardó algo, actualiza las listas, el árbol y el detalle.</summary>
    private async Task EditIssueAsync(Issue issue)
    {
        using var dialog = new EditIssueDialog(_repo, _cfg, issue);
        dialog.ShowDialog(this);
        if (dialog.Updated is { } updated)
        {
            _repo.ApplyEdit(updated);
            RenderAll();
            SetStatus($"#{updated.Id} actualizado en Redmine");
            await ShowIssueAsync(updated.Id);
        }
        else if (dialog.LoggedHours)
        {
            // solo se imputaron horas: se vuelve a leer el ticket para ver sus horas al día
            _repo.ForgetDetail(issue.Id);
            SetStatus($"Horas imputadas al #{issue.Id}");
            await ShowIssueAsync(issue.Id);
        }
    }

    private async Task ShowIssueAsync(int id)
    {
        _detailCts?.Cancel();
        var cts = new CancellationTokenSource();
        _detailCts = cts;
        Visit(id);
        if (_detailReading.Length > 0 && _detail.Issue?.Id != id) _readAloud.Stop();
        var summary = _repo.Find(id) ?? new Issue { Id = id, Subject = "Cargando…" };
        Text = $"Gestor Redmine — #{id} {summary.Subject}";
        _detail.ShowLoading(summary);
        _attachments.SetIssue(null);
        _work.SetIssue(null);
        _sources.SetIssue(null);
        try
        {
            var issue = await _repo.GetDetailAsync(id, cts.Token);
            if (cts.IsCancellationRequested) return;
            Text = $"Gestor Redmine — #{id} {issue.Subject}";
            _detail.ShowIssue(issue);
            _attachments.SetIssue(issue);
            _work.SetIssue(issue);
            _sources.SetIssue(issue);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            _detail.ShowError("No se pudo leer el detalle: " + ex.Message);
        }
    }

    // ── atrás y adelante ───────────────────────────────────────────────────

    // anota el ticket que se pasa a ver; ir atrás o adelante no anota, porque ya es el de esa posición
    private void Visit(int id)
    {
        if (_visitedAt >= 0 && _visited[_visitedAt] == id) return;
        _visited.RemoveRange(_visitedAt + 1, _visited.Count - _visitedAt - 1); // se abandona lo que había adelante
        _visited.Add(id);
        if (_visited.Count > 100) _visited.RemoveAt(0);
        _visitedAt = _visited.Count - 1;
        PaintHistoryButtons();
    }

    private async Task StepVisitedAsync(int step)
    {
        int next = _visitedAt + step;
        if (next < 0 || next >= _visited.Count) return;
        _visitedAt = next;
        PaintHistoryButtons();
        _userChose = true;
        ShowBoard(false);
        await GoToIssueAsync(_visited[next]);
    }

    private void PaintHistoryButtons()
    {
        foreach (var (button, step, what, keys) in new[] { (_btnBack, -1, "anterior", "Alt+←"), (_btnForward, 1, "siguiente", "Alt+→") })
        {
            int at = _visitedAt + step;
            button.Enabled = at >= 0 && at < _visited.Count;
            button.ToolTipText = button.Enabled
                ? $"Ticket {what} visto ({keys}): #{_visited[at]} {_repo.Find(_visited[at])?.Subject}"
                : $"Ticket {what} visto ({keys})";
        }
    }

    // el borde derecho de las flechas coincide con el del divisor del panel central; si los botones anteriores no
    // dejan lugar, el buscador se achica un poco
    private void AlignHistoryButtons()
    {
        const int searchWidth = 280, searchMin = 130;
        if (_aligning || IsDisposed || !_rightSplit.IsHandleCreated || !_rightSplit.Visible || _btnForward.IsOnOverflow) return;
        _aligning = true;
        try
        {
            int edge = _tools.PointToClient(_rightSplit.PointToScreen(new Point(_rightSplit.SplitterDistance + _rightSplit.SplitterWidth, 0))).X;
            // sin pisar lo que está alineado a la derecha (usuario y "solo lectura")
            if (!_who.IsOnOverflow && _who.Bounds.Width > 0) edge = Math.Min(edge, _who.Bounds.Left - Theme.S(6));
            // lugar que queda para el buscador y el espacio, descontando todo lo demás
            int room = edge - (_btnForward.Bounds.Right - _historyGap.Width - _search.Width);
            int search = Math.Clamp(room, searchMin, searchWidth);
            int gap = Math.Max(0, room - search);
            if (search != _search.Width)
            {
                var typed = _search.Text;
                _search.Width = search;
                if (_search.Text != typed) _search.Text = typed;
                _search.ComboBox.SelectionLength = 0;
                ShowSearchHint(); // al cambiar de ancho Windows pierde el texto de ayuda
            }
            if (gap != _historyGap.Width) _historyGap.Width = gap;
        }
        finally { _aligning = false; }
    }

    // lo que cambie de direcciones, claves o resúmenes se toma al arrancar: se reinicia la app
    private void EditConnections()
    {
        using var dialog = new SettingsDialog(_cfg);
        if (dialog.ShowDialog(this) != DialogResult.OK || !dialog.ConnectionsChanged) return;
        Application.Restart();
    }

    private void ShowBoard(bool board)
    {
        _board.Visible = board;
        _main.Visible = !board;
        _btnBoard.Checked = board;
        _btnTree.Checked = !board;
        if (board) _board.BringToFront();
    }

    private void SetStatus(string text, bool error = false)
    {
        _status.Text = text;
        _status.ForeColor = error ? Theme.Down : Theme.TextDim;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _loadCts?.Cancel();
        _client.Dispose();
        _gitlab.Dispose();
        base.OnFormClosed(e);
    }
}
