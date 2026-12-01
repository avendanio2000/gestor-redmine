using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace RedmineGestor.Services;

/// <summary>Una página ya dibujada (PNG), con su número y el total del documento.</summary>
public sealed record PdfPageImage(int Index, int Total, byte[] Png);

/// <summary>
/// Dibuja las páginas de un PDF con el motor que trae Windows (Windows.Data.Pdf), sin depender de visores
/// instalados ni de paquetes externos. Se llama a la interfaz binaria de Windows Runtime directamente; los números
/// de método y los identificadores salen de los metadatos del sistema (System32\WinMetadata).
/// </summary>
public static class PdfRenderer
{
    private static readonly Guid IidDocumentStatics = new("433a0b5f-c007-4788-90f2-08143d922599");
    private static readonly Guid IidRenderOptions = new("3c98056f-b7cf-4c29-9a04-52d90267f425");
    private static readonly Guid IidRandomAccessStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    private static readonly Guid IidStream = new("0000000c-0000-0000-c000-000000000046");

    /// <summary>Dibuja hasta <paramref name="maxPages"/> páginas. Bloquea: llamar desde un hilo de fondo.</summary>
    public static void Render(string path, int width, int maxPages, IProgress<PdfPageImage> progress, CancellationToken ct)
    {
        RoInitialize(1); // hilo multiproceso; si ya estaba inicializado, no importa
        var owned = new List<IntPtr>();
        IntPtr Own(IntPtr p) { owned.Add(p); return p; }
        try
        {
            var iid = IidRandomAccessStream;
            Check(CreateRandomAccessStreamOnFile(path, 0, ref iid, out var file));
            Own(file);

            var statics = Own(Factory("Windows.Data.Pdf.PdfDocument", IidDocumentStatics));
            Check(Method<InOut>(statics, 8)(statics, file, out var loading));     // LoadFromStreamAsync
            Own(loading);
            Wait(loading, ct);
            Check(Method<Out>(loading, 8)(loading, out var document));             // GetResults
            Own(document);
            Check(Method<OutUInt>(document, 7)(document, out var total));          // PageCount

            for (uint i = 0; i < total && i < maxPages; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report(new PdfPageImage((int)i, (int)total, RenderPage(document, i, width, ct)));
            }
        }
        finally
        {
            for (int i = owned.Count - 1; i >= 0; i--) Marshal.Release(owned[i]);
        }
    }

    private static byte[] RenderPage(IntPtr document, uint index, int width, CancellationToken ct)
    {
        var owned = new List<IntPtr>();
        IntPtr Own(IntPtr p) { owned.Add(p); return p; }
        try
        {
            Check(Method<ByIndex>(document, 6)(document, index, out var page));   // GetPage
            Own(page);
            Check(Method<OutSize>(page, 10)(page, out var size));                  // Size
            int height = size.Width > 0 ? Math.Max(1, (int)Math.Round(width * size.Height / size.Width)) : width;

            var output = Own(Activate("Windows.Storage.Streams.InMemoryRandomAccessStream", IidRandomAccessStream));
            var options = Own(Activate("Windows.Data.Pdf.PdfPageRenderOptions", IidRenderOptions));
            Check(Method<SetUInt>(options, 9)(options, (uint)width));              // DestinationWidth
            Check(Method<SetUInt>(options, 11)(options, (uint)height));            // DestinationHeight

            Check(Method<InInOut>(page, 7)(page, output, options, out var rendering)); // RenderToStreamAsync con opciones
            Own(rendering);
            Wait(rendering, ct);
            Check(Method<NoArgs>(rendering, 8)(rendering));
            return ReadAll(output);
        }
        finally
        {
            for (int i = owned.Count - 1; i >= 0; i--) Marshal.Release(owned[i]);
        }
    }

