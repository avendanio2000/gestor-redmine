using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using RedmineGestor.Models;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Vista previa del adjunto seleccionado: imágenes y texto se dibujan acá; el resto (Word, Excel, PDF, correos…)
/// con el visor de Windows. Solo descarga y carga cuando la pestaña está visible.
/// </summary>
public sealed class PreviewPane : UserControl
{
    private const long AutoLimit = 30 * 1024 * 1024;
    private const int TextLimit = 512 * 1024;

    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".ico" };

    // se muestran como texto plano: así un .html o .svg nunca se ejecuta ni carga nada de afuera
    private static readonly HashSet<string> Texts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".sql", ".pks", ".pkb", ".prc", ".fnc", ".trg", ".xml", ".json", ".config", ".cs", ".js", ".ts",
        ".css", ".html", ".htm", ".svg", ".md", ".csv", ".ini", ".yml", ".yaml", ".bat", ".cmd", ".ps1", ".sh",
        ".aspx", ".ascx", ".cshtml", ".vb", ".java", ".py", ".properties", ".eml",
    };

    private readonly AttachmentCache _cache;
    private readonly SectionHeader _header = new("Vista previa");
    private readonly Panel _host = new() { Dock = DockStyle.Fill, BackColor = Theme.Back };
    private readonly Button _open = DarkControls.Button("Abrir", primary: true);
    private readonly Button _byPages = DarkControls.Button("Páginas"); // documentos de Word, planillas y presentaciones
    private readonly Dictionary<int, string> _converted = new(); // PDF ya generado de cada adjunto, en esta sesión
    private readonly Font _icons = new("Segoe MDL2 Assets", 8F);
    private readonly Button _previous = DarkControls.Button("\uE76B"), _following = DarkControls.Button("\uE76C"); // pasar página
    private readonly Button _enlarge = DarkControls.Button("\uE740"); // abrir la ventana de lectura
    private readonly ToolTip _tip = new();
    private readonly AppConfig? _cfg;
    private WordView? _wordView;   // el Word embebido; se conserva entre documentos para no arrancarlo cada vez
    private bool _opening;         // Word está abriendo: no se cambia de documento a mitad
    private (int IssueId, Attachment? Attachment)? _next;
    private ShellPreview? _shell;
    private Panel? _shellSurface;
    private Image? _image;
    private int _issueId;
    private Attachment? _attachment;
    private int _shownId;
    private int _version;

    // lo que se está mostrando, para poder leerlo en voz alta
    private string _filePath = "";
    private TextBoxBase? _textView;
    private PictureBox? _imageBox;
    private RectangleF? _imageSelection;
    private PdfView? _pdf;

    /// <summary>Cambió el adjunto mostrado (para cortar la lectura en voz alta).</summary>
    public event EventHandler? ContentChanged;

    /// <summary>Ya está puesto el adjunto nuevo (ver AttachmentId).</summary>
    public event EventHandler? AttachmentChanged;

    /// <summary>Se pidió abrir la ventana de lectura de lo que se está viendo (ver LendTo).</summary>
    public event EventHandler? ReaderRequested;

    /// <summary>Cambió lo que se estaba viendo mientras estaba en la ventana de lectura (ya volvió acá).</summary>
    public event EventHandler? LentClosed;

    // lo que está en la ventana de lectura, la foto que queda en su lugar y de dónde salió la franja de lectura
    private ReaderView? _lent;
    private PictureBox? _frozen;
    private Control? _stripHome;

    /// <summary>true si lo que se ve se divide en páginas (documento por páginas o PDF).</summary>
    internal bool ShowsPages => (WordShown && _wordView!.HasDocument) || _pdf != null;

    /// <summary>true si hay algo para abrir en la ventana de lectura.</summary>
    internal bool CanEnlarge => !_opening && (ShowsPages || _imageBox != null);

    /// <summary>
    /// Muda a ese panel el documento por páginas, el PDF o la imagen que se está viendo, dejando en su lugar una foto
    /// de cómo se veía. Devuelve null si lo que hay no se puede ampliar.
    /// </summary>
    internal ReaderView? LendTo(Panel surface)
    {
        if (_lent != null || _opening) return null;
        ReaderView? view = WordShown && _wordView!.HasDocument ? new WordReaderView(_wordView)
            : _pdf != null ? new PdfReaderView(_pdf)
            : _imageBox != null && _image != null ? new ImageReaderView(_imageBox, _image)
            : null;
        if (view == null) return null;

        Freeze();
        _lent = view;
        try
        {
            view.Lend(surface);
            // en PDF e imágenes la lectura se sigue en la franja de abajo: va con la vista
            if (view is not WordReaderView && _readingStrip is { Parent: { } home } strip)
            {
                _stripHome = home;
                surface.Controls.Add(strip); // queda detrás de la vista: se acopla abajo y la vista ocupa el resto
            }
        }
        catch
        {
            ReturnLent();
            throw;
        }
        return view;
    }

    /// <summary>Trae de vuelta lo que estaba en la ventana de lectura.</summary>
    internal void ReturnLent()
    {
        if (_lent is not { } view) return;
        _lent = null;
        if (_stripHome != null && _readingStrip != null) _stripHome.Controls.Add(_readingStrip);
        _stripHome = null;
        view.Return();
        // recién ahora se saca la foto: así no se ve el hueco ni mientras vuelve
        _frozen?.Image?.Dispose();
        _frozen?.Dispose();
        _frozen = null;
    }

    private void Freeze()
    {
        if (_host.Parent is not { } parent || FindForm() is not { } form) return;
        var area = _host.Bounds;
        if (_readingStrip is { Visible: true } strip && strip.Parent == parent) area = Rectangle.Union(area, strip.Bounds);
        _frozen = WindowImage.Cover(form, parent, area);
    }

    public int AttachmentId => _attachment?.Id ?? 0;
    public string AttachmentName => _attachment?.Filename ?? "";

    /// <summary>
    /// Agrega un panel debajo de la vista previa, separado por un divisor como el de los adjuntos. Empieza plegado.
    /// </summary>
    public SplitContainer AttachBottomPanel(Control panel)
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2, SplitterWidth = 5,
            BackColor = Theme.Border, Panel2Collapsed = true,
        };
        split.Panel1.BackColor = split.Panel2.BackColor = Theme.Back;
        Controls.Remove(_host);
        split.Panel1.Controls.Add(_host);
        _readingBox = new RichTextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false, BorderStyle = BorderStyle.None,
            BackColor = Theme.Panel, ForeColor = Theme.TextMain, Font = Theme.Value,
        };
        _readingStrip = new Panel { Dock = DockStyle.Bottom, Visible = false, BackColor = Theme.Panel, Padding = new Padding(10, 6, 2, 4) };
        _readingStrip.Controls.Add(_readingBox);
        _readingStrip.Paint += (_, e) => { using var line = new Pen(Theme.Accent, 2f); e.Graphics.DrawLine(line, 0, 1, _readingStrip.Width, 1); };
        split.Panel1.Controls.Add(_readingStrip); // se acopla abajo; la vista ocupa el resto
        panel.Dock = DockStyle.Fill;
        split.Panel2.Controls.Add(panel);
        Controls.Add(split);
        split.BringToFront(); // se acopla después del encabezado y ocupa lo que queda
        return split;
    }
    public PreviewPane(AttachmentCache cache, AppConfig? cfg = null)
    {
        _cache = cache;
        _cfg = cfg;
        BackColor = Theme.Back;
        _open.Click += async (_, _) => await OpenAsync();
        foreach (var (arrow, step, tip) in new[] { (_previous, -1, "Página anterior"), (_following, 1, "Página siguiente") })
        {
            arrow.Font = _icons;
            arrow.AutoSize = false;
            arrow.Size = new Size(Theme.S(22), Theme.S(21));
            arrow.Padding = Padding.Empty;
            arrow.Margin = new Padding(0, 0, Theme.S(3), 0);
            arrow.Visible = false;
            arrow.Click += (_, _) => TurnPage(step);
            _tip.SetToolTip(arrow, tip);
            _header.Buttons.Controls.Add(arrow);
        }
        _enlarge.Font = _icons;
        _enlarge.AutoSize = false;
        _enlarge.Size = new Size(Theme.S(24), Theme.S(21));
        _enlarge.Padding = Padding.Empty;
        _enlarge.Margin = new Padding(0, 0, Theme.S(3), 0);
        _enlarge.Visible = false;
        _enlarge.Click += (_, _) => ReaderRequested?.Invoke(this, EventArgs.Empty);
        _tip.SetToolTip(_enlarge, "Leer en una ventana grande");
        _header.Buttons.Controls.Add(_enlarge);
        _byPages.Font = Theme.Tiny;
        _byPages.AutoSize = false;
        _byPages.Size = new Size(Theme.S(50), Theme.S(21));
        _byPages.Padding = Padding.Empty;
        _byPages.Margin = new Padding(0, 0, Theme.S(4), 0);
        _byPages.Visible = false;
        _byPages.Click += async (_, _) => await TogglePagesAsync();
        _header.Buttons.Controls.Add(_byPages);
        // "Abrir" con el mismo alto que los demás botones de la fila (solo el ancho sale del texto)
        int openWidth = _open.PreferredSize.Width;
        _open.AutoSize = false;
        _open.Size = new Size(openWidth, Theme.S(21));
        _open.Padding = Padding.Empty;
        _header.Buttons.Controls.Add(_open);
        PaintPagesButton();
        Controls.Add(_host);
        Controls.Add(_header);
        VisibleChanged += async (_, _) => { if (Visible) await RenderAsync(); };
        _host.Resize += (_, _) => ResizeShell();
        ShowMessage("Elegí un adjunto en la grilla de abajo.");
    }

    /// <summary>Cambia el adjunto a previsualizar (null para vaciar).</summary>
    public async void SetAttachment(int issueId, Attachment? attachment)
    {
        if (_opening) { _next = (issueId, attachment); return; } // se atiende cuando Word termine
        if (attachment?.Id == _attachment?.Id) return;
        ContentChanged?.Invoke(this, EventArgs.Empty);
        _issueId = issueId;
        _attachment = attachment;
        _shownId = 0;
        _version++;
        Unload();
        AttachmentChanged?.Invoke(this, EventArgs.Empty);
        _header.SetTitle(attachment?.Filename ?? "Vista previa");
        _open.Enabled = attachment != null;
        _byPages.Visible = _cfg != null && attachment != null
            && (IsWord(Path.GetExtension(attachment.Filename)) || OfficeExport.Supports(Path.GetExtension(attachment.Filename)));
        PaintPagesButton(); // Word y el resto de Office se recuerdan por separado
        if (attachment == null) ShowMessage("Elegí un adjunto en la grilla de abajo.");
        else await RenderAsync();
    }

    private async Task RenderAsync(bool force = false)
    {
        if (_opening || !Visible || _attachment is not { } a || _shownId == a.Id) return;
        if (!force && a.Filesize > AutoLimit && !_cache.IsCached(_issueId, a))
        {
            var go = DarkControls.Button("Descargar y previsualizar");
            go.Click += async (_, _) => await RenderAsync(force: true);
            ShowMessage($"El archivo pesa {DarkControls.Size(a.Filesize)}.", go);
            return;
        }

        _shownId = a.Id;
        int version = ++_version;
        try
        {
            ShowMessage("Cargando vista previa…", busy: true);
            var path = await _cache.GetAsync(_issueId, a);
            if (version != _version || IsDisposed) return;
            _host.Update();
            _filePath = path;
            var extension = Path.GetExtension(a.Filename);
            if (Images.Contains(extension)) ShowImage(path);
            else if (Texts.Contains(extension)) ShowText(path);
            // los PDF los dibuja el motor de Windows: el visor registrado (Adobe) no arranca dentro de la app
            else if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) ShowPdf(path);
            else if (_cfg is { WordByPages: true } && IsWord(extension)) await ShowWordAsync(path, version);
            else if (_cfg is { OfficeByPages: true } && OfficeExport.Supports(extension)) await ShowConvertedAsync(path, version, a.Id);
            else ShowWithWindows(path, extension);
        }
        catch (Exception ex)
        {
            if (version != _version || IsDisposed) return;
            ShowMessage("No se pudo mostrar la vista previa.\n" + ex.Message
                + (IsWord(Path.GetExtension(a.Filename)) ? "\n\nSi se repite, cerrá los procesos de Word sin ventana desde el Administrador de tareas."
                    : _cfg is { OfficeByPages: true } && OfficeExport.Supports(Path.GetExtension(a.Filename)) ? "\n\nDesactivá «Páginas» para verlo como siempre." : ""));
        }
    }

    // ── Word por páginas ───────────────────────────────────────────────────

    private static bool IsWord(string extension) => extension.ToLowerInvariant() is ".docx" or ".doc" or ".docm" or ".rtf" or ".odt";

    private bool WordShown => _wordView != null && _host.Controls.Contains(_wordView);

    /// <summary>Word está abriendo un documento (mientras tanto no conviene cerrar la ventana).</summary>
    public bool OpeningWord => _opening;

    private async Task ShowWordAsync(string path, int version)
    {
        await Task.Yield(); // que la ventana termine de dibujarse antes de la pausa de abrir Word
        if (version != _version || IsDisposed) return;
        Unload();
        _wordView ??= new WordView { Dock = DockStyle.Fill };
        _host.Controls.Add(_wordView);
        _opening = true;
        try
        {
            // abrir Word traba la ventana: la barrita va aparte para que se siga moviendo
            using var wait = new FloatingLoadBar(LoadBar.Under(_host.RectangleToScreen(_host.ClientRectangle), WordView.OpeningText, _host.DeviceDpi), _wordView.BackColor);
            // una copia propia en la carpeta temporal: ni la que usa la app ni la que se entrega con "Abrir"
            _wordView.Open(AttachmentCache.CopyForOpening(path, Path.Combine(Path.GetTempPath(), "RedmineGestor-vista")), wait.Dispose);
            _previous.Visible = _following.Visible = _enlarge.Visible = true;
            OrderHeader();
        }
        catch (Exception ex)
        {
            Unload();
            ShowMessage("No se pudo abrir con Word.\n" + ex.Message + "\nDesactivá «Páginas» para verlo continuo.");
        }
        finally
        {
            _opening = false;
            if (_next is { } next)
            {
                _next = null;
                BeginInvoke(() => SetAttachment(next.IssueId, next.Attachment));
            }
        }
    }

    // ── planillas y presentaciones por páginas ─────────────────────────────

    private async Task ShowConvertedAsync(string path, int version, int attachmentId)
    {
        if (!_converted.TryGetValue(attachmentId, out var pdf) || !File.Exists(pdf))
        {
            var extension = Path.GetExtension(path);
            ShowMessage($"Preparando las páginas con {OfficeExport.Program(extension)}…", busy: true);
            var copy = AttachmentCache.CopyForOpening(path, Path.Combine(Path.GetTempPath(), "RedmineGestor-vista"));
            pdf = Path.Combine(Path.GetDirectoryName(copy)!, $"{Path.GetFileNameWithoutExtension(copy)}-{attachmentId}-{Environment.TickCount64}.pdf");
            await OfficeExport.ToPdfAsync(copy, pdf);
            if (version != _version || IsDisposed) return; // mientras tanto se eligió otra cosa
            _converted[attachmentId] = pdf;
        }
        ShowPdf(pdf, OfficeExport.MaxPages);
        _filePath = pdf; // la lectura y el reconocimiento trabajan sobre las páginas que se ven
    }

    private bool ShowsOffice => _attachment != null && OfficeExport.Supports(Path.GetExtension(_attachment.Filename));

    private async Task TogglePagesAsync()
    {
        if (_cfg == null || _opening) return;
        if (ShowsOffice)
        {
            _cfg.OfficeByPages = !_cfg.OfficeByPages;
            _cfg.Save();
            PaintPagesButton();
            ContentChanged?.Invoke(this, EventArgs.Empty);
            _shownId = 0;
            _version++;
            Unload();
            await RenderAsync();
            return;
        }
        _cfg.WordByPages = !_cfg.WordByPages;
        _cfg.Save();
        PaintPagesButton();
        ContentChanged?.Invoke(this, EventArgs.Empty);
        _shownId = 0;
        _version++;
        Unload();
        if (!_cfg.WordByPages && _wordView != null)
        {
            // antes de usar el visor continuo, el Word propio tiene que haberse cerrado del todo
            ShowMessage("Cerrando Word…", busy: true);
            _opening = true;
            try { await _wordView.ShutdownAsync(); }
            finally { _opening = false; }
            if (_next is { } next)
            {
                _next = null;
                SetAttachment(next.IssueId, next.Attachment);
                return;
            }
        }
        await RenderAsync();
    }

    /// <summary>Durante el arrastre de un divisor, la ventana de Word se oculta.</summary>
    public void SuspendWord()
    {
        if (WordShown) _wordView!.Suspend();
    }

    public void ResumeWord()
    {
        if (WordShown) _wordView!.Resume();
    }

    private void PaintPagesButton()
    {
        bool on = ShowsOffice ? _cfg?.OfficeByPages == true : _cfg?.WordByPages == true;
        _byPages.BackColor = on ? Theme.Accent : Theme.Control;
        _byPages.ForeColor = on ? Color.White : Theme.Text;
        _byPages.FlatAppearance.BorderColor = on ? Theme.Accent : Theme.Border;
        _byPages.FlatAppearance.MouseOverBackColor = on ? Theme.AccentHover : Theme.Hover;
        var program = ShowsOffice ? OfficeExport.Program(Path.GetExtension(_attachment!.Filename)) : "Word";
        _tip.SetToolTip(_byPages, on ? $"Viendo por páginas con {program}. Clic para la vista de siempre" : $"Ver por páginas con {program} (la primera vez tarda unos segundos)");
    }

    private void ShowEnlarge()
    {
        _enlarge.Visible = true;
        OrderHeader();
    }

    /// <summary>Anterior, siguiente, ampliar, Páginas y Abrir: WinForms cambia el orden de los botones que aparecen después.</summary>
    private void OrderHeader()
    {
        var buttons = new Control[] { _previous, _following, _enlarge, _byPages, _open };
        for (int i = 0; i < buttons.Length; i++) _header.Buttons.Controls.SetChildIndex(buttons[i], i);
    }

    private void TurnPage(int step)
    {
        if (_opening || !WordShown) return;
        var (page, total) = _wordView!.GoPage(step);
        if (page > 0) _tip.SetToolTip(step < 0 ? _previous : _following, $"{(step < 0 ? "Página anterior" : "Página siguiente")} (en la {page} de {total})");
    }

    /// <summary>Cierra el Word embebido (al salir de la app).</summary>
    public void CloseWord() => _wordView?.Shutdown();

    private void ShowImage(string path)
    {
        // desde memoria, para no dejar el archivo tomado
        var image = Image.FromStream(new MemoryStream(ReadShared(path)));
        Unload();
        _image = image;
        var box = new PictureBox { Dock = DockStyle.Fill, BackColor = Theme.Back, Image = image, SizeMode = PictureBoxSizeMode.Zoom, Cursor = Cursors.Hand };
        // las imágenes chicas no se agrandan
        void Fit() => box.SizeMode = image.Width <= box.Width && image.Height <= box.Height ? PictureBoxSizeMode.CenterImage : PictureBoxSizeMode.Zoom;
        box.Resize += (_, _) => Fit();
        box.DoubleClick += async (_, _) => await OpenAsync();
        _host.Controls.Add(box);
        Fit();
        EnableImageSelection(box, image);
        ShowEnlarge();
    }

    private void ShowText(string path)
    {
        var text = Decode(ReadShared(path, TextLimit));
        if (new FileInfo(path).Length > TextLimit) text += "\n\n… (se muestra solo el comienzo; usá Abrir para ver todo)";

        Unload();
        var box = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both,
            BorderStyle = BorderStyle.None, BackColor = Theme.Back, ForeColor = Theme.TextMain, Font = Theme.Mono, MaxLength = 0,
            Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n"),
        };
        box.Select(0, 0);
        _host.Controls.Add(box);
        _textView = box;
    }

    private void ShowPdf(string path, int maxPages = 20)
    {
        Unload();
        _pdf = new PdfView(path, maxPages);
        _host.Controls.Add(_pdf);
        ShowEnlarge();
    }

    private static string Decode(byte[] bytes)
    {
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        var text = Encoding.UTF8.GetString(bytes);
        // si no era UTF-8 (típico en .sql viejos) se lee como Latin-1
        return text.Contains('�') ? Encoding.Latin1.GetString(bytes) : text.TrimStart('﻿');
    }

    private void ShowWithWindows(string path, string extension)
    {
        bool isMail = extension.Equals(".msg", StringComparison.OrdinalIgnoreCase);
        if (ShellPreview.FindHandler(extension) is not { } clsid)
        {
            if (isMail) ShowMail(path);
            else ShowMessage($"Windows no tiene un visor para los archivos {extension}.\nUsá Abrir para verlo con su programa.");
            return;
        }
        try
        {
            Unload();
            _shellSurface = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            _host.Controls.Add(_shellSurface);
            _shell = ShellPreview.Open(path, clsid, _shellSurface.Handle, _shellSurface.ClientRectangle, Theme.Back, Theme.TextMain);
        }
        catch (Exception) when (isMail)
        {
            // el visor de correo de Windows depende de Outlook: si no arranca, se lee el .msg directamente
            ShowMail(path);
        }
    }

    private void ShowMail(string path)
    {
        var mail = MsgReader.Read(path);
        Unload();
        var box = new RichTextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false, BorderStyle = BorderStyle.None,
            BackColor = Theme.Back, ForeColor = Theme.TextMain, Font = Theme.UiFont,
        };
        void Add(string text, Font font, Color color)
        {
            box.SelectionFont = font;
            box.SelectionColor = color;
            box.AppendText(text);
        }
        void Field(string name, string value)
        {
            if (value.Length == 0) return;
            Add(name + "  ", Theme.Bold, Theme.TextDim);
            Add(value + "\n", Theme.UiFont, Theme.TextMain);
        }
        Add((mail.Subject.Length > 0 ? mail.Subject : "(sin asunto)") + "\n\n", Theme.Value, Theme.TextMain);
        Field("De", mail.From);
        Field("Para", mail.To);
        Field("CC", mail.Cc);
        Field("Fecha", mail.Sent?.ToString("dd/MM/yyyy HH:mm") ?? "");
        Field("Adjuntos", string.Join(", ", mail.Attachments));
        Add("\n" + mail.Body.Replace("\r\n", "\n"), Theme.UiFont, Theme.Text);
        box.Select(0, 0);
        var margin = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back, Padding = new Padding(10, 8, 2, 4) };
        margin.Controls.Add(box);
        _host.Controls.Add(margin);
        _textView = box;
    }

    /// <summary>Arrastrar sobre la imagen marca la zona que se va a leer.</summary>
    private void EnableImageSelection(PictureBox box, Image image)
    {
        _imageBox = box;
        Point? start = null;
        Rectangle Shown()
        {
            double scale = box.SizeMode == PictureBoxSizeMode.CenterImage ? 1 : Math.Min((double)box.Width / image.Width, (double)box.Height / image.Height);
            int w = (int)(image.Width * scale), h = (int)(image.Height * scale);
            return new Rectangle((box.Width - w) / 2, (box.Height - h) / 2, w, h);
        }
        box.Cursor = Cursors.Cross;
        box.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) { start = e.Location; _imageSelection = null; box.Invalidate(); } };
        box.MouseMove += (_, e) =>
        {
            if (start is not { } s || e.Button != MouseButtons.Left) return;
            _imageSelection = RegionSelection.From(s, e.Location, Shown());
            box.Invalidate();
        };
        box.MouseUp += (_, _) => start = null;
        box.Paint += (_, e) => { if (_imageSelection is { } region) RegionSelection.Draw(e.Graphics, Shown(), region); };
    }

    private Panel? _readingStrip;
    private RichTextBox? _readingBox;

    /// <summary>
    /// Muestra bajo el documento el texto que se va a leer, para seguirlo. Devuelve el texto tal como quedó (el que
    /// hay que pasarle a la voz, para que coincidan las posiciones), cómo marcar cada palabra y cómo cerrar.
    /// </summary>
    internal (string Text, Action<int, int>? Highlight, Action? Finish) BeginReading(string text)
    {
        // con Word embebido se marca dentro del propio documento
        if (WordShown && _wordView!.HasDocument)
        {
            var word = _wordView;
            return (text, (start, length) => word.Mark(text.Substring(start, Math.Min(length, text.Length - start))), word.Unmark);
        }
        if (_readingStrip is not { } strip || _readingBox is not { } box) return (text, null, null);
        box.Text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        strip.Height = Math.Min(Theme.S(150), Math.Max(Theme.S(70), (strip.Parent?.Height ?? 400) / 2));
        strip.Visible = true;
        var marks = new TextHighlighter(box);
        return (box.Text, marks.Mark, () =>
        {
            if (strip.IsDisposed) return;
            strip.Visible = false;
            box.Clear();
        });
    }

    // ── texto para leer en voz alta ────────────────────────────────────────

    /// <summary>
    /// El texto de lo que se está viendo: la selección si hay una, o el documento completo. What describe qué es.
    /// Con <paramref name="wholeDocument"/> se ignora la selección.
    /// </summary>
    public async Task<(string Text, string What)> GetReadableTextAsync(IProgress<string> progress, CancellationToken ct, bool wholeDocument = false)
    {
        var path = _filePath;
        if (_textView is { } view)
            return view.SelectionLength > 0 && !wholeDocument ? (view.SelectedText, "la selección") : (view.Text, "el texto");

        if (_imageBox != null)
        {
            var region = wholeDocument ? null : _imageSelection;
            progress.Report("Reconociendo el texto de la imagen…");
            var text = await Background(() => OcrReader.Read(ReadShared(path), region, ct), ct);
            return (text, region != null ? "la selección" : "la imagen");
        }

        if (_pdf is { } pdf)
        {
            if (!wholeDocument && pdf.Selection is { } selection)
            {
                progress.Report("Reconociendo el texto de la zona marcada…");
                var text = await Background(() => OcrReader.Read(RenderPages(path, selection.Page + 1, ct)[^1], selection.Region, ct), ct);
                return (text, "la selección");
            }
            progress.Report("Leyendo el texto del PDF…");
            var full = await Background(() => DocumentText.Read(path), ct);
            if (full.Count(char.IsLetter) >= 20) return (full, "el documento");

            // es un PDF de imágenes: reconocimiento óptico página por página
            var scanned = await Background(() =>
            {
                var pages = RenderPages(path, 20, ct);
                var all = new StringBuilder();
                for (int i = 0; i < pages.Count; i++)
                {
                    progress.Report($"Reconociendo la página {i + 1} de {pages.Count}…");
                    all.AppendLine(OcrReader.Read(pages[i], null, ct));
                }
                return all.ToString();
            }, ct);
            return (scanned, "el documento");
        }

        if (WordShown && _wordView!.HasDocument)
        {
            if (wholeDocument) return (await Background(() => DocumentText.Read(path), ct), "el documento");
            return _wordView.TextToRead();
        }

        if (_shellSurface is { } surface)
        {
            var handle = surface.Handle;
            var selected = wholeDocument ? "" : await Task.Run(() => SelectedInViewer(handle), ct);
            if (selected.Length > 0) return (selected, "la selección");
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension == ".rtf")
            {
                using var rtf = new RichTextBox();
                rtf.LoadFile(path, RichTextBoxStreamType.RichText);
                return (rtf.Text, "el documento");
            }
            if (extension == ".msg")
            {
                var mail = MsgReader.Read(path);
                return ($"{mail.Subject}.\nDe {mail.From}.\n{mail.Body}", "el correo");
            }
            progress.Report("Leyendo el texto del documento…");
            return (DocumentText.Read(path), "el documento");
        }
        return ("", "");
    }

    /// <summary>
    /// Trabajo en segundo plano que se puede cancelar. La cancelación se atrapa adentro y devuelve vacío (quien llama
    /// mira el token): si saliera del hilo, Visual Studio se detiene ahí como si fuera un error.
    /// </summary>
    private static Task<string> Background(Func<string> work, CancellationToken ct) => Task.Run(() =>
    {
        try { return work(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return ""; }
    });

    /// <summary>Lee un archivo aunque otro programa lo tenga abierto para escribir.</summary>
    private static byte[] ReadShared(string path, long max = long.MaxValue)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[Math.Min(max, file.Length)];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static List<byte[]> RenderPages(string path, int count, CancellationToken ct)
    {
        var pages = new PageList();
        PdfRenderer.Render(path, 1700, count, pages, ct);
        return pages;
    }

    private sealed class PageList : List<byte[]>, IProgress<PdfPageImage>
    {
        public void Report(PdfPageImage value) => Add(value.Png);
    }

    /// <summary>Lo seleccionado dentro del visor de Windows (Word), por la accesibilidad. No usa el portapapeles.</summary>
    private static string SelectedInViewer(IntPtr surface)
    {
        try
        {
            var root = AutomationElement.FromHandle(surface);
            var withText = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsTextPatternAvailableProperty, true));
            foreach (AutomationElement element in withText)
            {
                var pattern = (TextPattern)element.GetCurrentPattern(TextPattern.Pattern);
                var text = string.Join("\n", pattern.GetSelection().Select(r => r.GetText(-1))).Trim();
                if (text.Length > 0) return text;
            }
        }
        catch (Exception)
        {
            // el visor no permite consultar la selección: se lee el documento completo
        }
        return "";
    }

    private void ResizeShell()
    {
        if (_shell != null && _shellSurface != null) _shell.Resize(_shellSurface.ClientRectangle);
    }

    private void ShowMessage(string message, Button? button = null, bool busy = false)
    {
        Unload();
        var label = new Label
        {
            Text = message, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Theme.TextDim, Font = Theme.UiFont, Padding = new Padding(16),
        };
        _host.Controls.Add(label);
        if (busy)
        {
            // mientras se espera, una barrita en movimiento debajo del mensaje
            var wait = new LoadBar { Surface = _host.BackColor, Thickness = LoadBar.WaitThickness };
            label.Controls.Add(wait);
            label.Resize += (_, _) => wait.Bounds = LoadBar.Under(label.ClientRectangle, message, label.DeviceDpi);
            wait.Bounds = LoadBar.Under(label.ClientRectangle, message, label.DeviceDpi);
        }
        if (button == null) return;
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(16) };
        bar.Controls.Add(button);
        _host.Controls.Add(bar);
    }

    private void Unload()
    {
        if (_lent != null)
        {
            ReturnLent(); // primero vuelve, así se descarta con el resto
            LentClosed?.Invoke(this, EventArgs.Empty);
        }
        _previous.Visible = _following.Visible = _enlarge.Visible = false;
        // el control de Word no se descarta: cierra su documento y queda para el próximo
        if (WordShown)
        {
            _wordView!.CloseDocument();
            _host.Controls.Remove(_wordView);
        }
        _shell?.Dispose();
        _shell = null;
        _shellSurface = null;
        _textView = null;
        _imageBox = null;
        _imageSelection = null;
        _pdf = null;
        foreach (var c in _host.Controls.Cast<Control>().ToList()) c.Dispose();
        _host.Controls.Clear();
        _image?.Dispose();
        _image = null;
    }

    private async Task OpenAsync()
    {
        if (_attachment is not { } a) return;
        try
        {
            DarkControls.Shell(AttachmentCache.CopyForOpening(await _cache.GetAsync(_issueId, a)));
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Adjuntos", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Unload();
            _wordView?.Shutdown();
            _wordView?.Dispose();
            _tip.Dispose();
            _icons.Dispose();
        }
        base.Dispose(disposing);
    }
}
