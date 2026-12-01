using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;

namespace RedmineGestor.Services;

/// <summary>
/// Texto de un documento (Word, Excel, PowerPoint, PDF…) con los filtros que Windows usa para indexar archivos.
/// Un PDF que es solo imágenes no tiene texto: en ese caso devuelve vacío y se usa el reconocimiento óptico.
/// </summary>
public static partial class DocumentText
{
    private const int ChunkIsText = 1, LastText = 0x00041709, MaxCharacters = 400_000;
    private static readonly Guid WindowsPdfFilter = new("6C337B26-3E38-4F98-813B-FBA18BAB64F5");

    public static string Read(string path)
    {
        IFilter? filter = null;
        IStream? stream = null;
        try
        {
            if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                // el filtro de PDF de Windows se alimenta con un flujo, no con la ruta
                var instance = Activator.CreateInstance(Type.GetTypeFromCLSID(WindowsPdfFilter)!)!;
                filter = (IFilter)instance;
                if (SHCreateStreamOnFileEx(path, 0x40, 0, false, IntPtr.Zero, out stream) < 0 || stream == null) return "";
                if (((IInitializeWithStream)instance).Initialize(stream, 0) < 0) return "";
            }
            else if (LoadIFilter(path, IntPtr.Zero, out filter) < 0 || filter == null) return "";

            if (filter.Init(1 | 2 | 4 | 8, 0, IntPtr.Zero, out _) < 0) return "";
            var text = new StringBuilder();
            var buffer = new char[8192];
            while (text.Length < MaxCharacters && filter.GetChunk(out var chunk) >= 0)
            {
                if ((chunk.Flags & ChunkIsText) == 0) continue;
                while (text.Length < MaxCharacters)
                {
                    uint size = (uint)buffer.Length;
                    int hr = filter.GetText(ref size, buffer);
                    if (hr < 0) break;
                    text.Append(buffer, 0, (int)size);
                    if (hr == LastText) break;
                }
                text.Append('\n');
            }
            return Tidy(text.ToString());
        }
        finally
        {
            if (filter != null) Marshal.FinalReleaseComObject(filter);
            if (stream != null) Marshal.FinalReleaseComObject(stream);
        }
    }

    [GeneratedRegex(@"(?<!\p{L})(?:\p{L} ){3,}\p{L}(?!\p{L})")]
    private static partial Regex SpacedLetters();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex Spaces();

    /// <summary>Junta las palabras escritas letra por letra ("G O B I E R N O") para que la voz no las deletree.</summary>
    public static string Tidy(string text)
    {
        text = SpacedLetters().Replace(text.Replace("\r", ""), m => m.Value.Replace(" ", ""));
        return Regex.Replace(Spaces().Replace(text, " "), @"\n\s*\n+", "\n").Trim();
    }

    // ── interop ────────────────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct PropSpec { public uint Kind; public IntPtr Value; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FullPropSpec { public Guid Set; public PropSpec Spec; }

    [StructLayout(LayoutKind.Sequential)]
    private struct StatChunk
    {
        public uint Id;
        public int BreakType, Flags;
        public uint Locale;
        public FullPropSpec Attribute;
        public uint Source, Start, Length;
    }

    [ComImport, Guid("89BCB740-6119-101A-BCB7-00DD010655AF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFilter
    {
        [PreserveSig] int Init(uint flags, uint count, IntPtr attributes, out uint state);
        [PreserveSig] int GetChunk(out StatChunk chunk);
        [PreserveSig] int GetText(ref uint size, [MarshalAs(UnmanagedType.LPArray)] char[] buffer);
    }

    [ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithStream
    {
        [PreserveSig] int Initialize(IStream stream, uint mode);
    }

    [DllImport("query.dll", CharSet = CharSet.Unicode)]
    private static extern int LoadIFilter(string path, IntPtr outer, out IFilter? filter);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(string file, uint mode, uint attributes, [MarshalAs(UnmanagedType.Bool)] bool create, IntPtr template, out IStream? stream);
}