    private static byte[] ReadAll(IntPtr randomAccessStream)
    {
        var iid = IidStream;
        Check(CreateStreamOverRandomAccessStream(randomAccessStream, ref iid, out var instance));
        var stream = (IStream)instance;
        var count = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            stream.Stat(out var stat, 1);
            stream.Seek(0, 0, IntPtr.Zero);
            using var all = new MemoryStream((int)stat.cbSize);
            var buffer = new byte[81920];
            while (all.Length < stat.cbSize)
            {
                stream.Read(buffer, buffer.Length, count);
                int read = Marshal.ReadInt32(count);
                if (read <= 0) break;
                all.Write(buffer, 0, read);
            }
            return all.ToArray();
        }
        finally
        {
            Marshal.FreeHGlobal(count);
            Marshal.FinalReleaseComObject(instance);
        }
    }

    // ── Windows Runtime ────────────────────────────────────────────────────

    internal static IntPtr Factory(string className, Guid iid)
    {
        Check(WindowsCreateString(className, className.Length, out var name));
        try
        {
            Check(RoGetActivationFactory(name, ref iid, out var factory));
            return factory;
        }
        finally { WindowsDeleteString(name); }
    }

    private static IntPtr Activate(string className, Guid iid)
    {
        Check(WindowsCreateString(className, className.Length, out var name));
        try
        {
            Check(RoActivateInstance(name, out var instance));
            try
            {
                Check(Marshal.QueryInterface(instance, in iid, out var wanted));
                return wanted;
            }
            finally { Marshal.Release(instance); }
        }
        finally { WindowsDeleteString(name); }
    }

    /// <summary>Espera a que termine una operación asíncrona de Windows.</summary>
    internal static void Wait(IntPtr operation, CancellationToken ct)
    {
        Check(Marshal.QueryInterface(operation, in IidAsyncInfo, out var info));
        try
        {
            var getStatus = Method<OutInt>(info, 7);
            var clock = Stopwatch.StartNew();
            int status;
            while (true)
            {
                Check(getStatus(info, out status));
                if (status != 0) break; // 0 en curso, 1 terminada, 2 cancelada, 3 con error
                ct.ThrowIfCancellationRequested();
                if (clock.Elapsed.TotalSeconds > 30) throw new TimeoutException("Windows no terminó de leer el PDF.");
                Thread.Sleep(10);
            }
            if (status == 3)
            {
                Check(Method<OutInt>(info, 8)(info, out var error));
                Marshal.ThrowExceptionForHR(error);
            }
            if (status == 2) throw new OperationCanceledException();
        }
        finally { Marshal.Release(info); }
    }

    internal static T Method<T>(IntPtr instance, int slot) where T : Delegate
        => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

    internal static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    private delegate int NoArgs(IntPtr self);
    internal delegate int Out(IntPtr self, out IntPtr value);
    internal delegate int InOut(IntPtr self, IntPtr input, out IntPtr value);
    private delegate int InInOut(IntPtr self, IntPtr first, IntPtr second, out IntPtr value);
    internal delegate int ByIndex(IntPtr self, uint index, out IntPtr value);
    internal delegate int OutUInt(IntPtr self, out uint value);
    private delegate int OutInt(IntPtr self, out int value);
    private delegate int SetUInt(IntPtr self, uint value);
    private delegate int OutSize(IntPtr self, out PageSize value);

    [StructLayout(LayoutKind.Sequential)]
    private struct PageSize
    {
        public float Width, Height;
    }

    [DllImport("combase.dll")]
    internal static extern int RoInitialize(int type);

    [DllImport("combase.dll")]
    internal static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string text, int length, out IntPtr result);

    [DllImport("combase.dll")]
    internal static extern int WindowsDeleteString(IntPtr text);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr className, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll")]
    private static extern int RoActivateInstance(IntPtr className, out IntPtr instance);

    [DllImport("shcore.dll", CharSet = CharSet.Unicode)]
    internal static extern int CreateRandomAccessStreamOnFile(string path, uint accessMode, ref Guid iid, out IntPtr stream);

    [DllImport("shcore.dll")]
    private static extern int CreateStreamOverRandomAccessStream(IntPtr stream, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object result);
}
