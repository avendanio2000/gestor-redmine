using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RedmineGestor.Ui;

/// <summary>
/// Convierte planillas y presentaciones a PDF con el Excel o el PowerPoint instalados, para verlas por páginas con
/// el visor propio (miniaturas, zoom, lectura y ventana grande). El archivo viene de Redmine: se abre de solo lectura,
/// sin macros ni actualización de vínculos, y no se guarda nunca.
/// </summary>
internal static class OfficeExport
{
    /// <summary>Hasta cuántas páginas o diapositivas se convierten y muestran.</summary>
    public const int MaxPages = 40;

    private static readonly string[] Sheets = { ".xlsx", ".xls", ".xlsm", ".xlsb", ".ods" };
    private static readonly string[] Slides = { ".pptx", ".ppt", ".pptm", ".ppsx", ".pps", ".odp" };
    // los formatos nuevos son un zip; si no lo es, está cifrado con contraseña (o dañado)
    private static readonly string[] Zipped = { ".xlsx", ".xlsm", ".xlsb", ".pptx", ".pptm", ".ppsx", ".ods", ".odp" };

    private static readonly SemaphoreSlim One = new(1, 1); // de a una conversión por vez

    public static bool Supports(string extension) => IsSheet(extension) || Slides.Contains(extension.ToLowerInvariant());

    private static bool IsSheet(string extension) => Sheets.Contains(extension.ToLowerInvariant());

    public static string Program(string extension) => IsSheet(extension) ? "Excel" : "PowerPoint";

    /// <summary>Genera el PDF. No traba la ventana: Office trabaja en un hilo aparte.</summary>
    public static async Task ToPdfAsync(string source, string pdf)
    {
        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (Zipped.Contains(extension) && !IsZip(source))
            throw new InvalidOperationException("El archivo está protegido con contraseña o dañado. Usá Abrir.");

        await One.WaitAsync();
        try
        {
            var done = new TaskCompletionSource();
            Process? started = null; // el Office que arrancó esta conversión, si fue uno propio
            var thread = new Thread(() =>
            {
                try
                {
                    if (IsSheet(extension)) FromExcel(source, pdf, p => started = p);
                    else FromPowerPoint(source, pdf);
                    done.SetResult();
                }
                catch (Exception ex) { done.SetException(ex); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            if (await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(90))) != done.Task)
            {
                try { started?.Kill(); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { /* ya no está */ }
                throw new TimeoutException($"{Program(extension)} no terminó de convertir el archivo. Puede estar esperando una respuesta: usá Abrir.");
            }
            await done.Task;
            if (!File.Exists(pdf)) throw new InvalidOperationException($"{Program(extension)} no generó las páginas.");
        }
        finally { One.Release(); }
    }

    private static bool IsZip(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return file.ReadByte() == 'P' && file.ReadByte() == 'K';
    }

    private static object Create(string progId, string name)
        => Activator.CreateInstance(Type.GetTypeFromProgID(progId) ?? throw new InvalidOperationException($"{name} no está instalado."))!;

    private static void FromExcel(string source, string pdf, Action<Process> started)
    {
        const int ForceDisableMacros = 3, TypePdf = 0, StandardQuality = 0, Landscape = 2;
        dynamic excel = Create("Excel.Application", "Excel"); // arranca un Excel nuevo, aparte del que se esté usando
        IntPtr job = IntPtr.Zero;
        dynamic? book = null;
        bool own = false;
        try
        {
            if ((bool)excel.Visible || (int)excel.Workbooks.Count > 0)
                throw new InvalidOperationException("Windows entregó un Excel que ya estaba en uso.");
            own = true;
            GetWindowThreadProcessId(new IntPtr((int)excel.Hwnd), out var id);
            var process = Process.GetProcessById((int)id);
            started(process);
            job = WordView.KillOnCloseJob(process); // si la app se cierra de golpe, no queda un Excel oculto

            excel.DisplayAlerts = false;
            excel.AutomationSecurity = ForceDisableMacros;
            excel.EnableEvents = false;
            excel.ScreenUpdating = false;
            // (archivo, no actualizar vínculos, solo lectura, formato, contraseña, contraseña de escritura, sin sugerir):
            // con una contraseña cualquiera, un libro protegido da error en vez de esperar un diálogo que no se ve
            book = excel.Workbooks.Open(source, 0, true, Type.Missing, "-", "-", true);

            // cada hoja, apaisada y a lo ancho de una página (solo en memoria: no se guarda)
            foreach (dynamic sheet in book!.Worksheets)
            {
                try
                {
                    dynamic setup = sheet.PageSetup;
                    try { setup.Orientation = Landscape; }
                    catch (COMException) { /* sin impresora instalada Excel no deja cambiarla: queda como estaba */ }
                    setup.Zoom = false;
                    setup.FitToPagesWide = 1;
                    setup.FitToPagesTall = false;
                }
                catch (COMException) { /* hoja protegida: queda como está configurada */ }
            }
            book.ExportAsFixedFormat(TypePdf, pdf, StandardQuality, false, false, 1, MaxPages, false);
        }
        finally
        {
            try
            {
                book?.Close(false);
                if (own) excel.Quit();
            }
            catch (COMException) { /* ya no responde: lo termina el job */ }
            Marshal.FinalReleaseComObject(excel);
            GC.Collect(); // suelta las referencias intermedias, que si no mantienen vivo a Excel
            GC.WaitForPendingFinalizers();
            WordView.CloseJob(job);
        }
    }

    private static void FromPowerPoint(string source, string pdf)
    {
        const int ForceDisableMacros = 3, NoAlerts = 1, SaveAsPdf = 32, True = -1, False = 0;
        // PowerPoint admite una sola instancia: si está abierto, se usa ese sin tocar sus presentaciones
        bool running = Process.GetProcessesByName("POWERPNT").Length > 0;
        dynamic app = Create("PowerPoint.Application", "PowerPoint");
        dynamic? presentation = null;
        object? security = null, alerts = null;
        try
        {
            security = (int)app.AutomationSecurity;
            alerts = (int)app.DisplayAlerts;
            app.AutomationSecurity = ForceDisableMacros;
            app.DisplayAlerts = NoAlerts;
            // "::-::" da una contraseña cualquiera (un archivo protegido falla en vez de preguntar); sin ventana
            presentation = app.Presentations.Open(source + "::-::", True, False, False);
            presentation!.SaveAs(pdf, SaveAsPdf);
        }
        finally
        {
            try
            {
                presentation?.Close();
                if (alerts != null) app.DisplayAlerts = (int)alerts;
                if (security != null) app.AutomationSecurity = (int)security;
                // solo se cierra si lo arrancó esta conversión y no quedó nada abierto
                if (!running && (int)app.Presentations.Count == 0) app.Quit();
            }
            catch (COMException) { /* lo cerraron mientras tanto */ }
            Marshal.FinalReleaseComObject(app);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint process);
}
