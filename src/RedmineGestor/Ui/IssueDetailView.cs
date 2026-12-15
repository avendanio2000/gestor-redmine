using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;
using RedmineGestor.Models;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Detalle del ticket dibujado como un documento: encabezado con borde del color del estado, los datos principales
/// en tres tarjetas, campos personalizados, descripción, subtareas e histórico.
/// </summary>
public sealed partial class IssueDetailView : Control
{
    private abstract class Block
    {
        public Rectangle Bounds;
        public abstract void Paint(Graphics g, Rectangle r);
    }

    private sealed class PaintBlock(Action<Graphics, Rectangle> paint) : Block
    {
        public override void Paint(Graphics g, Rectangle r) => paint(g, r);
    }

    private const int Pad = 14;
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
    private const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right, Visible = false, SmallChange = 30 };
    private readonly List<Block> _blocks = new();
    private readonly List<(Rectangle Rect, Action Click)> _links = new();
    private readonly List<(Rectangle Rect, string Text)> _tips = new();
    private readonly ToolTip _tip = new();
    private int _hotTip = -1;
    private readonly IssueRepository _repo;
    private readonly AppConfig _cfg;
    private Issue? _issue;
    private bool _loading;
    private string? _error;
    private int _contentH;
    private int _layoutWidth = -1;

    public event EventHandler<int>? IssueLinkClicked;
    public event EventHandler<Issue>? OpenInBrowser;

    /// <summary>Qué dibuja esta vista. Con el encabezado fijado se usan dos: una solo la tarjeta y otra el resto.</summary>
    public DetailPart Part { get; set; } = DetailPart.All;

    /// <summary>Margen derecho extra: la tarjeta fijada deja el lugar de la barra del contenido para quedar alineada.</summary>
    public int RightReserve { get; set; }

    public int ContentHeight => _contentH;
    public int ScrollWidth => _scroll.Visible ? _scroll.Width : 0;

    public event EventHandler? LayoutDone;
    public event EventHandler? PinRequested;
    public event EventHandler? ColorRequested;
    public event EventHandler<int>? WheelPassed;

    private Rectangle _headerRect;
    private Point _menuPoint;
    private Point? _mouse;

    // textos que se pueden leer en voz alta ("desc" y "nota:N"): sus tarjetas en pantalla y dónde quedó cada texto
    private readonly List<Rectangle> _readRects = new();
    private readonly Dictionary<string, (int Top, WrappedText Text)> _readable = new();
    private string _readingKey = "";
    private (int Start, int Length)? _word;

    /// <summary>Pedido de leer (o de dejar de leer) uno de esos textos.</summary>
    public event EventHandler<(string Key, string Text)>? ReadRequested;

    /// <summary>Ese texto se está leyendo: su botón queda a la vista, como "detener".</summary>
    public void BeginReading(string key)
    {
        _readingKey = key;
        _word = null;
        Invalidate();
    }

    /// <summary>Marca la palabra que suena y, si quedó fuera de la vista, desplaza hasta ella.</summary>
    public void Highlight(string key, int start, int length)
    {
        if (key != _readingKey) return;
        _word = (start, length);
        if (_scroll.Visible && _readable.TryGetValue(key, out var block))
        {
            int line = block.Top + block.Text.TopOf(start);
            if (line < _scroll.Value + 8 || line + block.Text.LineHeight > _scroll.Value + ClientSize.Height - 8)
                _scroll.Value = Math.Clamp(line - ClientSize.Height / 3, 0, Math.Max(0, _scroll.Maximum - _scroll.LargeChange + 1));
        }
        Invalidate();
    }

    public void EndReading()
    {
        _readingKey = "";
        _word = null;
        Invalidate();
    }

    private (int, int)? WordOf(string key) => key == _readingKey ? _word : null;

    /// <summary>Botones + y − del encabezado: seguir o dejar de seguir el ticket mostrado.</summary>
    public event EventHandler<(int Id, bool Follow)>? FollowRequested;

    /// <summary>Botón del reloj de arena del encabezado: ver las horas imputadas al ticket mostrado.</summary>
    public event EventHandler<Issue>? TimeRequested;

    /// <summary>Botón del lápiz del encabezado: editar los campos principales del ticket mostrado.</summary>
    public event EventHandler<Issue>? EditRequested;

    public IssueDetailView(IssueRepository repo, AppConfig cfg)
    {
        _repo = repo;
        _cfg = cfg;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Back;
        Controls.Add(_scroll);
        _scroll.ValueChanged += (_, _) => Invalidate();

        var menu = new ContextMenuStrip { Renderer = Theme.Renderer, ForeColor = Theme.Text };
        menu.Items.Add("Copiar número y título", null, (_, _) => { if (_issue != null) Clipboard.SetText($"#{_issue.Id} {_issue.Subject}"); });
        menu.Items.Add("Copiar descripción", null, (_, _) => { if (!string.IsNullOrEmpty(_issue?.Description)) Clipboard.SetText(_issue.Description); });
        menu.Items.Add("Copiar enlace", null, (_, _) => { if (_issue != null) Clipboard.SetText($"{_cfg.RedmineUrl.TrimEnd('/')}/issues/{_issue.Id}"); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Abrir en Redmine", null, (_, _) => { if (_issue != null) OpenInBrowser?.Invoke(this, _issue); });
        var separator = new ToolStripSeparator();
        var pin = new ToolStripMenuItem("Fijar encabezado", null, (_, _) => PinRequested?.Invoke(this, EventArgs.Empty));
        var color = new ToolStripMenuItem("Color de fondo del encabezado…", null, (_, _) => ColorRequested?.Invoke(this, EventArgs.Empty));
        pin.ForeColor = color.ForeColor = Theme.Text;
        menu.Items.AddRange(new ToolStripItem[] { separator, pin, color });
        menu.Opening += (_, _) =>
        {
            bool onHeader = _headerRect.Contains(_menuPoint);
            separator.Visible = pin.Visible = color.Visible = onHeader;
            pin.Checked = _cfg.HeaderPinned;
        };
        MouseDown += (_, e) => _menuPoint = e.Location;
        ContextMenuStrip = menu;
    }

    public Issue? Issue => _issue;

    public void ShowLoading(Issue summary)
    {
        _issue = summary;
        _loading = true;
        _error = null;
        _scroll.Value = 0;
        Rebuild();
    }

    public void ShowIssue(Issue detail)
    {
        _issue = detail;
        _loading = false;
        _error = null;
        Rebuild();
    }

    public void ShowError(string message)
    {
        if (_issue != null && _issue.CreatedOn == default) _issue.Subject = "No se pudo cargar";
        _loading = false;
        _error = message;
        Rebuild();
    }

    public void Clear()
    {
        _issue = null;
        _loading = false;
        _error = null;
        Rebuild();
    }

    // ── layout ─────────────────────────────────────────────────────────────

    private int ContentWidth => Math.Max(260, ClientSize.Width - (_scroll.Visible ? _scroll.Width : 0) - RightReserve - 2 * Pad);

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (ContentWidth != _layoutWidth) Rebuild();
    }

    public void Rebuild()
    {
        if (Part == DetailPart.HeaderOnly)
        {
            _scroll.Visible = false;
            _scroll.Value = 0;
            BuildBlocks();
            Invalidate();
            LayoutDone?.Invoke(this, EventArgs.Empty);
            return;
        }
        BuildBlocks();
        bool need = _contentH > ClientSize.Height;
        if (need != _scroll.Visible)
        {
            _scroll.Visible = need;
            BuildBlocks(); // el ancho útil cambió
        }
        if (_scroll.Visible)
        {
            _scroll.Maximum = _contentH;
            _scroll.LargeChange = Math.Max(1, ClientSize.Height);
            _scroll.Value = Math.Min(_scroll.Value, Math.Max(0, _contentH - ClientSize.Height));
        }
        else _scroll.Value = 0;
        Invalidate();
        LayoutDone?.Invoke(this, EventArgs.Empty);
    }

    private static int Measure(string text, Font f, int width)
        => string.IsNullOrEmpty(text) ? 0 : TextRenderer.MeasureText(text, f, new Size(width, int.MaxValue), Wrap).Height;

    private void BuildBlocks()
    {
        _blocks.Clear();
        _readable.Clear();
        int w = ContentWidth;
        _layoutWidth = w;
        int y = Pad;
        if (_issue == null)
        {
            _contentH = 0;
            return;
        }
        var issue = _issue;

        // 1) encabezado
        if (Part == DetailPart.BodyOnly) y = 4;
        else
        {
            int titleH = Measure(issue.Subject, Theme.Title, w - 28);
            var parent = issue.Parent != null ? _repo.Find(issue.Parent.Id) : null;
            int headH = 12 + 22 + titleH + 6 + 18 + (issue.Parent != null ? 20 : 0) + 12;
            Add(new Rectangle(Pad, y, w, headH), (g, r) => PaintHeader(g, r, issue, parent, titleH));
            y += headH + 10;
            if (Part == DetailPart.HeaderOnly)
            {
                _contentH = y - 4;
                return;
            }
        }

        // un ticket que no estaba en ninguna lista todavía no tiene datos: solo encabezado y avisos
        bool stub = issue.CreatedOn == default;

        // 2) datos principales
        if (!stub) y = AddSummary(y, w, issue);

        if (_error != null)
        {
            int eh = Measure(_error, Theme.UiFont, w - 20) + 20;
            Add(new Rectangle(Pad, y, w, eh), (g, r) =>
            {
                Theme.FillRound(g, r, 6, Theme.Mix(Theme.Down, 40, Theme.Back), Theme.Mix(Theme.Down, 160, Theme.Back));
                TextRenderer.DrawText(g, _error, Theme.UiFont, Rectangle.Inflate(r, -10, -10), Theme.TextMain, Wrap);
            });
            y += eh + 10;
        }
        if (_loading)
        {
            Add(new Rectangle(Pad, y, w, 24), (g, r) => TextRenderer.DrawText(g, "Cargando detalle, notas y adjuntos…", Theme.UiFont, r, Theme.TextDim, One | TextFormatFlags.VerticalCenter));
            y += 30;
        }

        if (stub)
        {
            _contentH = y + Pad;
            return;
        }

        // 3) campos personalizados (sin los vacíos)
        var cfs = issue.CustomFields.Where(c => c.RawValues.Count > 0).Select(c => (Name: c.Name.Trim(), Value: _repo.CustomFieldText(_cfg, c))).ToList();
        if (cfs.Count > 0)
        {
            y = Section(y, w, $"Campos personalizados ({cfs.Count})");
            int pairCols = w >= 640 ? 2 : 1;
            int colW = (w - (pairCols - 1) * 16) / pairCols;
            int keyW = Math.Min(190, colW / 2);
            for (int i = 0; i < cfs.Count; i += pairCols)
            {
                int rowH = 0;
                for (int c = 0; c < pairCols && i + c < cfs.Count; c++)
                    rowH = Math.Max(rowH, Math.Max(Measure(cfs[i + c].Value, Theme.UiFont, colW - keyW - 8), Measure(cfs[i + c].Name, Theme.Small, keyW - 4)));
                rowH += 8;
                for (int c = 0; c < pairCols && i + c < cfs.Count; c++)
                {
                    var (name, value) = cfs[i + c];
                    var rect = new Rectangle(Pad + c * (colW + 16), y, colW, rowH);
                    Add(rect, (g, r) =>
                    {
                        TextRenderer.DrawText(g, name, Theme.Small, new Rectangle(r.X, r.Y + 4, keyW - 4, r.Height), Theme.TextDim, Wrap);
                        TextRenderer.DrawText(g, value, Theme.UiFont, new Rectangle(r.X + keyW, r.Y + 3, r.Width - keyW - 8, r.Height), Theme.Text, Wrap);
                        using var p = new Pen(Theme.Border);
                        g.DrawLine(p, r.X, r.Bottom - 1, r.Right, r.Bottom - 1);
                    });
                }
                y += rowH;
            }
            y += 10;
        }

        // 4) descripción
        var desc = CleanText(issue.Description);
        y = Section(y, w, "Descripción");
        bool readable = desc.Length > 0;
        if (!readable) desc = "(sin descripción)";
        int side = readable ? Theme.S(22) : 0; // lugar del botón de lectura, para que no tape el texto
        var description = new WrappedText(desc, Theme.UiFont, w - 24 - side);
        int dh = description.Height + 20;
        if (readable) _readable["desc"] = (y + 10, description);
        Add(new Rectangle(Pad, y, w, dh), (g, r) =>
        {
            Theme.FillRound(g, r, 6, Theme.Panel, Theme.Border);
            description.Draw(g, new Point(r.X + 12, r.Y + 10), Theme.Text, WordOf("desc"));
            if (readable) PaintReadButton(g, r, "desc", desc);
        });
        y += dh + 12;

        // 5) subtareas
        if (issue.Children is { Count: > 0 } kids)
        {
            y = Section(y, w, $"Subtareas ({kids.Count})");
            foreach (var k in kids)
            {
                var known = _repo.Find(k.Id);
                var text = $"#{k.Id}  {k.Subject}";
                var status = known?.StatusName ?? k.Tracker?.Name ?? "";
                var rect = new Rectangle(Pad, y, w, 24);
                Add(rect, (g, r) =>
                {
                    var sc = Theme.StatusColor(known?.StatusName);
                    using (var b = new SolidBrush(sc)) g.FillEllipse(b, r.X + 4, r.Y + 8, 8, 8);
                    var sw = TextRenderer.MeasureText(status, Theme.Small).Width;
                    TextRenderer.DrawText(g, text, Theme.UiFont, new Rectangle(r.X + 18, r.Y, r.Width - sw - 24, r.Height), Theme.AccentSoft, One | TextFormatFlags.VerticalCenter);
                    TextRenderer.DrawText(g, status, Theme.Small, new Rectangle(r.Right - sw, r.Y, sw, r.Height), Theme.TextDim, One | TextFormatFlags.VerticalCenter);
                    _links.Add((r, () => IssueLinkClicked?.Invoke(this, k.Id)));
                });
                y += 24;
            }
            y += 10;
        }

        // 6) relaciones
        if (issue.Relations is { Count: > 0 } rels)
        {
            y = Section(y, w, $"Peticiones relacionadas ({rels.Count})");
            foreach (var rel in rels)
            {
                int other = rel.IssueId == issue.Id ? rel.IssueToId : rel.IssueId;
                var known = _repo.Find(other);
                var text = $"{RelationLabel(rel.RelationType)} #{other}" + (known != null ? $"  {known.Subject}" : "");
                var rect = new Rectangle(Pad, y, w, 22);
                Add(rect, (g, r) =>
                {
                    TextRenderer.DrawText(g, text, Theme.UiFont, r, Theme.AccentSoft, One | TextFormatFlags.VerticalCenter);
                    _links.Add((r, () => IssueLinkClicked?.Invoke(this, other)));
                });
                y += 22;
            }
            y += 10;
        }

        // 7) histórico (lo más nuevo arriba)
        if (issue.Journals is { Count: > 0 } journals)
        {
            y = Section(y, w, $"Histórico ({journals.Count})");
            foreach (var j in journals.OrderByDescending(j => j.CreatedOn))
            {
                var lines = j.Details.Select(d => "• " + DescribeDetail(d, issue)).ToList();
                var notes = CleanText(j.Notes);
                int inner = w - 24;
                int h = 10 + 18;
                int detailsH = lines.Count > 0 ? Measure(string.Join("\n", lines), Theme.Small, inner) + 4 : 0;
                var wrapped = notes.Length > 0 ? new WrappedText(notes, Theme.UiFont, inner - 14 - Theme.S(22)) : null;
                int notesH = wrapped != null ? wrapped.Height + 14 : 0;
                h += detailsH + notesH + 10;
                var jj = j;
                var key = "nota:" + j.Id;
                if (wrapped != null) _readable[key] = (y + 38 + detailsH, wrapped);
                Add(new Rectangle(Pad, y, w, h), (g, r) =>
                {
                    var note = PaintJournal(g, r, jj, lines, wrapped, detailsH, WordOf(key));
                    if (wrapped != null) PaintReadButton(g, note, key, notes);
                });
                y += h + 6;
            }
        }
        _contentH = y + Pad;
    }

    /// <summary>
    /// Play chico arriba a la derecha de un texto propio (descripción o nota): aparece con el mouse encima y mientras
    /// se lee. Si el texto empieza más arriba de lo visible, el botón baja con el desplazamiento.
    /// </summary>
    private void PaintReadButton(Graphics g, Rectangle card, string key, string text)
    {
        _readRects.Add(card);
        bool reading = key == _readingKey;
        if (!reading && !(_mouse is { } m && card.Contains(m))) return;
        int size = Theme.S(18);
        int top = card.Height < size + 12 ? card.Top + (card.Height - size) / 2 : Math.Clamp(6, card.Top + 6, card.Bottom - 6 - size);
        var button = new Rectangle(card.Right - size - 6, top, size, size);
        bool hot = _mouse is { } over && button.Contains(over);
        using (var b = new SolidBrush(hot || reading ? Theme.Accent : Theme.Control)) g.FillEllipse(b, button);
        using (var p = new Pen(Theme.Line)) g.DrawEllipse(p, button);
        float cx = button.X + size / 2f, cy = button.Y + size / 2f, half = size * 0.17f;
        using var ink = new SolidBrush(hot || reading ? Color.White : Theme.TextDim);
        if (reading) g.FillRectangle(ink, cx - half, cy - half, 2 * half, 2 * half);
        else g.FillPolygon(ink, new[] { new PointF(cx - half * 0.7f, cy - half * 1.2f), new PointF(cx + half * 1.3f, cy), new PointF(cx - half * 0.7f, cy + half * 1.2f) });
        _tips.Add((button, reading ? "Detener la lectura" : key == "desc" ? "Leer la descripción en voz alta" : "Leer la nota en voz alta"));
        _links.Add((button, () => ReadRequested?.Invoke(this, (key, text))));
    }
    private void Add(Rectangle r, Action<Graphics, Rectangle> paint) => _blocks.Add(new PaintBlock(paint) { Bounds = r });

    private int Section(int y, int w, string title)
    {
        Add(new Rectangle(Pad, y, w, 22), (g, r) =>
        {
            TextRenderer.DrawText(g, title.ToUpperInvariant(), Theme.Caption, r, Theme.TextDim, One | TextFormatFlags.VerticalCenter);
            var tw = TextRenderer.MeasureText(title.ToUpperInvariant(), Theme.Caption).Width;
            using var p = new Pen(Theme.Border);
            g.DrawLine(p, r.X + tw + 6, r.Y + r.Height / 2, r.Right, r.Y + r.Height / 2);
        });
        return y + 26;
    }

    // ── piezas ─────────────────────────────────────────────────────────────

    private void PaintHeader(Graphics g, Rectangle r, Issue issue, Issue? parent, int titleH)
    {
        _headerRect = r;
        var sc = Theme.StatusColor(issue.StatusName);
        // con color elegido, el texto pasa a blanco o negro según cuál contraste mejor
        Color? custom = HeaderColors.Parse(_cfg.HeaderColor);
        var ink = custom is { } chosen ? HeaderColors.TextOn(chosen) : Theme.TextMain;
        var dim = custom is { } bg ? Theme.Mix(ink, 205, bg) : Theme.TextDim;
        var link = custom is null ? Theme.AccentSoft : ink;
        if (custom is { } fill) Theme.FillRound(g, r, 8, fill, Theme.Mix(ink, 70, fill), 1.4f);
        else Theme.FillRound(g, r, 8, Theme.Mix(sc, 28, Theme.Panel), Theme.Mix(sc, 210, Theme.Back), 1.4f);
        int x = r.X + 14, y = r.Y + 12;
        var tc = Theme.TrackerColor(issue.TrackerName);
        float bx = x;
        if (issue.TrackerName.Length > 0) bx += Theme.DrawBadge(g, issue.TrackerName.ToUpperInvariant(), Theme.Caption, tc, bx, y).Width + 6;
        if (issue.StatusName.Length > 0) bx += Theme.DrawBadge(g, issue.StatusName, Theme.Caption, sc, bx, y).Width + 6;
        if (issue.IsContext) bx += Theme.DrawBadge(g, "NO ASIGNADO A MÍ", Theme.Caption, Theme.Gray, bx, y).Width + 6;
        else if (issue.IsFollowed)
        {
            var (label, color) = IssueTreeView.FollowBadge(issue.Follow);
            bx += Theme.DrawBadge(g, label, Theme.Caption, color, bx, y).Width + 6;
        }
        // arriba a la derecha: el lápiz de editar (chico, como el reloj de los nodos del árbol) y, a su izquierda, "Abrir en Redmine"
        bool loaded = issue.CreatedOn != default;
        int pencil = Theme.S(17);
        var edit = new Rectangle(r.Right - 14 - pencil, y + (18 - pencil) / 2, pencil, pencil);
        DrawCircle(g, edit, loaded);
        DrawPencil(g, edit, loaded ? Theme.TextMain : Theme.Gray);
        _tips.Add((edit, $"Editar el #{issue.Id}: estado, prioridad, asignado, fechas, horas y % realizado"));
        if (loaded) _links.Add((edit, () => EditRequested?.Invoke(this, issue)));

        const string open = "Abrir en Redmine ↗";
        var ow = TextRenderer.MeasureText(open, Theme.Small).Width;
        var orect = new Rectangle(edit.X - Theme.S(8) - ow, y, ow, 18);
        Theme.DrawTicketRef(g, $"#{issue.Id}", $" · {issue.ProjectName}", new Rectangle((int)bx + 4, y, Math.Max(40, orect.X - (int)bx - 14), 18), ink, dim);
        TextRenderer.DrawText(g, open, Theme.Small, orect, link, One);
        _links.Add((orect, () => OpenInBrowser?.Invoke(this, issue)));

        y += 24;
        TextRenderer.DrawText(g, issue.Subject, Theme.Title, new Rectangle(x, y, r.Width - 28, titleH), ink, Wrap);
        y += titleH + 6;
        var meta = issue.CreatedOn == default ? "Todavía no se leyeron sus datos."
            : $"Añadido por {issue.Author?.Name} el {issue.CreatedOn.ToLocalTime():dd/MM/yyyy HH:mm} · actualizado {Ago(issue.UpdatedOn)}";
        int buttonsW = PaintFollowButtons(g, r, issue);
        TextRenderer.DrawText(g, meta, Theme.Small, new Rectangle(x, y, r.Width - 28 - buttonsW, 18), dim, One);
        y += 20;
        if (issue.Parent != null)
        {
            var ptext = $"↳ Padre #{issue.Parent.Id}" + (parent != null ? $"  {parent.Subject}" : "");
            var prect = new Rectangle(x, y, Math.Min(r.Width - 28 - buttonsW, TextRenderer.MeasureText(ptext, Theme.Small).Width), 18);
            TextRenderer.DrawText(g, ptext, Theme.Small, prect, link, One);
            int pid = issue.Parent.Id;
            _links.Add((prect, () => IssueLinkClicked?.Invoke(this, pid)));
        }
    }

    /// <summary>Botones de horas, + y − abajo a la derecha del encabezado. Devuelve el ancho que ocupan.</summary>
    private int PaintFollowButtons(Graphics g, Rectangle header, Issue issue)
    {
        int size = Theme.S(24), gap = Theme.S(6);
        var minus = new Rectangle(header.Right - 14 - size, header.Bottom - 8 - size, size, size);
        var plus = new Rectangle(minus.X - gap - size, minus.Y, size, size);
        bool followed = _repo.IsFollowedLocally(issue.Id);
        int id = issue.Id;

        DrawRoundButton(g, plus, vertical: true, enabled: !followed);
        _tips.Add((plus, followed ? $"Ya seguís el #{id}" : $"Seguir el #{id} (con sus hijos)"));
        if (!followed) _links.Add((plus, () => FollowRequested?.Invoke(this, (id, true))));

        DrawRoundButton(g, minus, vertical: false, enabled: followed);
        _tips.Add((minus, followed ? $"Dejar de seguir el #{id}"
            : issue.Follow == FollowKind.Watched ? "Lo monitoreás en Redmine: se quita desde Redmine"
            : issue.Follow == FollowKind.Child ? "Lo ves por ser hijo de un ticket seguido"
            : $"No estás siguiendo el #{id}"));
        if (followed) _links.Add((minus, () => FollowRequested?.Invoke(this, (id, false))));

        // horas imputadas: separado de los de seguir
        var time = new Rectangle(plus.X - 2 * gap - size, plus.Y, size, size);
        bool loaded = issue.CreatedOn != default;
        DrawHoursButton(g, time, loaded);
        _tips.Add((time, $"Horas imputadas al #{id}" + (issue.SpentHours is > 0 ? $" ({Hours(issue.SpentHours)})" : "")));
        if (loaded) _links.Add((time, () => TimeRequested?.Invoke(this, issue)));
        return 3 * size + 3 * gap + 8;
    }

    private static void DrawPencil(Graphics g, Rectangle r, Color color)
    {
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, a = r.Width * 0.22f;
        using var body = new Pen(color, Math.Max(1.6f, r.Width * 0.1f)) { StartCap = LineCap.Flat, EndCap = LineCap.Triangle };
        g.DrawLine(body, cx - a * 0.5f, cy + a * 0.5f, cx + a, cy - a);          // el lápiz, en diagonal
        using var tip = new Pen(color, Math.Max(1f, r.Width * 0.06f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(tip, cx - a * 1.1f, cy + a * 1.1f, cx - a * 0.35f, cy + a * 1.1f); // la línea de escritura
    }

    private void DrawCircle(Graphics g, Rectangle r, bool enabled)
    {
        bool hot = enabled && r.Contains(PointToClient(MousePosition));
        var fill = hot ? Theme.Mix(Theme.Accent, 200, Theme.Panel) : Theme.Control;
        using (var b = new SolidBrush(enabled ? fill : Theme.Mix(Theme.Control, 120, Theme.Panel))) g.FillEllipse(b, r);
        using (var p = new Pen(enabled ? Theme.Line : Theme.Border, 1f)) g.DrawEllipse(p, r);
    }

    private void DrawHoursButton(Graphics g, Rectangle r, bool enabled)
    {
        DrawCircle(g, r, enabled);
        Theme.DrawHourglass(g, r, enabled ? Theme.TextMain : Theme.Gray);
    }

    private void DrawRoundButton(Graphics g, Rectangle r, bool vertical, bool enabled)
    {
        DrawCircle(g, r, enabled);
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, arm = r.Width * 0.24f;
        using var pen = new Pen(enabled ? Theme.TextMain : Theme.Gray, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, cx - arm, cy, cx + arm, cy);
        if (vertical) g.DrawLine(pen, cx, cy - arm, cx, cy + arm);
    }

    private sealed record Field(string Caption, string Value, Color Color, int? Percent = null, string? Sub = null);

    /// <summary>Un dato ya ubicado dentro de su tarjeta.</summary>
    private sealed record Row(Field Field, int Y, int ValueH, bool SubBeside);

    private const int CardPad = 10, CardPadV = 6, CardGap = 8, RowGap = 1, BarH = 8;

    /// <summary>
    /// Datos principales en tres tarjetas iguales, cada una con sus datos en filas "nombre: valor". Los valores largos
    /// bajan de renglón en vez de cortarse; en un panel angosto las tarjetas van una debajo de otra.
    /// </summary>
    private int AddSummary(int y, int w, Issue issue)
    {
        var groups = BuildSummary(issue);
        int cols = (w - 2 * CardGap) / 3 >= Theme.S(200) ? 3 : 1;
        int cw = (w - (cols - 1) * CardGap) / cols;

        var cards = new List<(List<Row> Rows, int LabelW, int Height)>();
        foreach (var fields in groups)
        {
            int labelW = fields.Max(f => TextRenderer.MeasureText(f.Caption, Theme.SmallBold, Size.Empty, TextFormatFlags.NoPadding).Width) + 12;
            int valueW = Math.Max(40, cw - 2 * CardPad - labelW);
            var rows = new List<Row>();
            int top = CardPadV;
            foreach (var f in fields)
            {
                int valueH = Math.Max(Theme.SmallBold.Height, Measure(f.Value, Theme.Small, valueW));
                bool beside = f.Sub != null && valueH <= Theme.Small.Height + 2
                    && TextRenderer.MeasureText(f.Value, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width + 8
                       + TextRenderer.MeasureText(f.Sub, Theme.Tiny, Size.Empty, TextFormatFlags.NoPadding).Width <= valueW;
                rows.Add(new Row(f, top, valueH, beside));
                top += valueH + (f.Sub != null && !beside ? Theme.Tiny.Height : 0) + (f.Percent != null ? BarH : 0) + RowGap;
            }
            cards.Add((rows, labelW, top - RowGap + CardPadV));
        }

        int tallest = cards.Max(c => c.Height);
        for (int i = 0; i < cards.Count; i++)
        {
            var (rows, labelW, height) = cards[i];
            var rect = cols == 3 ? new Rectangle(Pad + i * (cw + CardGap), y, cw, tallest) : new Rectangle(Pad, y, cw, height);
            Add(rect, (g, r) => PaintCard(g, r, rows, labelW));
            if (cols == 1) y += height + CardGap;
        }
        return y + (cols == 3 ? tallest + CardGap : 0) + 4;
    }

    private Field[][] BuildSummary(Issue i)
    {
        Field due;
        if (i.DueDate is { } closedDue && i.IsClosed) due = new("VENCE:", closedDue.ToString("dd/MM/yyyy"), Theme.Text, Sub: "ticket cerrado");
        else if (i.DueDate is { } date)
        {
            int od = i.DaysOverdue ?? 0;
            var sub = od > 0 ? $"vencido hace {od} d" : od == 0 ? "vence hoy" : $"faltan {-od} d";
            due = new("VENCE:", date.ToString("dd/MM/yyyy"), od > 0 ? Theme.Down : od >= -7 ? Theme.Amber : Theme.Text, Sub: sub);
        }
        else due = new("VENCE:", "-", Theme.TextDim);

        return new[]
        {
            new Field[]
            {
                new("ESTADO:", i.StatusName, Theme.Strong(Theme.StatusColor(i.StatusName))),
                new("PRIORIDAD:", i.Priority?.Name ?? "-", Theme.PriorityColor(i.Priority?.Name)),
                new("ASIGNADO:", i.AssignedTo?.Name ?? "sin asignar", Theme.TextMain),
                new("AUTOR:", i.Author?.Name ?? "-", Theme.Text),
            },
            new[]
            {
                new Field("INICIO:", i.StartDate?.ToString("dd/MM/yyyy") ?? "-", Theme.Text),
                due,
                new Field("HORAS EST. / D:", $"{Hours(i.EstimatedHours)} / {Hours(i.SpentHours)}", Theme.TextMain,
                    Sub: i.TotalSpentHours is > 0 && i.TotalSpentHours != i.SpentHours ? $"total c/ hijos: {Hours(i.TotalSpentHours)}" : null),
            },
            new Field[]
            {
                new("REALIZADO:", $"{i.DoneRatio} %", Theme.TextMain, i.DoneRatio),
                new("SIN CAMBIOS:", $"{i.DaysSinceUpdate} d", i.DaysSinceUpdate >= _cfg.DormantDays ? Theme.Amber : Theme.Text, Sub: $"antigüedad {i.AgeDays} d"),
            },
        };
    }

    private static string Hours(double? h) => h is null ? "-" : h.Value.ToString("0.#") + " h";

    private static void PaintCard(Graphics g, Rectangle r, List<Row> rows, int labelW)
    {
        Theme.FillRound(g, r, 6, Theme.Card, Theme.Border);
        int x = r.X + CardPad, valueX = x + labelW, valueW = Math.Max(40, r.Right - CardPad - valueX);
        foreach (var (field, offset, valueH, beside) in rows)
        {
            int y = r.Y + offset;
            TextRenderer.DrawText(g, field.Caption, Theme.SmallBold, new Rectangle(x, y, labelW, Theme.SmallBold.Height), Theme.TextMain, One);
            TextRenderer.DrawText(g, field.Value, Theme.Small, new Rectangle(valueX, y, valueW, valueH), field.Color, Wrap);
            if (field.Sub != null)
            {
                int used = beside ? TextRenderer.MeasureText(g, field.Value, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width + 8 : 0;
                var sub = new Rectangle(valueX + used, beside ? y + Theme.Small.Height - Theme.Tiny.Height : y + valueH, valueW - used, Theme.Tiny.Height);
                TextRenderer.DrawText(g, field.Sub, Theme.Tiny, sub, Theme.TextDim, One);
            }
            if (field.Percent is int p)
            {
                var bar = new RectangleF(x, y + valueH + 2, r.Width - 2 * CardPad, 4);
                using (var b = new SolidBrush(Theme.Control)) g.FillRectangle(b, bar);
                using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, bar.X, bar.Y, bar.Width * p / 100f, bar.Height);
            }
        }
    }

    /// <summary>Dibuja una entrada del histórico y devuelve el recuadro de su nota (vacío si no tiene).</summary>
    private static Rectangle PaintJournal(Graphics g, Rectangle r, Journal j, List<string> lines, WrappedText? notes, int detailsH, (int, int)? word)
    {
        bool hasNotes = notes != null;
        Theme.FillRound(g, r, 6, Theme.Panel, hasNotes ? Theme.Mix(Theme.AccentSoft, 120, Theme.Back) : Theme.Border);
        int x = r.X + 12, y = r.Y + 8;
        var who = j.User?.Name ?? "?";
        var av = new RectangleF(x, y, 18, 18);
        using (var b = new SolidBrush(Theme.Mix(Theme.GroupColor(who), 160, Theme.Back))) g.FillEllipse(b, av);
        TextRenderer.DrawText(g, Theme.Initials(who), Theme.Tiny, Rectangle.Round(av), Theme.TextMain, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, who, Theme.Bold, new Rectangle(x + 24, y, r.Width - 220, 18), Theme.TextMain, One | TextFormatFlags.VerticalCenter);
        var when = $"{j.CreatedOn.ToLocalTime():dd/MM/yyyy HH:mm} · #{j.Id}" + (j.PrivateNotes ? " · privada" : "");
        var ww = TextRenderer.MeasureText(when, Theme.Small).Width;
        TextRenderer.DrawText(g, when, Theme.Small, new Rectangle(r.Right - ww - 12, y, ww + 2, 18), Theme.TextDim, One | TextFormatFlags.VerticalCenter);
        y += 22;
        if (lines.Count > 0)
        {
            TextRenderer.DrawText(g, string.Join("\n", lines), Theme.Small, new Rectangle(x, y, r.Width - 24, detailsH), Theme.Text, Wrap);
            y += detailsH;
        }
        if (notes == null) return Rectangle.Empty;
        var nr = new Rectangle(x, y + 2, r.Width - 24, r.Bottom - y - 10);
        using (var b = new SolidBrush(Theme.Back)) g.FillRectangle(b, nr);
        using (var p = new Pen(Theme.Mix(Theme.AccentSoft, 200, Theme.Back), 2f)) g.DrawLine(p, nr.X, nr.Y, nr.X, nr.Bottom);
        notes.Draw(g, new Point(nr.X + 10, nr.Y + 6), Theme.TextMain, word);
        return nr;
    }

    private string DescribeDetail(JournalDetail d, Issue issue)
    {
        string V(string? s) => string.IsNullOrEmpty(s) ? "∅" : s;
        switch (d.Property)
        {
            case "attr":
                return d.Name switch
                {
                    "status_id" => $"Estado: {V(_repo.StatusName(d.OldValue))} → {V(_repo.StatusName(d.NewValue))}",
                    "assigned_to_id" => $"Asignado: {V(_repo.UserName(d.OldValue))} → {V(_repo.UserName(d.NewValue))}",
                    "priority_id" => $"Prioridad: {V(_repo.PriorityName(d.OldValue))} → {V(_repo.PriorityName(d.NewValue))}",
                    "tracker_id" => $"Tipo: {V(_repo.TrackerName(d.OldValue))} → {V(_repo.TrackerName(d.NewValue))}",
                    "project_id" => $"Proyecto: {V(_repo.ProjectName(d.OldValue))} → {V(_repo.ProjectName(d.NewValue))}",
                    "done_ratio" => $"% realizado: {V(d.OldValue)} → {V(d.NewValue)}",
                    "estimated_hours" => $"Tiempo estimado: {V(d.OldValue)} → {V(d.NewValue)} h",
                    "start_date" => $"Fecha de inicio: {V(d.OldValue)} → {V(d.NewValue)}",
                    "due_date" => $"Fecha fin: {V(d.OldValue)} → {V(d.NewValue)}",
                    "parent_id" => $"Padre: #{V(d.OldValue)} → #{V(d.NewValue)}",
                    "description" => "Descripción actualizada",
                    "subject" => $"Asunto: {V(d.NewValue)}",
                    "fixed_version_id" => $"Versión prevista: {V(d.OldValue)} → {V(d.NewValue)}",
                    "is_private" => $"Privado: {V(d.NewValue)}",
                    _ => $"{d.Name}: {V(d.OldValue)} → {V(d.NewValue)}",
                };
            case "cf":
                var cf = issue.CustomFields.FirstOrDefault(c => c.Id.ToString() == d.Name);
                var name = cf?.Name.Trim() ?? $"campo {d.Name}";
                string Cf(string? v) => string.IsNullOrEmpty(v) ? "∅" : _cfg.HasListMapping(name, v) ? _cfg.ListLabel(name, v) : V(_repo.UserName(v));
                return $"{name}: {Cf(d.OldValue)} → {Cf(d.NewValue)}";
            case "attachment":
                return string.IsNullOrEmpty(d.NewValue) ? $"Adjunto eliminado: {d.OldValue}" : $"Adjunto añadido: {d.NewValue}";
            case "relation":
                return $"Relación {RelationLabel(d.Name)}: {(string.IsNullOrEmpty(d.NewValue) ? "quitada #" + d.OldValue : "#" + d.NewValue)}";
            default:
                return $"{d.Property} {d.Name}: {V(d.OldValue)} → {V(d.NewValue)}";
        }
    }

    private static string RelationLabel(string type) => type switch
    {
        "relates" => "relacionada con",
        "duplicates" => "duplica a",
        "duplicated" => "duplicada por",
        "blocks" => "bloquea a",
        "blocked" => "bloqueada por",
        "precedes" => "precede a",
        "follows" => "sigue a",
        "copied_to" => "copiada en",
        "copied_from" => "copiada de",
        _ => type,
    };

    private static string Ago(DateTime utc)
    {
        var d = DateTime.Now - utc.ToLocalTime();
        if (d.TotalMinutes < 60) return $"hace {Math.Max(1, (int)d.TotalMinutes)} min";
        if (d.TotalHours < 24) return $"hace {(int)d.TotalHours} h";
        return $"hace {(int)d.TotalDays} d ({utc.ToLocalTime():dd/MM/yyyy})";
    }

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyNewLines();

    /// <summary>Limpieza liviana de markdown/textile para leerlo como texto.</summary>
    private static string CleanText(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var t = s.Replace("\r", "").Replace("**", "").Replace("<pre>", "").Replace("</pre>", "");
        t = Regex.Replace(t, @"^#{1,6}\s*", "", RegexOptions.Multiline);
        t = Regex.Replace(t, @"^h\d\.\s*", "", RegexOptions.Multiline);
        t = ManyNewLines().Replace(t, "\n\n");
        return t.Trim();
    }

    // ── dibujo e interacción ───────────────────────────────────────────────

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        _links.Clear();
        _tips.Clear();
        _headerRect = Rectangle.Empty;
        _readRects.Clear();
        if (_issue == null)
        {
            TextRenderer.DrawText(g, "Elegí un ticket en el árbol o en el tablero", Theme.UiFont, ClientRectangle, Theme.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        int top = _scroll.Visible ? _scroll.Value : 0;
        foreach (var b in _blocks)
        {
            var r = b.Bounds with { Y = b.Bounds.Y - top };
            if (r.Bottom < 0 || r.Top > ClientSize.Height) continue;
            b.Paint(g, r);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int wasOver = _mouse is { } before ? _readRects.FindIndex(r => r.Contains(before)) : -1;
        _mouse = e.Location;
        if (wasOver != _readRects.FindIndex(r => r.Contains(e.Location))) Invalidate(); // muestra u oculta el play
        Cursor = _links.Any(l => l.Rect.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
        SetHotTip(_tips.FindIndex(t => t.Rect.Contains(e.Location)));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _mouse = null;
        Invalidate();
        SetHotTip(-1);
    }

    private void SetHotTip(int index)
    {
        if (index == _hotTip) return;
        _hotTip = index;
        _tip.SetToolTip(this, index >= 0 && index < _tips.Count ? _tips[index].Text : null);
        Invalidate();
    }


    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        foreach (var l in _links.ToList())
            if (l.Rect.Contains(e.Location)) { l.Click(); return; }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        // la rueda sobre la tarjeta fijada desplaza el contenido de abajo
        if (Part == DetailPart.HeaderOnly) WheelPassed?.Invoke(this, e.Delta);
        else ScrollByWheel(e.Delta);
    }

    public void ScrollByWheel(int delta)
    {
        if (!_scroll.Visible) return;
        int v = _scroll.Value - Math.Sign(delta) * 70;
        _scroll.Value = Math.Max(0, Math.Min(_scroll.Maximum - _scroll.LargeChange + 1, v));
    }
}
