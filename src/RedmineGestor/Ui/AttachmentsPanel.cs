using RedmineGestor.Models;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>Panel inferior: grilla de adjuntos con abrir, guardar como y copiar a la carpeta de trabajo.</summary>
public sealed class AttachmentsPanel : UserControl
{
    private sealed class Row
    {
        public Attachment Att { get; init; } = null!;
        public string Nombre => Att.Filename;
        public string Tamano => DarkControls.Size(Att.Filesize);
        public string Tipo => Path.GetExtension(Att.Filename).TrimStart('.').ToUpperInvariant();
        public string Autor => Att.Author?.Name ?? "";
        public string Fecha => Att.CreatedOn?.ToLocalTime().ToString("dd/MM/yyyy HH:mm") ?? "";
        public string Descripcion => Att.Description ?? "";
    }

    private readonly SectionHeader _header = new("Adjuntos");
    private readonly DataGridView _grid = DarkControls.Grid();
    private readonly AttachmentCache _cache;
    private readonly AppConfig _cfg;
    private Issue? _issue;
    private (int Issue, int Attachment) _pending;

    /// <summary>Id del adjunto elegido (0 = ninguno).</summary>
    public int SelectedId => _grid.SelectedRows.Count > 0 && _grid.SelectedRows[0].DataBoundItem is Row row ? row.Att.Id : 0;

    /// <summary>Al mostrar los adjuntos de ese ticket, elegir este en lugar del primero.</summary>
    public void SelectWhenShown(int issueId, int attachmentId) => _pending = (issueId, attachmentId);

    /// <summary>Se dispara cuando se copió algo a la carpeta de trabajo (para refrescar el panel derecho).</summary>
    public event EventHandler? WorkFolderChanged;
    public event EventHandler<string>? Status;

    /// <summary>Adjunto seleccionado en la grilla (para la vista previa).</summary>
    public event EventHandler<(int IssueId, Attachment? Attachment)>? AttachmentSelected;

    /// <summary>El usuario hizo clic en una fila (no se dispara cuando la grilla selecciona sola al cargar).</summary>
    public event EventHandler? AttachmentClicked;

    public AttachmentsPanel(AttachmentCache cache, AppConfig cfg)
    {
        _cache = cache;
        _cfg = cfg;
        BackColor = Theme.Back;
        _grid.Columns.AddRange(
            DarkControls.Col("NOMBRE", nameof(Row.Nombre), 260),
            DarkControls.Col("TIPO", nameof(Row.Tipo), 60),
            DarkControls.Col("TAMAÑO", nameof(Row.Tamano), 80, align: DataGridViewContentAlignment.MiddleRight),
            DarkControls.Col("AUTOR", nameof(Row.Autor), 160),
            DarkControls.Col("FECHA", nameof(Row.Fecha), 120),
            DarkControls.Col("DESCRIPCIÓN", nameof(Row.Descripcion), 160));
        // anchos: se cambian arrastrando el borde (o con doble clic en él) y se recuerdan
        if (_cfg.GridColumnWidths.GetValueOrDefault(ColumnsKey) is { } saved)
            foreach (DataGridViewColumn column in _grid.Columns)
                if (saved.TryGetValue(column.Name, out int width)) column.Width = Theme.S(Math.Clamp(width, 20, 2000));
        _grid.ColumnWidthChanged += (_, e) => RememberWidth(e.Column);
        _grid.SizeChanged += (_, _) => FitName();
        _grid.DataBindingComplete += (_, _) => { if (IsHandleCreated) BeginInvoke(FitName); };

        _grid.CellDoubleClick += async (_, e) => { if (e.RowIndex >= 0) await OpenAsync(); };
        _grid.CellClick += (_, e) => { if (e.RowIndex >= 0) AttachmentClicked?.Invoke(this, EventArgs.Empty); };
        _grid.SelectionChanged += (_, _) => RaiseSelected();

        var open = DarkControls.Button("Abrir", primary: true);
        var saveAs = DarkControls.Button("Guardar como…");
        var toWork = DarkControls.Button("Copiar a carpeta de trabajo");
        var all = DarkControls.Button("Todos a la carpeta");
        open.Click += async (_, _) => await OpenAsync();
        saveAs.Click += async (_, _) => await SaveAsAsync();
        toWork.Click += async (_, _) => await CopyToWorkAsync(onlySelected: true);
        all.Click += async (_, _) => await CopyToWorkAsync(onlySelected: false);
        _header.Buttons.Controls.AddRange(new Control[] { open, saveAs, toWork, all });

        Controls.Add(_grid);
        Controls.Add(_header);
    }

    private const string ColumnsKey = "adjuntos";
    private bool _fitting;

