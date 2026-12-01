using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;

namespace RedmineGestor.Services;

public sealed record MailMessageInfo(string Subject, string From, string To, string Cc, DateTime? Sent, List<string> Attachments, string Body);

/// <summary>
/// Lee lo básico de un correo de Outlook (.msg) sin necesitar Outlook: es un archivo compuesto OLE con una
/// secuencia por propiedad MAPI. Solo extrae texto; no interpreta HTML ni carga nada de afuera.
/// </summary>
public static partial class MsgReader
{
    private const uint RootMode = 0x20;   // STGM_READ | STGM_SHARE_DENY_WRITE
    private const uint ChildMode = 0x10;  // STGM_READ | STGM_SHARE_EXCLUSIVE

    public static MailMessageInfo Read(string path)
    {
        Marshal.ThrowExceptionForHR(StgOpenStorage(path, IntPtr.Zero, RootMode, IntPtr.Zero, 0, out var root));
        try
        {
            var from = Text(root, "0C1A");
            var address = Text(root, "5D01");
            if (address.Length == 0) address = Text(root, "0C1F");
            if (address.Contains('@') && !address.Equals(from, StringComparison.OrdinalIgnoreCase)) from = $"{from} <{address}>".Trim();

            var body = Text(root, "1000");
            if (body.Length == 0) body = FromHtml(Bytes(root, "__substg1.0_10130102"));
            if (body.Length == 0) body = "(el cuerpo del correo está en un formato que solo se ve con Abrir)";

            return new MailMessageInfo(Text(root, "0037"), from, Text(root, "0E04"), Text(root, "0E03"), SentDate(root), AttachmentNames(root), body);
        }
        finally
        {
            Marshal.FinalReleaseComObject(root);
        }
    }

    private static string Text(IStorage storage, string property)
    {
        var unicode = Bytes(storage, $"__substg1.0_{property}001F");
        if (unicode != null) return Encoding.Unicode.GetString(unicode).TrimEnd('\0').Trim();
        var ansi = Bytes(storage, $"__substg1.0_{property}001E");
        return ansi != null ? Encoding.Latin1.GetString(ansi).TrimEnd('\0').Trim() : "";
    }

    private static byte[]? Bytes(IStorage storage, string name)
    {
        if (storage.OpenStream(name, IntPtr.Zero, ChildMode, 0, out var stream) < 0 || stream == null) return null;
        try
        {
            stream.Stat(out var stat, 1);
            var buffer = new byte[Math.Min(stat.cbSize, 2 * 1024 * 1024)];
            stream.Read(buffer, buffer.Length, IntPtr.Zero);
            return buffer;
        }
        finally
        {
            Marshal.FinalReleaseComObject(stream);
        }
    }

    private static DateTime? SentDate(IStorage root)
    {
        // propiedades de tamaño fijo: 32 bytes de encabezado y luego entradas de 16 (etiqueta, marcas, valor)
        var data = Bytes(root, "__properties_version1.0");
        if (data == null) return null;
        foreach (var wanted in new uint[] { 0x00390040, 0x0E060040 })
            for (int i = 32; i + 16 <= data.Length; i += 16)
                if (BitConverter.ToUInt32(data, i) == wanted)
                {
                    long ticks = BitConverter.ToInt64(data, i + 8);
                    if (ticks > 0 && ticks < DateTime.MaxValue.ToFileTimeUtc()) return DateTime.FromFileTimeUtc(ticks).ToLocalTime();
                }
        return null;
    }

    private static List<string> AttachmentNames(IStorage root)
    {
        var names = new List<string>();
        for (int i = 0; i < 100; i++)
        {
            if (root.OpenStorage($"__attach_version1.0_#{i:X8}", IntPtr.Zero, ChildMode, IntPtr.Zero, 0, out var attach) < 0 || attach == null) break;
            try
            {
                var name = Text(attach, "3707");
                if (name.Length == 0) name = Text(attach, "3704");
                if (name.Length > 0) names.Add(name);
            }
            finally
            {
                Marshal.FinalReleaseComObject(attach);
            }
        }
        return names;
    }

    [GeneratedRegex(@"<(style|script|head)\b[\s\S]*?</\1>", RegexOptions.IgnoreCase)]
    private static partial Regex HiddenBlocks();

    [GeneratedRegex(@"<(br|/p|/div|/tr|/li|/h\d)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreaks();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Tags();

    private static string FromHtml(byte[]? html)
    {
        if (html == null) return "";
        var text = Encoding.UTF8.GetString(html);
        if (text.Contains('�')) text = Encoding.Latin1.GetString(html);
        text = HiddenBlocks().Replace(text, "");
        text = LineBreaks().Replace(text, "\n");
        text = WebUtility.HtmlDecode(Tags().Replace(text, ""));
        return Regex.Replace(text.Replace("\r", ""), @"\n[ \t ]*(\n[ \t ]*)+", "\n\n").Trim();
    }

    // ── interop ────────────────────────────────────────────────────────────

    [DllImport("ole32.dll")]
    private static extern int StgOpenStorage([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr priority, uint mode, IntPtr exclude, uint reserved, out IStorage storage);

    // el orden de los métodos es el de la tabla virtual de IStorage; solo se usan OpenStream y OpenStorage
    [ComImport, Guid("0000000b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IStorage
    {
        void CreateStream();
        [PreserveSig] int OpenStream([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr reserved1, uint mode, uint reserved2, out IStream? stream);
        void CreateStorage();
        [PreserveSig] int OpenStorage([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr priority, uint mode, IntPtr exclude, uint reserved, out IStorage? storage);
    }
}
