using System.Runtime.InteropServices;

namespace RedmineGestor.Ui;

/// <summary>
/// Texto repartido en renglones por la propia app, para saber dónde cae cada palabra y poder marcar la que se está
/// leyendo. Las posiciones son las del texto original (el mismo que se le pasa a la voz).
/// </summary>
internal sealed class WrappedText
{
    private const TextFormatFlags Flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    private readonly List<(int Start, int Length)> _lines = new();
    private readonly string _text;
    private readonly Font _font;

    public int LineHeight { get; }
    public int Height => Math.Max(1, _lines.Count) * LineHeight;

    public WrappedText(string text, Font font, int width)
    {
        _text = text.Replace('\t', ' '); // mismo largo: las posiciones no cambian
        _font = font;
        LineHeight = TextRenderer.MeasureText("Ág", font, new Size(int.MaxValue, int.MaxValue), Flags).Height;
        width = Math.Max(20, width);

        for (int paragraph = 0; paragraph <= _text.Length;)
        {
            int end = _text.IndexOf('\n', paragraph);
            if (end < 0) end = _text.Length;
            if (end == paragraph) _lines.Add((paragraph, 0));
            for (int start = paragraph; start < end;)
            {
                int fits = start;
                for (int at = start; at < end;)
                {
                    int word = at;
                    while (word < end && _text[word] == ' ') word++;
                    while (word < end && _text[word] != ' ') word++;
                    if (Measure(start, word) > width) break;
                    fits = at = word;
                }
                if (fits == start) // una palabra más ancha que el renglón (una dirección web): se corta por letras
                {
                    fits = start + 1;
                    while (fits < end && Measure(start, fits + 1) <= width) fits++;
                }
                _lines.Add((start, fits - start));
                start = fits;
                while (start < end && _text[start] == ' ') start++;
            }
            paragraph = end + 1;
        }
    }

    private int Measure(int from, int to)
        => to <= from ? 0 : TextRenderer.MeasureText(_text[from..to], _font, new Size(int.MaxValue, int.MaxValue), Flags).Width;

    private int LineOf(int position)
    {
        int line = _lines.FindLastIndex(l => l.Start <= position);
        return Math.Max(0, line);
    }

    /// <summary>Distancia desde arriba hasta el renglón donde está esa posición.</summary>
    public int TopOf(int position) => LineOf(position) * LineHeight;

    /// <summary>Dibuja el texto; con <paramref name="word"/> marca su párrafo y, más fuerte, la palabra.</summary>
    public void Draw(Graphics g, Point origin, Color color, (int Start, int Length)? word = null)
    {
        if (word is { } w && w.Start >= 0 && w.Start < _text.Length)
        {
            int from = w.Start == 0 ? 0 : _text.LastIndexOf('\n', w.Start - 1) + 1;
            int to = _text.IndexOf('\n', w.Start);
            if (to < 0) to = _text.Length;
            for (int i = 0; i < _lines.Count; i++)
            {
                var (start, length) = _lines[i];
                if (start < from || start >= to || length == 0) continue;
                using var back = new SolidBrush(Theme.ReadingParagraph);
                g.FillRectangle(back, origin.X - 3, origin.Y + i * LineHeight, Measure(start, start + length) + 6, LineHeight);
            }
            int line = LineOf(w.Start);
            var (first, count) = _lines[line];
            int last = Math.Min(first + count, w.Start + w.Length);
            if (last > w.Start)
            {
                int x = origin.X + Measure(first, w.Start), right = origin.X + Measure(first, last);
                Theme.FillRound(g, new RectangleF(x - 2, origin.Y + line * LineHeight, right - x + 4, LineHeight), 3, Theme.ReadingWord);
            }
        }
        for (int i = 0; i < _lines.Count; i++)
        {
            var (start, length) = _lines[i];
            if (length > 0) TextRenderer.DrawText(g, _text.Substring(start, length), _font, new Point(origin.X, origin.Y + i * LineHeight), color, Flags);
        }
    }
}

/// <summary>Marca en un cuadro de texto el párrafo que se está leyendo y, más fuerte, la palabra actual.</summary>
internal sealed class TextHighlighter(RichTextBox box, int offset = 0)
{
    private const int WmSetRedraw = 0x000B, EmGetScrollPos = 0x04DD, EmSetScrollPos = 0x04DE;

    private (int Start, int Length) _paragraph, _word;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, ref Point point);

    public void Mark(int start, int length)
    {
        start += offset;
        if (box.IsDisposed) return;
        var text = box.Text;
        if (start < 0 || start >= text.Length) return;
        length = Math.Min(length, text.Length - start);
        int from = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
        int to = text.IndexOf('\n', start);
        if (to < 0) to = text.Length;

        Quietly(() =>
        {
            if (_paragraph != (from, to - from))
            {
                Fill(_paragraph, box.BackColor);
                _paragraph = (from, to - from);
                Fill(_paragraph, Theme.ReadingParagraph);
            }
            else Fill(_word, Theme.ReadingParagraph);
            _word = (start, length);
            Fill(_word, Theme.ReadingWord);
            box.Select(start, 0);
        });

        var at = box.GetPositionFromCharIndex(start);
        if (at.Y < 0 || at.Y > box.ClientSize.Height - box.Font.Height * 2) box.ScrollToCaret();
    }

    public void Clear()
    {
        if (box.IsDisposed) return;
        Quietly(() =>
        {
            Fill(_paragraph, box.BackColor);
            _paragraph = _word = default;
            box.Select(Math.Min(offset, box.TextLength), 0);
        });
    }

    private void Fill((int Start, int Length) range, Color color)
    {
        if (range.Length <= 0 || range.Start + range.Length > box.TextLength) return;
        box.Select(range.Start, range.Length);
        box.SelectionBackColor = color;
    }

    // cambiar colores obliga a seleccionar: se hace sin redibujar y sin que se mueva el desplazamiento
    private void Quietly(Action change)
    {
        var scroll = Point.Empty;
        SendMessage(box.Handle, EmGetScrollPos, IntPtr.Zero, ref scroll);
        SendMessage(box.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
        try { change(); }
        finally
        {
            SendMessage(box.Handle, EmSetScrollPos, IntPtr.Zero, ref scroll);
            SendMessage(box.Handle, WmSetRedraw, 1, IntPtr.Zero);
            box.Invalidate();
        }
    }
}
