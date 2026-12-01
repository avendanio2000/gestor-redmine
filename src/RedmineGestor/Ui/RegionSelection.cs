namespace RedmineGestor.Ui;

/// <summary>Zona marcada con el mouse sobre una página o imagen, en proporciones 0..1 de lo que se ve.</summary>
internal static class RegionSelection
{
    public static RectangleF? From(Point start, Point end, Rectangle area)
    {
        var r = Rectangle.FromLTRB(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Max(start.X, end.X), Math.Max(start.Y, end.Y));
        r.Intersect(area);
        if (r.Width < 8 || r.Height < 8 || area.Width <= 0 || area.Height <= 0) return null;
        return new RectangleF((r.X - area.X) / (float)area.Width, (r.Y - area.Y) / (float)area.Height,
            r.Width / (float)area.Width, r.Height / (float)area.Height);
    }

    public static void Draw(Graphics g, Rectangle area, RectangleF region)
    {
        var r = new RectangleF(area.X + region.X * area.Width, area.Y + region.Y * area.Height, region.Width * area.Width, region.Height * area.Height);
        using var fill = new SolidBrush(Color.FromArgb(60, Theme.Accent));
        using var border = new Pen(Theme.Accent, 2f);
        g.FillRectangle(fill, r);
        g.DrawRectangle(border, r.X, r.Y, r.Width, r.Height);
    }
}
