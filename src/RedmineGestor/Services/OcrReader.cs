using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RedmineGestor.Services;

/// <summary>
/// Reconocimiento de texto en imágenes con el motor de Windows (Windows.Media.Ocr), en español. Sirve para leer
/// páginas que son una foto o la zona que se marca en la vista previa. Todo se procesa en el equipo.
/// </summary>
public static class OcrReader
{
    private static readonly Guid IidEngineStatics = new("5bffa85a-3384-3540-9940-699120d428a8");
    private static readonly Guid IidDecoderStatics = new("438ccb26-bcef-4e95-bad6-23a822e58d01");
    private static readonly Guid IidFrameWithBitmap = new("fe287c9a-420c-4963-87ad-691436e08383");
    private static readonly Guid IidLanguageFactory = new("9b0252ac-0c27-44f8-b792-9793fb66c63e");
    private static readonly Guid IidRandomAccessStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");

    /// <summary>
    /// Lee el texto de una imagen. <paramref name="region"/> recorta una zona en proporciones 0..1 (null = toda).
    /// Bloquea: llamar desde un hilo de fondo.
    /// </summary>
    public static string Read(byte[] imageBytes, RectangleF? region, CancellationToken ct)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"redminegestor-ocr-{Guid.NewGuid():N}.png");
        try
        {
            Prepare(imageBytes, region, temp);
            ct.ThrowIfCancellationRequested();
            return ReadFile(temp, ct);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { /* queda en la carpeta temporal */ }
        }
    }

    /// <summary>Recorta la zona, agranda lo chico (mejora mucho el reconocimiento) y guarda como PNG.</summary>
    private static void Prepare(byte[] bytes, RectangleF? region, string destination)
    {
        using var source = new Bitmap(new MemoryStream(bytes));
        var area = new Rectangle(0, 0, source.Width, source.Height);
        if (region is { } r)
        {
            var wanted = new Rectangle((int)(r.X * source.Width), (int)(r.Y * source.Height),
                (int)Math.Ceiling(r.Width * source.Width), (int)Math.Ceiling(r.Height * source.Height));
            wanted.Intersect(area);
            if (wanted.Width > 2 && wanted.Height > 2) area = wanted;
        }
        double scale = Math.Max(area.Width, area.Height) < 1200 ? 2.5 : 1;
        scale = Math.Min(scale, 3500.0 / Math.Max(area.Width, area.Height));
        const int margin = 20; // el motor lee mal el texto pegado al borde
        using var result = new Bitmap((int)(area.Width * scale) + 2 * margin, (int)(area.Height * scale) + 2 * margin, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(result))
        {
            g.Clear(Color.White);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, new Rectangle(margin, margin, result.Width - 2 * margin, result.Height - 2 * margin), area, GraphicsUnit.Pixel);
        }
        result.Save(destination, ImageFormat.Png);
    }

    private static string ReadFile(string path, CancellationToken ct)
    {
        PdfRenderer.RoInitialize(1);
        var owned = new List<IntPtr>();
        IntPtr Own(IntPtr p) { owned.Add(p); return p; }
        try
        {
            var statics = Own(PdfRenderer.Factory("Windows.Media.Ocr.OcrEngine", IidEngineStatics));
            var engine = Own(CreateEngine(statics));

            var iid = IidRandomAccessStream;
            PdfRenderer.Check(PdfRenderer.CreateRandomAccessStreamOnFile(path, 0, ref iid, out var file));
            Own(file);

            var decoders = Own(PdfRenderer.Factory("Windows.Graphics.Imaging.BitmapDecoder", IidDecoderStatics));
            var decoder = Own(Await(decoders, 14, (PdfRenderer.InOut call, out IntPtr op) => call(decoders, file, out op), ct));

            PdfRenderer.Check(Marshal.QueryInterface(decoder, in IidFrameWithBitmap, out var frame));
            Own(frame);
            // 87 = BGRA de 8 bits con alfa premultiplicado, lo que pide el reconocedor
            var bitmap = Own(Await(frame, 7, (TwoNumbers call, out IntPtr op) => call(frame, 87, 0, out op), ct));

            var result = Own(Await(engine, 6, (PdfRenderer.InOut call, out IntPtr op) => call(engine, bitmap, out op), ct));
            return Lines(result);
        }
        finally
        {
            for (int i = owned.Count - 1; i >= 0; i--) Marshal.Release(owned[i]);
        }
    }

    private static IntPtr CreateEngine(IntPtr statics)
    {
        var languages = PdfRenderer.Factory("Windows.Globalization.Language", IidLanguageFactory);
        try
        {
            foreach (var tag in new[] { "es-AR", "es-ES", "es-MX" })
            {
                PdfRenderer.Check(PdfRenderer.WindowsCreateString(tag, tag.Length, out var name));
                try
                {
                    PdfRenderer.Check(PdfRenderer.Method<PdfRenderer.InOut>(languages, 6)(languages, name, out var language));
                    try
                    {
                        PdfRenderer.Check(PdfRenderer.Method<PdfRenderer.InOut>(statics, 9)(statics, language, out var engine));
                        if (engine != IntPtr.Zero) return engine;
                    }
                    finally { Marshal.Release(language); }
                }
                finally { PdfRenderer.WindowsDeleteString(name); }
            }
        }
        finally { Marshal.Release(languages); }

        PdfRenderer.Check(PdfRenderer.Method<PdfRenderer.Out>(statics, 10)(statics, out var fallback));
        return fallback != IntPtr.Zero ? fallback : throw new InvalidOperationException("Windows no tiene instalado el reconocimiento de texto.");
    }

    private delegate int Starter<in T>(T call, out IntPtr operation);

    /// <summary>Lanza una operación asíncrona de Windows, la espera y devuelve su resultado.</summary>
    private static IntPtr Await<T>(IntPtr instance, int slot, Starter<T> start, CancellationToken ct) where T : Delegate
    {
        PdfRenderer.Check(start(PdfRenderer.Method<T>(instance, slot), out var operation));
        try
        {
            PdfRenderer.Wait(operation, ct);
            PdfRenderer.Check(PdfRenderer.Method<PdfRenderer.Out>(operation, 8)(operation, out var result));
            return result;
        }
        finally { Marshal.Release(operation); }
    }

    private static string Lines(IntPtr result)
    {
        PdfRenderer.Check(PdfRenderer.Method<PdfRenderer.Out>(result, 6)(result, out var lines));
        var text = new System.Text.StringBuilder();
        try
        {
            PdfRenderer.Check(PdfRenderer.Method<PdfRenderer.OutUInt>(lines, 7)(lines, out var count));
            for (uint i = 0; i < count; i++)
            {
                PdfRenderer.Check(PdfRenderer.Method<PdfRenderer.ByIndex>(lines, 6)(lines, i, out var line));
                try
                {
                    PdfRenderer.Check(PdfRenderer.Method<PdfRenderer.Out>(line, 7)(line, out var value));
                    var pointer = WindowsGetStringRawBuffer(value, out var length);
                    text.AppendLine(Marshal.PtrToStringUni(pointer, (int)length));
                    PdfRenderer.WindowsDeleteString(value);
                }
                finally { Marshal.Release(line); }
            }
        }
        finally { Marshal.Release(lines); }
        return text.ToString().Trim();
    }

    private delegate int TwoNumbers(IntPtr self, int first, int second, out IntPtr value);

    [DllImport("combase.dll")]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr text, out uint length);
}
