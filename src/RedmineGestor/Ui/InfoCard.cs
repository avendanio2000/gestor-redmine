using System.Drawing.Drawing2D;

namespace RedmineGestor.Ui;

/// <summary>
/// Tarjeta oscura con encabezado e insignia (LOCAL / NUBE…), con filas
/// clave → valor, textos y botones.
/// </summary>
public sealed class InfoCard : Panel
{
    private readonly TableLayoutPanel _body = new()
    {
        ColumnCount = 2,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        BackColor = Color.Transparent,
        Location = new Point(12, 34),
        Margin = Padding.Empty,
        Padding = Padding.Empty,
    };

    public string Title { get; set; }
    public string? Badge { get; set; }
    public Color BadgeColor { get; set; } = Theme.Up;
    public Color Accent { get; set; } = Theme.Border;

    public InfoCard(string title, string? badge = null, Color? badgeColor = null)
    {
        Title = title;
        Badge = badge;
        if (badgeColor is { } bc) BadgeColor = bc;
        DoubleBuffered = true;
        BackColor = Theme.Back;
        Margin = new Padding(0, 0, 0, 10);
        _body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(_body);
    }

    public void ClearBody()
    {
        _body.SuspendLayout();
        foreach (Control c in _body.Controls.Cast<Control>().ToList()) c.Dispose();
        _body.Controls.Clear();
        _body.RowStyles.Clear();
        _body.RowCount = 0;
        _body.ResumeLayout();
    }

    private void AddSpan(Control c)
    {
        int row = _body.RowCount++;
        _body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _body.Controls.Add(c, 0, row);
        _body.SetColumnSpan(c, 2);
    }

    public void AddRow(string key, string value, Color? color = null, Action? onClick = null)
    {
        int row = _body.RowCount++;
        _body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var k = new Label { Text = key, AutoSize = true, Font = Theme.Small, ForeColor = Theme.TextDim, Margin = new Padding(0, 3, 10, 3) };
        Control v;
        if (onClick != null)
        {
            var link = new LinkLabel
            {
                Text = value, AutoSize = true, Font = Theme.Small, LinkColor = Theme.AccentSoft, ActiveLinkColor = Theme.Highlight,
                VisitedLinkColor = Theme.AccentSoft, LinkBehavior = LinkBehavior.HoverUnderline, Margin = new Padding(0, 3, 0, 3),
            };
            link.LinkClicked += (_, _) => onClick();
            v = link;
        }
        else v = new Label { Text = value, AutoSize = true, Font = Theme.Small, ForeColor = color ?? Theme.Text, Margin = new Padding(0, 3, 0, 3) };
        _body.Controls.Add(k, 0, row);
        _body.Controls.Add(v, 1, row);
    }

    public void AddText(string text, Color? color = null, Font? font = null)
        => AddSpan(new Label { Text = text, AutoSize = true, Font = font ?? Theme.Small, ForeColor = color ?? Theme.TextDim, Margin = new Padding(0, 3, 0, 3) });

    public void AddButtons(params Button[] buttons)
    {
        var flow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, BackColor = Color.Transparent, Margin = new Padding(0, 6, 0, 2) };
        flow.Controls.AddRange(buttons);
        AddSpan(flow);
    }

    public void AddControl(Control c) => AddSpan(c);

    /// <summary>Ajusta alto y ancho de los textos al ancho disponible.</summary>
    public void Fit(int width)
    {
        Width = width;
        int inner = Math.Max(120, width - 24);
        int keyW = 0;
        foreach (Control c in _body.Controls)
            if (_body.GetColumn(c) == 0 && _body.GetColumnSpan(c) == 1)
            {
                c.MaximumSize = new Size(inner / 2, 0);
                keyW = Math.Max(keyW, c.PreferredSize.Width + c.Margin.Horizontal);
            }
        foreach (Control c in _body.Controls)
        {
            bool span = _body.GetColumnSpan(c) == 2;
            if (!span && _body.GetColumn(c) == 0) continue;
            int max = span ? inner : Math.Max(60, inner - keyW);
            if (c is Label or LinkLabel) c.MaximumSize = new Size(max, 0);
            else if (c is FlowLayoutPanel f) f.MaximumSize = new Size(max, 0);
            else c.Width = max;
        }
        _body.MaximumSize = new Size(inner, 0);
        _body.PerformLayout();
        Height = 34 + (_body.Controls.Count > 0 ? _body.PreferredSize.Height : 0) + 12;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Back);
        Theme.FillRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8, Theme.Panel, Accent, Accent == Theme.Border ? 1f : 1.4f);
        TextRenderer.DrawText(g, Title.ToUpperInvariant(), Theme.Bold, new Rectangle(12, 8, Width - 110, 20), Theme.TextMain,
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
        if (!string.IsNullOrEmpty(Badge))
            Theme.DrawBadge(g, Badge, Theme.Caption, BadgeColor, Width - 12, 10, alignRight: true);
    }
}