    /// <summary>Mientras no se le haya puesto un ancho a mano, el nombre ocupa el lugar que dejan las demás.</summary>
    private void FitName()
    {
        if (_fitting || _grid.ClientSize.Width <= 0 || _cfg.GridColumnWidths.GetValueOrDefault(ColumnsKey)?.ContainsKey(nameof(Row.Nombre)) == true) return;
        var name = _grid.Columns[nameof(Row.Nombre)]!;
        int others = _grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible && c != name).Sum(c => c.Width);
        var bar = _grid.Controls.OfType<VScrollBar>().FirstOrDefault();
        int room = _grid.ClientSize.Width - others - (bar is { Visible: true } ? bar.Width : 0) - 1;
        _fitting = true;
        name.Width = Math.Max(Theme.S(120), room);
        _fitting = false;
    }

    private void RememberWidth(DataGridViewColumn column)
    {
        // solo cuenta lo que se cambia con el mouse encima: no los ajustes propios ni los de Windows al cambiar de pantalla
        if (_fitting || !IsHandleCreated || !ClientRectangle.Contains(PointToClient(Cursor.Position))) return;
        if (_cfg.GridColumnWidths.GetValueOrDefault(ColumnsKey) is not { } saved) _cfg.GridColumnWidths[ColumnsKey] = saved = new();
        saved[column.Name] = (int)Math.Round(column.Width / Theme.Scale);
        _cfg.Save();
        BeginInvoke(FitName);
    }

    public void SetIssue(Issue? issue)
    {
        _issue = issue;
        var rows = (issue?.Attachments ?? new()).OrderByDescending(a => a.CreatedOn).Select(a => new Row { Att = a }).ToList();
        _grid.DataSource = rows;
        _header.SetTitle(issue?.Attachments == null ? "Adjuntos" : $"Adjuntos ({rows.Count})");
        if (issue?.Attachments != null && issue.Id == _pending.Issue)
        {
            int index = rows.FindIndex(r => r.Att.Id == _pending.Attachment);
            _pending = default;
            if (index >= 0 && index < _grid.Rows.Count) _grid.CurrentCell = _grid.Rows[index].Cells[0];
        }
        RaiseSelected();
    }

    private void RaiseSelected()
        => AttachmentSelected?.Invoke(this, (_issue?.Id ?? 0, _grid.SelectedRows.Count > 0 ? (_grid.SelectedRows[0].DataBoundItem as Row)?.Att : null));

    private Attachment? Selected => (_grid.CurrentRow?.DataBoundItem as Row)?.Att;

    private async Task<string?> EnsureDownloadedAsync(Attachment a)
    {
        int issueId = _issue?.Id ?? 0;
        if (_cache.IsCached(issueId, a)) return AttachmentCache.PathFor(issueId, a);
        Status?.Invoke(this, $"Descargando {a.Filename}…");
        try
        {
            var path = await _cache.GetAsync(issueId, a);
            Status?.Invoke(this, $"Descargado {a.Filename}");
            return path;
        }
        catch (Exception ex)
        {
            Status?.Invoke(this, ex.Message);
            MessageBox.Show(ex.Message, "Adjuntos", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
    }

    private async Task OpenAsync()
    {
        if (Selected is not { } a) return;
        var path = await EnsureDownloadedAsync(a);
        if (path == null) return;
        try { DarkControls.Shell(AttachmentCache.CopyForOpening(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warn($"No se pudo abrir {a.Filename}.\n{ex.Message}"); }
    }

    private void Warn(string message)
    {
        Status?.Invoke(this, message.Replace('\n', ' '));
        MessageBox.Show(message, "Adjuntos", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>Copia el adjunto; devuelve false si el destino no se puede pisar (típico: está abierto en otro programa).</summary>
    private static bool TryCopy(string source, string destination)
    {
        try
        {
            File.Copy(source, destination, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task SaveAsAsync()
    {
        if (Selected is not { } a) return;
        using var dlg = new SaveFileDialog { FileName = a.Filename, Title = "Guardar adjunto" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var path = await EnsureDownloadedAsync(a);
        if (path == null) return;
        if (TryCopy(path, dlg.FileName)) Status?.Invoke(this, $"Guardado en {dlg.FileName}");
        else Warn($"No se pudo guardar en {dlg.FileName}.\nSi está abierto en otro programa, cerralo y volvé a intentar.");
    }

    private async Task CopyToWorkAsync(bool onlySelected)
    {
        if (_issue == null) return;
        var list = onlySelected ? (Selected is { } s ? new List<Attachment> { s } : new()) : _issue.Attachments ?? new();
        if (list.Count == 0) return;
        var folder = Path.Combine(_cfg.WorkFolderFor(_issue.Id), "adjuntos");
        if (!Directory.Exists(_cfg.WorkFolderFor(_issue.Id)) &&
            MessageBox.Show($"La carpeta de trabajo no existe:\n{_cfg.WorkFolderFor(_issue.Id)}\n\n¿Crearla?", "Carpeta de trabajo", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warn($"No se pudo crear {folder}.\n{ex.Message}"); return; }
        int n = 0;
        var busy = new List<string>();
        foreach (var a in list)
        {
            var path = await EnsureDownloadedAsync(a);
            if (path == null) continue;
            if (TryCopy(path, Path.Combine(folder, AttachmentCache.SafeName(a.Filename)))) n++;
            else busy.Add(a.Filename);
        }
        Status?.Invoke(this, $"{n} adjunto(s) copiados a {folder}");
        WorkFolderChanged?.Invoke(this, EventArgs.Empty);
        if (busy.Count > 0) Warn($"No se copiaron (¿están abiertos en otro programa?):\n{string.Join("\n", busy)}");
    }
}
