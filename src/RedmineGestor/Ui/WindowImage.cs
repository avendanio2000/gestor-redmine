using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RedmineGestor.Ui;

/// <summary>
/// Foto de una parte de una ventana propia, tal como se ve (también lo que dibuja Word metido adentro), aunque tenga
/// algo encima: se le pide a Windows el contenido de la ventana, no lo que hay en la pantalla.
/// </summary>
internal static class WindowImage
{
    private const uint FullContent = 2;

    public static Bitmap? Capture(Form form, Rectangle screenArea)
    {
        if (!form.IsHandleCreated || !GetWindowRect(form.Handle, out var window)) return null;
        int width = window.Right - window.Left, height = window.Bottom - window.Top;
        if (width <= 0 || height <= 0) return null;

        using var whole = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(whole))
        {
            var dc = g.GetHdc();
            bool done = PrintWindow(form.Handle, dc, FullContent);
            g.ReleaseHdc(dc);
            if (!done) return null;
        }
        var part = Rectangle.Intersect(new Rectangle(screenArea.X - window.Left, screenArea.Y - window.Top, screenArea.Width, screenArea.Height),
            new Rectangle(0, 0, width, height));
        return part.Width > 0 && part.Height > 0 ? whole.Clone(part, whole.PixelFormat) : null;
    }

    /// <summary>
    /// Tapa esa zona de un control con su propia foto atenuada, para dejarla mientras lo que había está en otra
    /// ventana. Devuelve null si no se pudo sacar la foto.
    /// </summary>
    public static PictureBox? Cover(Form form, Control parent, Rectangle area)
    {
        if (Capture(form, parent.RectangleToScreen(area)) is not { } picture) return null;
        var cover = new PictureBox { Bounds = area, Image = Dim(picture), SizeMode = PictureBoxSizeMode.Normal, BackColor = Theme.Back };
        parent.Controls.Add(cover);
        cover.BringToFront();
        cover.Update();
        return cover;
    }

    // cuánto queda de la foto; el resto es el velo
    private const float Kept = 0.45f;

    /// <summary>
    /// La misma foto en grises y con un velo, para que se note que es el fondo y no compita con la ventana de adelante.
    /// Reemplaza (y descarta) la original.
    /// </summary>
    public static Bitmap Dim(Bitmap picture)
    {
        // en tema claro lo más claro de la foto (una hoja blanca) queda igual que el fondo de las miniaturas
        static int Under(int target) => Math.Clamp((int)Math.Round((target - Kept * 255) / (1 - Kept)), 0, 255);
        var ground = ThumbnailStrip.Ground;
        var veil = Theme.IsLight ? Color.FromArgb(Under(ground.R), Under(ground.G), Under(ground.B)) : Color.FromArgb(32, 33, 38);
        float rest = (1 - Kept) / 255f, r = Kept * 0.299f, g = Kept * 0.587f, b = Kept * 0.114f;
        var matrix = new ColorMatrix(new[]
        {
            new[] { r, r, r, 0f, 0f },
            new[] { g, g, g, 0f, 0f },
            new[] { b, b, b, 0f, 0f },
            new[] { 0f, 0f, 0f, 1f, 0f },
            new[] { veil.R * rest, veil.G * rest, veil.B * rest, 0f, 1f },
        });
        var dimmed = new Bitmap(picture.Width, picture.Height, PixelFormat.Format32bppRgb);
        using (var canvas = Graphics.FromImage(dimmed))
        using (var attributes = new ImageAttributes())
        {
            attributes.SetColorMatrix(matrix);
            canvas.DrawImage(picture, new Rectangle(0, 0, picture.Width, picture.Height), 0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel, attributes);
        }
        picture.Dispose();
        return dimmed;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out NativeRect r);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
}
