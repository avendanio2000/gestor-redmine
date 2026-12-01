using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace RedmineGestor.Ui;

/// <summary>
/// Aloja el visor que Windows tiene registrado para una extensión (el mismo del panel de vista previa del
/// Explorador). Se activa siempre fuera de proceso (prevhost), así un visor de terceros no corre dentro de la app.
/// </summary>
internal sealed class ShellPreview : IDisposable
{
    private const string PreviewHandlerIid = "{8895b1c6-b41f-4c1c-a562-0d564250836f}";
    private const uint AssocStrShellExtension = 16;
    private const uint ClsctxInprocServer = 0x1, ClsctxLocalServer = 0x4;
    private const uint StgmRead = 0x0, StgmShareDenyNone = 0x40;

    private object? _handler;
    private IStream? _stream;

    private ShellPreview() { }

    /// <summary>CLSID del visor registrado para la extensión (".docx"), o null si Windows no tiene uno.</summary>
    public static Guid? FindHandler(string extension)
    {
        if (string.IsNullOrEmpty(extension)) return null;
        var buffer = new StringBuilder(64);
        uint length = (uint)buffer.Capacity;
        return AssocQueryString(0, AssocStrShellExtension, extension, PreviewHandlerIid, buffer, ref length) == 0
               && Guid.TryParse(buffer.ToString(), out var clsid) ? clsid : null;
    }

    public static ShellPreview Open(string path, Guid clsid, IntPtr hwnd, Rectangle bounds, Color back, Color text)
    {
        var preview = new ShellPreview();
        try
        {
            var instance = Activate(clsid);
            preview._handler = instance;
            preview.Initialize(path);

            // colores oscuros, si el visor los admite
            if (instance is IPreviewHandlerVisuals visuals)
            {
                try
                {
                    visuals.SetBackgroundColor((uint)ColorTranslator.ToWin32(back));
                    visuals.SetTextColor((uint)ColorTranslator.ToWin32(text));
                }
                catch (Exception)
                {
                    // es solo estético
                }
            }

            var handler = (IPreviewHandler)instance;
            var rect = new NativeRect(bounds);
            handler.SetWindow(hwnd, ref rect);
            handler.DoPreview();
            return preview;
        }
        catch
        {
            preview.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Fuera de proceso, como el Explorador. Si Windows no logra arrancar su proceso anfitrión (pasa con algunos
    /// visores de DLL), solo los visores que son parte de Windows se cargan dentro de la app; los de terceros no.
    /// </summary>
    private static object Activate(Guid clsid)
    {
        var iunknown = new Guid("00000000-0000-0000-C000-000000000046");
        int hr = CoCreateInstance(ref clsid, IntPtr.Zero, ClsctxLocalServer, ref iunknown, out var instance);
        if (hr < 0 && IsPartOfWindows(clsid))
            hr = CoCreateInstance(ref clsid, IntPtr.Zero, ClsctxInprocServer, ref iunknown, out instance);
        Marshal.ThrowExceptionForHR(hr);
        return instance;
    }

    private static bool IsPartOfWindows(Guid clsid)
    {
        using var key = Registry.ClassesRoot.OpenSubKey($@"CLSID\{clsid:B}\InProcServer32");
        if (key?.GetValue(null) is not string dll) return false;
        var full = Environment.ExpandEnvironmentVariables(dll.Trim('"'));
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(full).StartsWith(system, StringComparison.OrdinalIgnoreCase);
    }

    private void Initialize(string path)
    {
        // primero por flujo (lo preferido por Windows), si no por ruta
        if (_handler is IInitializeWithStream byStream)
        {
            Marshal.ThrowExceptionForHR(SHCreateStreamOnFileEx(path, StgmRead | StgmShareDenyNone, 0, false, IntPtr.Zero, out _stream));
            byStream.Initialize(_stream!, StgmRead);
        }
        else if (_handler is IInitializeWithFile byFile)
            byFile.Initialize(path, StgmRead);
        else if (_handler is IInitializeWithItem byItem)
        {
            var shellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref shellItem, out var item);
            byItem.Initialize(item, StgmRead);
        }
        else
            throw new NotSupportedException("El visor de Windows no admite este archivo.");
    }

    public void Resize(Rectangle bounds)
    {
        if (_handler is not IPreviewHandler handler) return;
        try
        {
            var rect = new NativeRect(bounds);
            handler.SetRect(ref rect);
        }
        catch (Exception)
        {
            // el proceso del visor puede haber terminado
        }
    }

    public void Dispose()
    {
        if (_handler != null)
        {
            try { (_handler as IPreviewHandler)?.Unload(); }
            catch (Exception) { /* ya estaba descargado */ }
            Marshal.FinalReleaseComObject(_handler);
            _handler = null;
        }
        if (_stream != null)
        {
            Marshal.FinalReleaseComObject(_stream);
            _stream = null;
        }
    }

    // ── interop ────────────────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect(Rectangle r)
    {
        public int Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(uint flags, uint str, string assoc, string extra, StringBuilder output, ref uint length);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(string file, uint mode, uint attributes, [MarshalAs(UnmanagedType.Bool)] bool create, IntPtr template, out IStream? stream);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object item);

    [ComImport, Guid("8895b1c6-b41f-4c1c-a562-0d564250836f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPreviewHandler
    {
        void SetWindow(IntPtr hwnd, ref NativeRect rect);
        void SetRect(ref NativeRect rect);
        void DoPreview();
        void Unload();
        void SetFocus();
        void QueryFocus(out IntPtr hwnd);
        [PreserveSig] uint TranslateAccelerator(IntPtr message);
    }

    [ComImport, Guid("196bf9a5-b346-4ef0-aa1e-5dcdb76768b1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPreviewHandlerVisuals
    {
        void SetBackgroundColor(uint color);
        void SetFont(IntPtr logfont);
        void SetTextColor(uint color);
    }

    [ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithStream
    {
        void Initialize(IStream stream, uint mode);
    }

    [ComImport, Guid("b7d14566-0509-4cce-a71f-0a554233bd9b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithFile
    {
        void Initialize([MarshalAs(UnmanagedType.LPWStr)] string path, uint mode);
    }

    [ComImport, Guid("7f73be3f-fb79-493c-a6c7-7ee14e245841"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithItem
    {
        void Initialize([MarshalAs(UnmanagedType.IUnknown)] object item, uint mode);
    }
}
