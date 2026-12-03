using System.Text;
using RedmineGestor.Models;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Pestaña "Fuentes": archivos que cambió el ticket según GitLab, agrupados por commit y merge request, con las
/// diferencias en color. Consulta recién cuando la pestaña está visible.
/// </summary>
public sealed class SourcesPane : UserControl
{
    private sealed record Row(string? Section = null, SourceGroup? Group = null, SourceFile? File = null, string? Note = null);

    private readonly SourceFinder _finder;
    private readonly AppConfig _cfg;
    private readonly SectionHeader _header = new("Fuentes");
    private readonly Label _summary = new()
    {
        Dock = DockStyle.Top, AutoSize = true, ForeColor = Theme.TextDim, Font = Theme.Small, Padding = new Padding(10, 6, 10, 6),
    };
    private readonly SplitContainer _split = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 5 };
    private readonly ListBox _list = new()
    {
        Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawVariable, BorderStyle = BorderStyle.None, IntegralHeight = false,
        BackColor = Theme.Back, ForeColor = Theme.Text,
    };
    private readonly RichTextBox _diff = DiffBox();
    private readonly Button _reload = DarkControls.Button("↻");
    private readonly Button _copy = DarkControls.Button("Copiar lista");
    private readonly Button _expand = DarkControls.Button("Ampliar");

    private Issue? _issue;
    private SourceResult? _result;
    private CancellationTokenSource? _cts;
    private int _shownIssue;
    private bool _splitPlaced;

    public event EventHandler<string>? Status;

    public SourcesPane(SourceFinder finder, AppConfig cfg)
    {
        _finder = finder;
        _cfg = cfg;
        _split.OnUserMove(() =>
        {
            _splitPlaced = true;
            _cfg.SourcesListRatio = _split.SplitterDistance / (double)_split.Height;
            _cfg.Save();
        });
        BackColor = Theme.Back;
        _header.Buttons.Controls.AddRange(new Control[] { _reload, _copy, _expand });
        _split.BackColor = Theme.Border;
        _split.Panel1.BackColor = _split.Panel2.BackColor = Theme.Back;
        _split.Panel1.Controls.Add(_list);
        _split.Panel2.Controls.Add(_diff);
        Controls.Add(_split);
        Controls.Add(_summary);
        Controls.Add(_header);
        _summary.MaximumSize = new Size(Width, 0);
        Resize += (_, _) => _summary.MaximumSize = new Size(Math.Max(100, Width), 0);

        _list.MeasureItem += MeasureRow;
        _list.DrawItem += DrawRow;
        _list.SelectedIndexChanged += (_, _) => ShowSelected();
        _list.DoubleClick += (_, _) => OpenSelected();
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.Handled = true; OpenSelected(); } };
        _list.Resize += (_, _) => _list.Invalidate();
        _reload.Click += async (_, _) =>
        {
            if (_issue == null) return;
            _finder.Forget(_issue.Id);
            _shownIssue = 0;
            await LoadAsync();
        };
        _copy.Click += (_, _) => CopyList();
        _expand.Click += (_, _) => Expand();
        VisibleChanged += async (_, _) => { if (Visible) await LoadAsync(); };
        Clear("Elegí un ticket.");
    }

    public async void SetIssue(Issue? issue)
    {
        if (issue?.Id == _issue?.Id && issue?.Journals == _issue?.Journals) return;
        _cts?.Cancel();
        _issue = issue;
        _shownIssue = 0;
        Clear(issue == null ? "Elegí un ticket." : "");
        if (issue != null) await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (!Visible || _issue is not { } issue || _shownIssue == issue.Id) return;
        if (!_finder.IsConfigured)
        {
            Clear("Falta el token de GitLab: sin él no se pueden buscar los archivos fuentes.");
            return;
        }
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        _shownIssue = issue.Id;
        Clear("Buscando en GitLab…");
        var progress = new Progress<string>(text => { if (_cts == cts && _result == null) _summary.Text = text; });
        try
        {
            var result = await _finder.FindAsync(issue, progress, cts.Token);
            if (cts.IsCancellationRequested) return;
            Show(result, issue);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            _shownIssue = 0;
            Clear("No se pudo consultar GitLab: " + ex.Message);
        }
    }

    private void Clear(string message)
    {
        _result = null;
        _list.Items.Clear();
        _diff.Clear();
        _summary.Text = message;
        _copy.Enabled = _expand.Enabled = false;
        _reload.Enabled = _issue != null;
        _header.SetTitle("Fuentes");
    }

    /// <summary>Los archivos que cuentan como "del ticket": los de sus commits, merge requests y ramas (no los dudosos).</summary>
    private static List<SourceFile> TicketFiles(SourceResult result)
        => result.Groups.Where(g => g.Match != SourceMatch.Doubtful).SelectMany(g => g.Files)
            .DistinctBy(f => (f.Repository, f.Path))
            .OrderBy(f => f.Repository).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();

    private void Show(SourceResult result, Issue issue)
    {
        _result = result;
        var files = TicketFiles(result);
        var who = result.Numbers.Count > 1 ? $"#{issue.Id} y sus subtareas" : $"#{issue.Id}";
        var count = files.Count == 1 ? "1 archivo" : $"{files.Count} archivos";
        _summary.Text = result.Groups.Any(g => g.Match == SourceMatch.Commit) ? $"{count} en los commits y merge requests de {who}."
            : result.Groups.Any(g => g.Match == SourceMatch.MergeRequest) ? $"{count} en merge requests o ramas de {who}. Ningún commit nombra el número."
            : result.Groups.Count > 0 ? $"No hay cambios seguros de {who}; abajo está lo dudoso, para que lo revises."
            : $"No encontré cambios en GitLab para {who}. Se encuentran por el bloque «Desarrollo» o un enlace en las notas, por un merge request que nombre el número o por una rama que lo nombre en tus envíos o en tus proyectos.";
        // con consultas frenadas no se puede afirmar que no haya cambios
        if (result.Incomplete)
            _summary.Text = "Búsqueda incompleta: GitLab frenó algunas consultas. Esperá un minuto y apretá ↻."
                + (result.Groups.Count > 0 ? " Mientras tanto, lo encontrado: " + _summary.Text : "");
        _header.SetTitle(files.Count > 0 ? $"Fuentes ({files.Count})" : "Fuentes");

        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var section in result.Groups.GroupBy(g => g.Match))
        {
            _list.Items.Add(new Row(Section: section.Key switch
            {
                SourceMatch.Commit => "Commits que nombran el ticket",
                SourceMatch.MergeRequest => "Merge requests y ramas",
                _ => "Pueden ser de otros tickets (no se cuentan)",
            }));
            foreach (var group in section)
            {
                _list.Items.Add(new Row(Group: group));
                foreach (var file in group.Files) _list.Items.Add(new Row(File: file));
            }
        }
        if (result.Warnings.Count > 0)
        {
            _list.Items.Add(new Row(Section: "Avisos"));
            foreach (var warning in result.Warnings) _list.Items.Add(new Row(Note: warning));
        }
        _list.EndUpdate();
        _copy.Enabled = files.Count > 0;

        if (!_splitPlaced && _split.Height > 200)
        {
            var ratio = _cfg.SourcesListRatio is > 0 and < 1 ? _cfg.SourcesListRatio : 0.5;
            _split.Place((int)(_split.Height * ratio));
            _splitPlaced = true;
        }
        var first = _list.Items.Cast<Row>().ToList().FindIndex(r => r.File != null);
        if (first >= 0) _list.SelectedIndex = first;
        _list.TopIndex = 0;
        Status?.Invoke(this, $"Fuentes de #{issue.Id}: {count}{(result.Incomplete ? " (búsqueda incompleta)" : "")}");
    }

    // ── lista ──────────────────────────────────────────────────────────────

    private void MeasureRow(object? sender, MeasureItemEventArgs e)
    {
        if (e.Index < 0) return;
        var row = (Row)_list.Items[e.Index];
        int small = Theme.Small.Height, bold = Theme.Bold.Height;
        e.ItemHeight = row.Section != null ? bold + 12
            : row.Group != null ? bold + small + 12
            : row.File != null ? bold + small + 8
            : Math.Min(250, TextRenderer.MeasureText(row.Note, Theme.Small, new Size(Math.Max(120, _list.ClientSize.Width - 20), 0), TextFormatFlags.WordBreak).Height + 8);
    }

    private void DrawRow(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var g = e.Graphics;
        var row = (Row)_list.Items[e.Index];
        var r = e.Bounds;
        bool selected = (e.State & DrawItemState.Selected) != 0 && (row.File != null || row.Group != null);
        const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        using (var back = new SolidBrush(selected ? Theme.Selected : row.Group != null ? Theme.Card : Theme.Back)) g.FillRectangle(back, r);
        if (row.Section != null)
        {
            TextRenderer.DrawText(g, row.Section.ToUpperInvariant(), Theme.Caption, new Rectangle(r.X + 8, r.Y + 2, r.Width - 12, r.Height - 4), Theme.TextDim,
                one | TextFormatFlags.VerticalCenter);
        }
        else if (row.Group is { } group)
        {
            var accent = group.Match == SourceMatch.Commit ? Theme.Up : group.Match == SourceMatch.MergeRequest ? Theme.AccentSoft : Theme.Gray;
            using (var b = new SolidBrush(accent)) g.FillRectangle(b, r.X, r.Y + 2, 3, r.Height - 4);
            TextRenderer.DrawText(g, group.Title, Theme.Bold, new Rectangle(r.X + 10, r.Y + 4, r.Width - 14, Theme.Bold.Height + 2), Theme.TextMain, one);
            TextRenderer.DrawText(g, group.Subtitle, Theme.Small, new Rectangle(r.X + 10, r.Y + Theme.Bold.Height + 7, r.Width - 14, Theme.Small.Height + 2), Theme.TextDim, one);
        }
        else if (row.File is { } file)
        {
            var (letter, color) = file.Kind switch
            {
                ChangeKind.Added => ("N", Theme.Up),
                ChangeKind.Deleted => ("B", Theme.Down),
                ChangeKind.Renamed => ("R", Theme.Violet),
                _ => ("M", Theme.Amber),
            };
            int size = Theme.Bold.Height + 2;
            var badge = new Rectangle(r.X + 10, r.Y + 4, size, size);
            Theme.FillRound(g, badge, 4, Theme.Mix(color, 60, Theme.Back), Theme.Mix(color, 180, Theme.Back));
            TextRenderer.DrawText(g, letter, Theme.Caption, badge, Theme.Strong(color),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int x = badge.Right + 8;
            var plus = "+" + file.Added;
            var minus = "−" + file.Removed;
            int mw = TextRenderer.MeasureText(g, minus, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width;
            int pw = TextRenderer.MeasureText(g, plus, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(g, minus, Theme.Small, new Point(r.Right - mw - 8, r.Y + 5), Theme.Down, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, plus, Theme.Small, new Point(r.Right - mw - pw - 16, r.Y + 5), Theme.Up, TextFormatFlags.NoPadding);

            var name = file.Path[(file.Path.LastIndexOf('/') + 1)..];
            TextRenderer.DrawText(g, name, Theme.UiFont, new Rectangle(x, r.Y + 4, r.Right - mw - pw - 24 - x, Theme.Bold.Height + 2), Theme.TextMain, one);
            var folder = file.Kind == ChangeKind.Renamed ? "antes " + file.OldPath
                : file.Path.Contains('/') ? file.Path[..file.Path.LastIndexOf('/')] : "(raíz)";
            TextRenderer.DrawText(g, folder, Theme.Small, new Rectangle(x, r.Y + Theme.Bold.Height + 6, r.Right - x - 6, Theme.Small.Height + 2), Theme.TextDim,
                TextFormatFlags.SingleLine | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
        else
        {
            TextRenderer.DrawText(g, row.Note, Theme.Small, new Rectangle(r.X + 10, r.Y + 4, r.Width - 16, r.Height - 6), Theme.Amber,
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    private Row? Selected => _list.SelectedItem as Row;

    private void ShowSelected()
    {
        var file = Selected?.File;
        _expand.Enabled = file != null;
        if (file != null) _diff.Rtf = ToRtf(file.Diff);
        else if (Selected?.Group != null) _diff.Clear();
    }

    private void OpenSelected()
    {
        var url = Selected?.File?.Url ?? Selected?.Group?.Url;
        if (url != null) DarkControls.Shell(url);
    }

    private void CopyList()
    {
        if (_result == null || _issue == null) return;
        var text = new StringBuilder($"Archivos de #{_issue.Id} {_issue.Subject}\r\n");
        foreach (var repository in TicketFiles(_result).GroupBy(f => f.Repository))
        {
            text.Append("\r\n").Append(repository.Key).Append("\r\n");
            foreach (var f in repository)
                text.Append("  ").Append(f.Kind switch { ChangeKind.Added => "N", ChangeKind.Deleted => "B", ChangeKind.Renamed => "R", _ => "M" })
                    .Append("  ").Append(f.Path).Append("\r\n");
        }
        Clipboard.SetText(text.ToString());
        Status?.Invoke(this, "Lista de archivos copiada al portapapeles");
    }

    private void Expand()
    {
        if (Selected?.File is not { } file) return;
        var form = new Form
        {
            Text = $"{file.Path}  (+{file.Added} −{file.Removed})", BackColor = Theme.Back, StartPosition = FormStartPosition.CenterParent,
            Size = new Size(Theme.S(1000), Theme.S(640)), ShowInTaskbar = true, KeyPreview = true,
        };
        var box = DiffBox();
        form.Controls.Add(box);
        box.Rtf = ToRtf(file.Diff);
        form.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) form.Close(); };
        form.Show(FindForm());
    }

    // ── diferencias ────────────────────────────────────────────────────────

    private static RichTextBox DiffBox() => new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false, DetectUrls = false, BorderStyle = BorderStyle.None,
        BackColor = Theme.Back, ForeColor = Theme.Text, Font = Theme.Mono, ScrollBars = RichTextBoxScrollBars.Both,
    };

    private static string ToRtf(string diff)
    {
        const int maxLines = 5000;
        // colores: 1 texto, 2/3 agregado, 4/5 quitado, 6/7 encabezado de bloque
        var rtf = new StringBuilder(@"{\rtf1\ansi\deff0{\fonttbl{\f0\fmodern Consolas;}}{\colortbl;");
        foreach (var color in new[] { Theme.Text, Theme.DiffAddText, Theme.DiffAddBack, Theme.DiffDelText, Theme.DiffDelBack, Theme.DiffHunkText, Theme.DiffHunkBack })
            rtf.Append(@"\red").Append(color.R).Append(@"\green").Append(color.G).Append(@"\blue").Append(color.B).Append(';');
        rtf.Append(@"}\f0\fs18 ");
        var lines = diff.Replace("\r", "").TrimEnd('\n').Split('\n');
        foreach (var line in lines.Take(maxLines))
        {
            var (fore, back) = line.StartsWith('+') ? (2, 3) : line.StartsWith('-') ? (4, 5) : line.StartsWith("@@") ? (6, 7) : (1, 0);
            rtf.Append(@"\cf").Append(fore).Append(@"\highlight").Append(back).Append(' ');
            foreach (var c in line)
            {
                if (c is '\\' or '{' or '}') rtf.Append('\\').Append(c);
                else if (c == '\t') rtf.Append(@"\tab ");
                else if (c < 128) rtf.Append(c);
                else rtf.Append(@"\u").Append((short)c).Append('?');
            }
            rtf.Append(@"\highlight0\par ");
        }
        if (lines.Length > maxLines) rtf.Append(@"\cf1 … (diferencias muy largas: abrí el archivo en GitLab)\par ");
        return rtf.Append('}').ToString();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _cts?.Cancel();
        base.Dispose(disposing);
    }
}
