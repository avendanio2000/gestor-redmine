using RedmineGestor.Models;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

public enum DetailPart { All, HeaderOnly, BodyOnly }

/// <summary>
/// Panel central: el detalle del ticket y, si está fijada, la tarjeta del título en un panel propio arriba que no
/// se mueve al desplazar el resto (como las filas inmovilizadas de una planilla).
/// </summary>
public sealed class IssueDetailPanel : Panel
{
    private readonly AppConfig _cfg;
    private readonly IssueDetailView _header;
    private readonly IssueDetailView _body;
    private bool _syncing;

    public event EventHandler<int>? IssueLinkClicked;
    public event EventHandler<Issue>? OpenInBrowser;
    public event EventHandler<(int Id, bool Follow)>? FollowRequested;
    public event EventHandler<Issue>? TimeRequested;
    public event EventHandler<Issue>? EditRequested;

    /// <summary>Cambió el color del encabezado o la opción de aplicarlo también al árbol.</summary>
    public event EventHandler? ColorsChanged;

    public event EventHandler<(string Key, string Text)>? ReadRequested;

    public void BeginReading(string key) => _body.BeginReading(key);
    public void Highlight(string key, int start, int length) => _body.Highlight(key, start, length);
    public void EndReading() => _body.EndReading();

    public IssueDetailPanel(IssueRepository repo, AppConfig cfg)
    {
        _cfg = cfg;
        BackColor = Theme.Back;
        _header = new IssueDetailView(repo, cfg) { Dock = DockStyle.Top, Part = DetailPart.HeaderOnly, Visible = false };
        _body = new IssueDetailView(repo, cfg) { Dock = DockStyle.Fill };
        Controls.Add(_body);
        Controls.Add(_header);

        foreach (var view in new[] { _header, _body })
        {
            view.IssueLinkClicked += (_, id) => IssueLinkClicked?.Invoke(this, id);
            view.OpenInBrowser += (_, issue) => OpenInBrowser?.Invoke(this, issue);
            view.FollowRequested += (_, req) => FollowRequested?.Invoke(this, req);
            view.TimeRequested += (_, issue) => TimeRequested?.Invoke(this, issue);
            view.EditRequested += (_, issue) => EditRequested?.Invoke(this, issue);
            view.PinRequested += (_, _) => TogglePin();
            view.ColorRequested += (_, _) => ChooseColor();
            view.ReadRequested += (_, request) => ReadRequested?.Invoke(this, request);
        }
        _header.WheelPassed += (_, delta) => _body.ScrollByWheel(delta);
        _header.LayoutDone += (_, _) => FitHeader();
        _body.LayoutDone += (_, _) => AlignHeader();
        ApplyPin();
    }

    public Issue? Issue => _body.Issue;

    public void ShowLoading(Issue summary)
    {
        _body.ShowLoading(summary);
        _header.ShowLoading(summary);
        ShowHeader();
    }

    public void ShowIssue(Issue detail)
    {
        _body.ShowIssue(detail);
        _header.ShowIssue(detail);
        ShowHeader();
    }

    public void ShowError(string message)
    {
        _body.ShowError(message);
        _header.ShowError(message);
    }

    public void Clear()
    {
        _body.Clear();
        _header.Clear();
        ShowHeader();
    }

    private void ShowHeader() => _header.Visible = _cfg.HeaderPinned && _body.Issue != null;

    private void ApplyPin()
    {
        _body.Part = _cfg.HeaderPinned ? DetailPart.BodyOnly : DetailPart.All;
        ShowHeader();
        _body.Rebuild();
        _header.Rebuild();
    }

    private void TogglePin()
    {
        _cfg.HeaderPinned = !_cfg.HeaderPinned;
        _cfg.Save();
        ApplyPin();
    }

    private void AlignHeader()
    {
        if (_syncing || !_cfg.HeaderPinned || _header.RightReserve == _body.ScrollWidth) return;
        _syncing = true;
        _header.RightReserve = _body.ScrollWidth;
        _header.Rebuild();
        _syncing = false;
    }

    private void FitHeader()
    {
        int height = Math.Max(0, _header.ContentHeight);
        if (_header.Height != height) _header.Height = height;
    }

    private void ChooseColor()
    {
        ColorGrid.Show(this, HeaderColors.Parse(_cfg.HeaderColor), _cfg.ColorTreeLeaves, color =>
        {
            _cfg.HeaderColor = color is { } c ? HeaderColors.ToText(c) : "";
            _cfg.Save();
            _header.Invalidate();
            _body.Invalidate();
            ColorsChanged?.Invoke(this, EventArgs.Empty);
        }, toLeaves =>
        {
            _cfg.ColorTreeLeaves = toLeaves;
            _cfg.Save();
            ColorsChanged?.Invoke(this, EventArgs.Empty);
        });
    }
}
