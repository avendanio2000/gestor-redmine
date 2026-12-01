namespace RedmineGestor.Ui;

/// <summary>Posición de los divisores móviles: colocarla sin salirse de los límites y saber cuándo la cambió el usuario.</summary>
internal static class Splitters
{
    /// <summary>Coloca el divisor, ajustado a los mínimos de cada panel (una posición guardada puede no entrar).</summary>
    public static void Place(this SplitContainer split, int distance)
    {
        int total = split.Orientation == Orientation.Vertical ? split.Width : split.Height;
        int max = total - split.SplitterWidth - split.Panel2MinSize;
        if (max >= split.Panel1MinSize) split.SplitterDistance = Math.Clamp(distance, split.Panel1MinSize, max);
    }

    /// <summary>
    /// Avisa solo cuando el usuario arrastró el divisor, no cuando se mueve porque cambió el tamaño de la ventana
    /// (si no, al achicarla se perdería la posición elegida).
    /// </summary>
    public static void OnUserMove(this SplitContainer split, Action moved)
    {
        bool dragging = false;
        split.SplitterMoving += (_, _) => dragging = true;
        split.MouseUp += (_, _) =>
        {
            if (!dragging) return;
            dragging = false;
            split.BeginInvoke(moved); // al soltar, el control todavía no aplicó la posición nueva
        };
    }
}
