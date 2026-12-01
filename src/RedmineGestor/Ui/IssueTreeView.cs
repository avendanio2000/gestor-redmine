using System.Drawing.Drawing2D;
using RedmineGestor.Models;

namespace RedmineGestor.Ui;

public enum GroupMode { Proyecto, Estado, Tipo, Asignado, Origen, Ninguno }

/// <summary>
/// Árbol lateral dibujado a mano: grupos plegables con color de acento,
/// tarjetas redondeadas con borde del color del estado y conectores en ángulo recto entre padres e hijos.
/// </summary>
public sealed class IssueTreeView : Control
{
    private sealed class Node
    {
        public bool IsGroup;
        public string Key = "";
        public string Title = "";
        public Color Accent;
        public Issue? Issue;
        public readonly List<Node> Children = new();
        public int Count;     // tickets míos debajo
        public int Overdue;   // vencidos debajo
    }

    private sealed class Row
    {
        public Node Node = null!;
        public Row? Parent;
        public int Level, Y, H;
    }

    private const int Left0 = 6, Indent = 16, GroupH = 32, CardH = 50, ContextH = 42, Gap = 4;

    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right, Visible = false, SmallChange = 24 };
    private readonly List<Node> _roots = new();
    private readonly List<Row> _rows = new();
    private readonly HashSet<string> _closed = new();
    private int _hover = -1;
    private int? _selectedId;
    private int _contentH;

    public int DormantDays { get; set; } = 30;

    /// <summary>En los alcances amplios (agrupadores, proyecto): destacar mis tickets y mostrar el asignado de los demás.</summary>
    public bool HighlightMine { get; set; }

    private Color? _leafColor;

    /// <summary>Fondo de las tarjetas finales (sin hijos), el mismo elegido para el encabezado; null = el habitual.</summary>
    public Color? LeafColor
    {
        get => _leafColor;
        set { _leafColor = value; Invalidate(); }
    }

    public event EventHandler<Issue>? IssueSelected;
    public event EventHandler<Issue>? IssueActivated;

    /// <summary>El usuario eligió un ticket con el mouse o el teclado (no se dispara al seleccionar por código).</summary>
    public event EventHandler<Issue>? IssuePicked;

    /// <summary>Texto que se muestra cuando no hay tickets.</summary>
    public string EmptyMessage { get; set; } = "Sin tickets para mostrar";

    /// <summary>Cuántos tickets (sin contar padres de contexto) quedaron después del filtro.</summary>
    public int MatchCount { get; private set; }

    public IssueTreeView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.TreeBack;
        Font = Theme.Small;
        Controls.Add(_scroll);
        _scroll.Scroll += (_, _) => Invalidate();
        _scroll.ValueChanged += (_, _) => Invalidate();
    }

    public Issue? SelectedIssue => _selectedId is int id ? FindNode(_roots, id)?.Issue : null;

    /// <summary>Claves de los grupos y nodos plegados (para reabrir el árbol como estaba).</summary>
    public List<string> Collapsed
    {
        get => _closed.ToList();
        set
        {
            _closed.Clear();
            foreach (var key in value) _closed.Add(key);
            Relayout();
        }
    }

    /// <summary>Desplazamiento vertical del árbol.</summary>
    public int ScrollPosition
    {
        get => Top0;
        set { if (_scroll.Visible) _scroll.Value = Math.Clamp(value, 0, Math.Max(0, _scroll.Maximum - _scroll.LargeChange + 1)); }
    }

    // ── datos ──────────────────────────────────────────────────────────────

    public void SetData(IEnumerable<Issue> mine, IEnumerable<Issue> context, GroupMode mode, string? filter)
    {
        _roots.Clear();
        var mineList = mine.ToList();
        var f = (filter ?? "").Trim();
        var number = f.TrimStart('#');
        bool Matches(Issue i) => f.Length == 0 || (number.Length > 0 && i.Id.ToString().Contains(number)) || i.Subject.Contains(f, StringComparison.CurrentCultureIgnoreCase)
                                 || i.StatusName.Contains(f, StringComparison.CurrentCultureIgnoreCase) || i.ProjectName.Contains(f, StringComparison.CurrentCultureIgnoreCase);

        List<Node> tops;
        if (mode is GroupMode.Proyecto or GroupMode.Ninguno)
        {
            // jerarquía completa: mis tickets + los padres de contexto
            var map = new Dictionary<int, Node>();
            foreach (var i in mineList.Concat(context)) map.TryAdd(i.Id, new Node { Issue = i, Key = "i" + i.Id });
            var roots = new List<Node>();
            foreach (var n in map.Values)
            {
                var p = n.Issue!.Parent?.Id;
                if (p is int pid && map.TryGetValue(pid, out var parent) && parent != n) parent.Children.Add(n);
                else roots.Add(n);
            }
            tops = roots.Select(r => Prune(r, Matches)).Where(r => r != null).Cast<Node>().ToList();
        }
        else
        {
            tops = mineList.Where(Matches).Select(i => new Node { Issue = i, Key = "i" + i.Id }).ToList();
        }

        foreach (var t in tops) Sort(t);
        tops = tops.OrderBy(SortKey).ToList();

        if (mode == GroupMode.Ninguno)
        {
            _roots.AddRange(tops);
        }
        else
        {
            Func<Node, string> keyOf = mode switch
            {
                GroupMode.Estado => n => n.Issue!.StatusName,
                GroupMode.Tipo => n => n.Issue!.TrackerName,
                GroupMode.Origen => n => n.Issue!.IsMine ? "Asignados a mí" : n.Issue!.IsFollowed ? "Seguidos" : "Otros",
                GroupMode.Asignado => n => n.Issue!.AssignedTo?.Name ?? "(sin asignar)",
                _ => n => n.Issue!.ProjectName,
            };
            foreach (var grp in tops.GroupBy(keyOf))
            {
                var g = new Node
                {
                    IsGroup = true, Key = "g:" + mode + ":" + grp.Key, Title = grp.Key.ToUpperInvariant(),
                    Accent = mode == GroupMode.Estado ? Theme.StatusColor(grp.Key) : mode == GroupMode.Tipo ? Theme.TrackerColor(grp.Key) : Theme.GroupColor(grp.Key),
                };
                g.Children.AddRange(grp);
                _roots.Add(g);
            }
            foreach (var g in _roots) Count(g);
            _roots.Sort((a, b) => b.Count.CompareTo(a.Count));
        }
        foreach (var r in _roots) Count(r);
        MatchCount = _roots.Sum(r => r.Count + (r.Issue is { IsContext: false } ? 1 : 0));
        Relayout();
    }

    private static string SortKey(Node n) => n.Issue == null ? n.Title : $"{(n.Issue.IsContext ? 0 : 1)}{n.Issue.Id:D9}";

    private static void Sort(Node n)
    {
        n.Children.Sort((a, b) => string.CompareOrdinal(SortKey(a), SortKey(b)));
        foreach (var c in n.Children) Sort(c);
    }

    /// <summary>Quita los nodos de contexto sin tickets míos debajo y los que no pasan el filtro.</summary>
    private static Node? Prune(Node n, Func<Issue, bool> matches)
    {
        var kids = n.Children.Select(c => Prune(c, matches)).Where(c => c != null).Cast<Node>().ToList();
        n.Children.Clear();
        n.Children.AddRange(kids);
        bool selfOk = !n.Issue!.IsContext && matches(n.Issue);
        return selfOk || kids.Count > 0 ? n : null;
    }

    private void Count(Node n)
    {
        n.Count = 0; n.Overdue = 0;
        foreach (var c in n.Children)
        {
            Count(c);
            n.Count += c.Count + (c.Issue is { IsContext: false } ? 1 : 0);
            n.Overdue += c.Overdue + (c.Issue is { IsContext: false, DaysOverdue: > 0 } ? 1 : 0);
        }
    }

    private static Node? FindNode(IEnumerable<Node> nodes, int id)
    {
        foreach (var n in nodes)
        {
            if (n.Issue?.Id == id) return n;
            var f = FindNode(n.Children, id);
            if (f != null) return f;
        }
        return null;
    }

    private static bool PathTo(Node n, int id, List<Node> path)
    {
        path.Add(n);
        if (n.Issue?.Id == id) return true;
        foreach (var c in n.Children) if (PathTo(c, id, path)) return true;
        path.RemoveAt(path.Count - 1);
        return false;
    }

    public void ExpandAll(bool open)
    {
        _closed.Clear();
        if (!open)
            foreach (var r in _roots) _closed.Add(r.Key);
        Relayout();
    }

    /// <summary>Selecciona un ticket, abre sus ancestros y lo trae a la vista.</summary>
    public bool SelectIssue(int id, bool raise = true)
    {
        foreach (var r in _roots)
        {
            var path = new List<Node>();
            if (!PathTo(r, id, path)) continue;
            foreach (var p in path.Take(path.Count - 1)) _closed.Remove(p.Key);
            Relayout();
            _selectedId = id;
            EnsureVisible();
            Invalidate();
            if (raise && path[^1].Issue is { } issue) IssueSelected?.Invoke(this, issue);
            return true;
        }
        return false;
    }

    // ── layout ─────────────────────────────────────────────────────────────

    private void Relayout()
    {
        _rows.Clear();
        int y = 6;
        void Walk(Node n, Row? parent, int level)
        {
            int h = n.IsGroup ? GroupH : n.Issue!.IsContext ? ContextH : CardH;
            var row = new Row { Node = n, Parent = parent, Level = level, Y = y, H = h };
            _rows.Add(row);
            y += h + Gap;
            if (_closed.Contains(n.Key)) return;
            foreach (var c in n.Children) Walk(c, row, level + 1);
        }
        foreach (var r in _roots) Walk(r, null, 0);
        _contentH = y + 6;
        UpdateScroll();
        Invalidate();
    }

    private void UpdateScroll()
    {
        bool need = _contentH > ClientSize.Height;
        _scroll.Visible = need;
        if (need)
        {
            _scroll.Maximum = _contentH;
            _scroll.LargeChange = Math.Max(1, ClientSize.Height);
            if (_scroll.Value > _contentH - ClientSize.Height) _scroll.Value = Math.Max(0, _contentH - ClientSize.Height);
        }
        else if (_scroll.Value != 0) _scroll.Value = 0;
    }

    private int Top0 => _scroll.Visible ? _scroll.Value : 0;
    private int Usable => ClientSize.Width - (_scroll.Visible ? _scroll.Width : 0);
    private static int XOf(int level) => Left0 + level * Indent;

    private Rectangle RectOf(Row r) => new(XOf(r.Level), r.Y - Top0, Math.Max(60, Usable - XOf(r.Level) - 6), r.H);

    private void EnsureVisible()
    {
        var row = _rows.FirstOrDefault(r => r.Node.Issue?.Id == _selectedId);
        if (row == null || !_scroll.Visible) return;
        int top = _scroll.Value;
        if (row.Y < top) _scroll.Value = Math.Max(0, row.Y - 8);
        else if (row.Y + row.H > top + ClientSize.Height) _scroll.Value = Math.Min(_scroll.Maximum - _scroll.LargeChange + 1, row.Y + row.H - ClientSize.Height + 8);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateScroll();
    }

    // ── dibujo ─────────────────────────────────────────────────────────────

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.TreeBack);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int top = Top0;

        if (_rows.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyMessage, Theme.UiFont, new Rectangle(16, 20, Usable - 32, ClientSize.Height - 20), Theme.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }

        using (var lp = new Pen(Theme.Line, 1f))
        {
            // conectores: de cada nodo abierto una vertical hasta la mitad de su último hijo
            foreach (var r in _rows)
            {
                var p = r.Parent;
                if (p == null || p.Node.IsGroup) continue;
                float vx = XOf(p.Level) + 9, y0 = p.Y + p.H - top, ym = r.Y + r.H / 2f - top;
                if (ym < -60 || y0 > ClientSize.Height + 60) continue;
                g.DrawLine(lp, vx, Math.Max(-2f, y0), vx, ym);
                g.DrawLine(lp, vx, ym, XOf(r.Level), ym);
            }
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            var rc = RectOf(r);
            if (rc.Bottom < 0 || rc.Top > ClientSize.Height) continue;
            if (r.Node.IsGroup) DrawGroup(g, r.Node, rc, i == _hover);
            else DrawCard(g, r.Node, rc, i == _hover);
        }
    }

    private void DrawGroup(Graphics g, Node n, Rectangle rc, bool hover)
    {
        var rf = new RectangleF(rc.X, rc.Y + 1, rc.Width, rc.Height - 2);
        Theme.FillRound(g, rf, 7, Theme.Mix(n.Accent, hover ? 95 : 70, Theme.Back), Theme.Mix(n.Accent, 200, Theme.Back));
        bool open = !_closed.Contains(n.Key);
        Theme.DrawChevron(g, rc.X + 11, rc.Y + rc.Height / 2f, open, Theme.TextMain);
        int right = rc.Right - 8;
        if (n.Overdue > 0)
        {
            var s = $"▼ {n.Overdue}";
            var w = TextRenderer.MeasureText(s, Theme.Small).Width;
            TextRenderer.DrawText(g, s, Theme.Small, new Rectangle(right - w, rc.Y, w, rc.Height), Theme.Down, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            right -= w + 4;
        }
        var cnt = n.Count.ToString();
        var cw = TextRenderer.MeasureText(cnt, Theme.Small).Width;
        TextRenderer.DrawText(g, cnt, Theme.Small, new Rectangle(right - cw, rc.Y, cw, rc.Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        right -= cw + 6;
        TextRenderer.DrawText(g, n.Title, Theme.Bold, new Rectangle(rc.X + 24, rc.Y, right - rc.X - 24, rc.Height), Theme.TextMain,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private void DrawCard(Graphics g, Node n, Rectangle rc, bool hover)
    {
        var issue = n.Issue!;
        bool sel = issue.Id == _selectedId;
        var sc = Theme.StatusColor(issue.StatusName);
        var rf = new RectangleF(rc.X + 0.5f, rc.Y + 0.5f, rc.Width - 1, rc.Height - 1);
        // tarjeta final con color propio: el texto pasa a blanco o negro y el borde conserva el color del estado
        Color? paint = !issue.IsContext && n.Children.Count == 0 ? LeafColor : null;
        var ink = paint is { } painted ? HeaderColors.TextOn(painted) : Color.Empty;

        if (issue.IsContext)
        {
            using (var path = Theme.RoundRect(rf, 6))
            {
                using (var b = new SolidBrush(hover ? Theme.Panel : Theme.TreeBack)) g.FillPath(b, path);
                using var p = new Pen(sel ? Theme.Highlight : Theme.Line, sel ? 1.4f : 1f) { DashStyle = DashStyle.Dash };
                g.DrawPath(p, path);
            }
        }
        else
        {
            var fill = paint is { } own ? (sel ? Theme.Mix(ink, 45, own) : hover ? Theme.Mix(ink, 22, own) : own)
                : sel ? Theme.Mix(sc, 60, Theme.Back) : hover ? Theme.Control : Theme.Card;
            Theme.FillRound(g, rf, 6, fill,
                sel ? Theme.Highlight : HighlightMine && issue.IsMine ? Theme.Strong(Theme.AccentSoft) : Theme.Mix(sc, hover ? 230 : 190, Theme.Back),
                sel ? (paint != null ? 2.6f : 1.6f) : HighlightMine && issue.IsMine ? 2f : 1.2f);
        }

        int x = rc.X + 6;
        if (n.Children.Count > 0)
        {
            Theme.DrawChevron(g, x + 5, rc.Y + rc.Height / 2f, !_closed.Contains(n.Key), Theme.Text);
            x += 14;
        }

        // avatar con las iniciales del tipo (Tarea, Bug, Hito) como el logo de Onda
        var tc = Theme.TrackerColor(issue.TrackerName);
        int av = issue.IsContext ? 22 : 28;
        var avr = new RectangleF(x, rc.Y + (rc.Height - av) / 2f, av, av);
        Theme.FillRound(g, avr, 6, Theme.Mix(tc, issue.IsContext ? 60 : 110, Theme.Back), Theme.Mix(tc, 200, Theme.Back));
        TextRenderer.DrawText(g, TrackerAbbrev(issue.TrackerName), Theme.Caption, Rectangle.Round(avr), Theme.TextMain,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        x += av + 7;

        var dim = paint is { } under ? Theme.Mix(ink, 225, under) : issue.IsContext ? Theme.TextDim : Theme.Text;
        var strong = paint != null ? ink : Theme.TextMain;
        int right = rc.Right - 7;
        const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        if (issue.IsContext)
        {
            var line = $"#{issue.Id}  {issue.Subject}";
            TextRenderer.DrawText(g, line, Theme.Small, new Rectangle(x, rc.Y + 5, right - x, 17), Theme.TextDim, one);
            TextRenderer.DrawText(g, $"{issue.TrackerName} · {issue.StatusName} · {issue.AssignedTo?.Name ?? "sin asignar"}", Theme.Tiny,
                new Rectangle(x, rc.Y + 22, right - x, 16), Theme.Mix(Theme.TextDim, 200, Theme.Back), one);
            return;
        }

        // línea 1: número + estado
        var status = issue.StatusName;
        var sw = TextRenderer.MeasureText(g, status, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width;
        TextRenderer.DrawText(g, status, Theme.Small, new Rectangle(right - sw, rc.Y + 6, sw + 2, 16), paint != null ? ink : Theme.Strong(sc), one);
        TextRenderer.DrawText(g, "#" + issue.Id, Theme.Bold, new Rectangle(x, rc.Y + 5, right - sw - x - 4, 17), strong, one);
        // insignia de origen: MÍO en los alcances amplios; SEGUIDO / MONITOREO si no es mío pero lo sigo
        (string Label, Color Color)? badge = HighlightMine && issue.IsMine ? ("MÍO", Theme.AccentSoft)
            : issue.IsFollowed && !issue.IsMine ? FollowBadge(issue.Follow) : null;
        int leftEnd = x + TextRenderer.MeasureText(g, "#" + issue.Id, Theme.Bold, Size.Empty, TextFormatFlags.NoPadding).Width;
        if (badge is { } bdg && leftEnd + 6 + 40 < right - sw)
            leftEnd += 6 + (int)Theme.DrawBadge(g, bdg.Label, Theme.Tiny, bdg.Color, leftEnd + 6, rc.Y + 6).Width;
        // en los alcances amplios, el asignado de los tickets que no son míos, entre el número y el estado
        if (HighlightMine && !issue.IsMine)
        {
            var who = issue.AssignedTo?.Name ?? "sin asignar";
            int room = right - sw - 8 - (leftEnd + 8);
            if (room > 40)
            {
                var ww = Math.Min(room, TextRenderer.MeasureText(g, who, Theme.Tiny, Size.Empty, TextFormatFlags.NoPadding).Width + 2);
                TextRenderer.DrawText(g, who, Theme.Tiny, new Rectangle(right - sw - ww - 8, rc.Y + 8, ww, 14), paint != null ? dim : Theme.TextDim, one);
            }
        }

        // línea 2: asunto + chips de vencimiento / dormido
        int chipsRight = right;
        if (issue.DaysOverdue is > 0 and var od)
            chipsRight -= (int)Theme.DrawBadge(g, $"-{od} d", Theme.Tiny, Theme.Down, chipsRight, rc.Y + 27, alignRight: true).Width + 3;
        else if (issue.DaysOverdue is <= 0 and >= -7 and var left)
            chipsRight -= (int)Theme.DrawBadge(g, left == 0 ? "hoy" : $"{-left} d", Theme.Tiny, Theme.Amber, chipsRight, rc.Y + 27, alignRight: true).Width + 3;
        else if (issue.DaysSinceUpdate >= DormantDays && !issue.IsClosed)
            chipsRight -= (int)Theme.DrawBadge(g, $"zz {issue.DaysSinceUpdate} d", Theme.Tiny, Theme.Gray, chipsRight, rc.Y + 27, alignRight: true).Width + 3;
        TextRenderer.DrawText(g, issue.Subject, Theme.Small, new Rectangle(x, rc.Y + 27, chipsRight - x - 2, 16), dim, one);

        // barra de % realizado al pie
        if (issue.DoneRatio > 0)
        {
            float w = (rc.Width - 16) * issue.DoneRatio / 100f;
            using var b = new SolidBrush(paint is { } card ? Theme.Mix(ink, 130, card) : Theme.Mix(Theme.Up, 200, Theme.Back));
            g.FillRectangle(b, rc.X + 8, rc.Bottom - 4, w, 2);
        }
    }

    private static string TrackerAbbrev(string tracker)
    {
        var t = tracker.ToLowerInvariant();
        if (t.Contains("bug")) return "BG";
        if (t.Contains("hito")) return "HI";
        if (t.Contains("tarea")) return "TA";
        if (t.Contains("requer")) return "RQ";
        return Theme.Initials(tracker);
    }

    // ── interacción ────────────────────────────────────────────────────────

    private int HitRow(Point p)
    {
        for (int i = 0; i < _rows.Count; i++)
            if (RectOf(_rows[i]).Contains(p)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = HitRow(e.Location);
        if (h != _hover) { _hover = h; Invalidate(); }
        Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != -1) { _hover = -1; Invalidate(); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        int i = HitRow(e.Location);
        if (i < 0) return;
        var r = _rows[i];
        var rc = RectOf(r);
        bool onChevron = r.Node.Children.Count > 0 && e.X < rc.X + 20;
        if (r.Node.IsGroup || (onChevron && e.Button == MouseButtons.Left))
        {
            if (e.Button == MouseButtons.Left) Toggle(r.Node);
            return;
        }
        Select(r.Node);
        if (e.Button == MouseButtons.Right && r.Node.Issue is { } issue) ShowMenu(issue, e.Location);
    }

    /// <summary>Devuelve si un ticket está en mi lista local de seguidos (lo provee la ventana principal).</summary>
    public Func<int, bool>? IsFollowedLocally { get; set; }

    /// <summary>Pedido de seguir (true) o dejar de seguir (false) un ticket.</summary>
    public event EventHandler<(int Id, bool Follow)>? FollowRequested;

    public static (string Label, Color Color) FollowBadge(FollowKind kind) => kind switch
    {
        FollowKind.Watched => ("MONITOREO", Theme.Teal),
        FollowKind.Child => ("HIJO SEGUIDO", Theme.Gold),
        _ => ("SEGUIDO", Theme.Gold),
    };

    private void ShowMenu(Issue issue, Point at)
    {
        var menu = new ContextMenuStrip { Renderer = Theme.Renderer, ForeColor = Theme.Text, ShowImageMargin = false };
        bool local = IsFollowedLocally?.Invoke(issue.Id) ?? false;
        if (local)
            menu.Items.Add($"Dejar de seguir #{issue.Id}", null, (_, _) => FollowRequested?.Invoke(this, (issue.Id, false)));
        else
            menu.Items.Add($"Seguir #{issue.Id} (con sus hijos)", null, (_, _) => FollowRequested?.Invoke(this, (issue.Id, true)));
        if (issue.Follow == FollowKind.Watched)
            menu.Items.Add(new ToolStripLabel("Monitoreado en Redmine: se quita desde Redmine") { ForeColor = Theme.TextDim });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Abrir en Redmine", null, (_, _) => IssueActivated?.Invoke(this, issue));
        menu.Items.Add("Copiar número y título", null, (_, _) => Clipboard.SetText($"#{issue.Id} {issue.Subject}"));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(this, at);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        int i = HitRow(e.Location);
        if (i < 0 || _rows[i].Node.IsGroup) return;
        if (_rows[i].Node.Issue is { } issue) IssueActivated?.Invoke(this, issue);
    }

    private void Toggle(Node n)
    {
        if (!_closed.Remove(n.Key)) _closed.Add(n.Key);
        Relayout();
    }

    private void Select(Node n)
    {
        if (n.Issue == null) return;
        _selectedId = n.Issue.Id;
        EnsureVisible();
        Invalidate();
        IssueSelected?.Invoke(this, n.Issue);
        IssuePicked?.Invoke(this, n.Issue);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!_scroll.Visible) return;
        int v = _scroll.Value - Math.Sign(e.Delta) * 60;
        _scroll.Value = Math.Max(0, Math.Min(_scroll.Maximum - _scroll.LargeChange + 1, v));
    }

    protected override bool IsInputKey(Keys keyData)
        => keyData is Keys.Up or Keys.Down or Keys.Left or Keys.Right || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var issueRows = _rows.Where(r => !r.Node.IsGroup).ToList();
        int idx = issueRows.FindIndex(r => r.Node.Issue?.Id == _selectedId);
        switch (e.KeyCode)
        {
            case Keys.Down when idx < issueRows.Count - 1: Select(issueRows[idx + 1].Node); break;
            case Keys.Up when idx > 0: Select(issueRows[idx - 1].Node); break;
            case Keys.Left when idx >= 0 && issueRows[idx].Node.Children.Count > 0: _closed.Add(issueRows[idx].Node.Key); Relayout(); break;
            case Keys.Right when idx >= 0: _closed.Remove(issueRows[idx].Node.Key); Relayout(); break;
            case Keys.Enter when idx >= 0 && issueRows[idx].Node.Issue is { } it: IssueActivated?.Invoke(this, it); break;
        }
    }
}
