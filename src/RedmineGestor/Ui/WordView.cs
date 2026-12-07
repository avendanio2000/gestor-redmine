using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace RedmineGestor.Ui;

/// <summary>
/// El Word real, en vista de impresión, metido dentro de un panel: páginas, zoom y selección son los de Word.
/// Usa un Word propio que arranca la primera vez y queda para las siguientes. Microsoft no ofrece esto como control,
/// así que se hace moviendo su ventana; por eso se es cuidadoso:
/// <list type="bullet">
/// <item>trabaja sobre una copia de solo lectura, sin macros, protegida contra cambios y que nunca guarda;</item>
/// <item>solo oculta su propia ventana: si en este Word se abriera otro documento, ni se lo oculta ni se lo cierra;</item>
/// <item>apenas abre, deja los avisos y las macros como en un Word normal (uno arrancado así trae ambos al revés);</item>
/// <item>mientras la app le da órdenes apaga sus cuadros de diálogo: uno abierto dejaría la app esperando sin fin;</item>
/// <item>su Word queda atado a la app (un "job" de Windows): si la app se cierra de golpe, no queda huérfano. Un Word
/// oculto suelto rompe la vista previa continua, porque el visor de Windows se engancha a él.</item>
/// </list>
/// Se usa desde el hilo de la interfaz.
/// </summary>
internal sealed class WordView : Control
{
    private const int GwlStyle = -16, WsChild = 0x40000000, WsCaption = 0x00C00000, WsThickFrame = 0x00040000, WsPopup = unchecked((int)0x80000000);
    private const int PrintView = 3, BestFit = 2, DisableMacros = 3, MacrosByUserSettings = 2, AllAlerts = -1, NoAlerts = 0, StopAtEnd = 0;
    private const int Unprotected = -1, AllowOnlyReading = 3, GoToPage = 1, GoToAbsolute = 1, StatisticPages = 2, PageNumber = 3;

    private dynamic? _word;
    private dynamic? _document;
    private IntPtr _window;
    private int _style;
    private Placement _placement;

    // el proceso del Word propio y el "job" que lo cierra si la app desaparece
    private Process? _process;
    private IntPtr _job;

    // lectura en voz alta: desde dónde se busca la próxima palabra y la marca que se dibuja encima
    private int _cursor;
    private int _end;           // final del documento
    private string _span = "";  // texto del tramo que se está leyendo, un carácter por posición del documento
    private int _spanStart;
    private MarkOverlay? _overlay;
    private bool _marking;
    private int _page = 1;
    private int _fittedZoom; // el que dejó "ajustar al ancho": si sigue igual, se reajusta al cambiar el tamaño

    // panel de otra ventana (la de lectura) donde se está mostrando, y el zoom que tenía antes de ir
    private Control? _lent;
    private int _homeZoom;
    private bool _homeFitted;
    private int _shownAt = -1; // desplazamiento en que quedó la última página pedida
    private int _total;        // páginas del documento (contarlas hace trabajar a Word: una sola vez)
    private bool _opening;     // recién ahí se muestra el "Abriendo con Word…"

    private Control Surface => _lent ?? this;


    public WordView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Control;
    }

    /// <summary>true si hay un documento a la vista (y Word sigue vivo).</summary>
    public bool HasDocument => _document != null && _window != IntPtr.Zero && IsWindow(_window);

    /// <summary>Lo que se lee en el panel mientras Word abre el documento.</summary>
    public const string OpeningText = "Abriendo con Word…";

    /// <summary>
    /// Muestra el documento. Bloquea mientras Word lo abre (la primera vez incluye arrancarlo);
    /// <paramref name="onScreen"/> avisa cuando su ventana ya está a la vista.
    /// </summary>
    public void Open(string copy, Action? onScreen = null)
    {
        CloseDocument();
        _opening = true;
        Invalidate();
        Update(); // deja a la vista el "Abriendo con Word…"
        using var splash = new CancellationTokenSource();
        EnsureWord(splash.Token);
        dynamic word = _word!;

        try
        {
            word.DisplayAlerts = NoAlerts;
            word.AutomationSecurity = DisableMacros; // el documento viene de Redmine: no se ejecuta nada de él
            // (archivo, confirmar conversión, solo lectura, agregar a recientes, contraseña): con una contraseña
            // cualquiera, un documento protegido da error en vez de esperar un diálogo que no se ve
            _document = word.Documents.Open(copy, false, true, false, "-");
        }
        finally
        {
            // el nuestro se cierra indicando "sin guardar"; esto protege cualquier otro que caiga en este Word
            word.DisplayAlerts = AllAlerts;
            word.AutomationSecurity = MacrosByUserSettings;
        }

        Lock();
        _page = 1;
        dynamic view = _document.ActiveWindow;
        _window = new IntPtr((int)view.Hwnd);
        _placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        GetWindowPlacement(_window, ref _placement); // para devolverle su tamaño antes de soltarla

        // la ventana pasa a ser parte del panel estando oculta, así no se la ve suelta en la pantalla
        _style = GetWindowLong(_window, GwlStyle);
        SetWindowLong(_window, GwlStyle, (_style & ~(WsCaption | WsThickFrame | WsPopup)) | WsChild);
        SetParent(_window, Handle);
        Fit();
        word.Visible = true;
        ShowWindow(_window, 5);
        splash.Cancel();
        _opening = false; // desde acá, lo que se vea detrás de Word (al ocultarlo o cerrarlo) queda liso
        onScreen?.Invoke();
        view.View.Type = PrintView;
        Fit();
        view.View.Zoom.PageFit = BestFit;
        Fit();
        _fittedZoom = (int)view.View.Zoom.Percentage;
    }

    /// <summary>
    /// Solo lectura de verdad: abrir "de solo lectura" en Word igual deja escribir en pantalla. Con la protección no
    /// se puede cambiar nada y no aparecen los controles de edición (tampoco los subrayados del corrector).
    /// </summary>
    private void Lock()
    {
        try
        {
            _document!.ShowSpellingErrors = false;
            _document.ShowGrammaticalErrors = false;
            if ((int)_document.ProtectionType != Unprotected) return; // ya venía protegido: se respeta
            _document.Protect(AllowOnlyReading, false, "gr-" + Guid.NewGuid().ToString("N")[..12]); // clave descartable
        }
        catch (COMException)
        {
            // un formato que no admite protección: queda como lo abre Word, y de todos modos nunca se guarda
        }
    }

    // ── pasar páginas ──────────────────────────────────────────────────────

    /// <summary>Va a la página anterior (-1) o siguiente (+1) de la que se está viendo y devuelve en cuál quedó.</summary>
    public (int Page, int Total) GoPage(int step) => HasDocument ? ShowPage(CurrentPage() + step) : (0, 0);

    /// <summary>La página que se está viendo (la última conocida si no se puede saber).</summary>
    public int CurrentPage()
    {
        if (!HasDocument || _marking) return _page; // en medio de otra orden a Word no se le pregunta
        try
        {
            dynamic window = _document!.ActiveWindow;
            // si no se movió desde que se pidió una página, es esa (la última no siempre llega arriba)
            if ((int)window.VerticalPercentScrolled == _shownAt) return _page;
            _shownAt = -1;
            int seen = PageInView(window);
            if (seen > 0) _page = seen;
        }
        catch (COMException) { /* Word ocupado (por ejemplo, arrastrando su barra) */ }
        return _page;
    }

    /// <summary>Cuántas páginas tiene el documento (0 si no se puede saber).</summary>
    public int PageCount
    {
        get
        {
            if (!HasDocument) return 0;
            try { return _total > 0 ? _total : _total = (int)_document!.ComputeStatistics(StatisticPages); }
            catch (COMException) { return 0; }
        }
    }

    /// <summary>Lleva la vista al comienzo de esa página y devuelve en cuál quedó.</summary>
    public (int Page, int Total) ShowPage(int page)
    {
        if (!HasDocument) return (0, 0);
        try
        {
            _word!.DisplayAlerts = NoAlerts;
            dynamic document = _document!, window = document.ActiveWindow;
            int total = PageCount;
            _page = Math.Clamp(page, 1, Math.Max(1, total));

            dynamic target = document.GoTo(GoToPage, GoToAbsolute, _page);
            // viniendo desde abajo, Word deja el destino arriba; alcanza con bajar hasta la hoja siguiente (ir hasta
            // el final hace que Word recorra todo el documento)
            window.ScrollIntoView(_page < total ? document.GoTo(GoToPage, GoToAbsolute, _page + 1)
                : document.Range(document.Content.End - 1, document.Content.End - 1), true);
            window.ScrollIntoView(target, true);
            // y se termina de acomodar para que se vea el comienzo de la hoja
            for (int i = 0; i < 24 && OffsetOf(window, target) > Theme.S(100); i++) window.SmallScroll(1);
            _shownAt = (int)window.VerticalPercentScrolled;
            return (_page, total);
        }
        catch (COMException)
        {
            return (0, 0);
        }
        finally
        {
            if (_word != null) _word.DisplayAlerts = AllAlerts;
        }
    }

    private int OffsetOf(dynamic window, dynamic range)
    {
        int left = 0, top = 0, width = 0, height = 0;
        try { window.GetPoint(ref left, ref top, ref width, ref height, range); }
        catch (COMException) { return 0; }
        return top - Surface.PointToScreen(Point.Empty).Y;
    }

    /// <summary>Página que ocupa la parte de arriba de la vista (0 si no se puede saber).</summary>
    private int PageInView(dynamic window)
    {
        foreach (var fraction in new[] { 3, 2, 4 })
        {
            try
            {
                var point = Surface.PointToScreen(new Point(Surface.ClientSize.Width / 2, Surface.ClientSize.Height / fraction));
                dynamic hit = window.RangeFromPoint(point.X, point.Y);
                if (hit == null) continue;
                try { return (int)hit.Information[PageNumber]; }
                catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {
                    return (int)hit.Anchor.Information[PageNumber]; // debajo del punto había una imagen
                }
            }
            catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                // en ese punto no hay texto: se prueba más arriba o abajo
            }
        }
        return 0;
    }

    /// <summary>Habla con Word sin que pueda abrir cuadros (por ejemplo, "¿seguir buscando desde el principio?").</summary>
    private void Quietly(Action action)
    {
        if (_word == null) return;
        _word.DisplayAlerts = NoAlerts;
        try { action(); }
        finally { _word.DisplayAlerts = AllAlerts; }
    }

    private void EnsureWord(CancellationToken hideSplash)
    {
        if (_word != null)
        {
            try { _ = (int)_word.Documents.Count; return; }
            catch (COMException) { _word = null; } // lo cerraron: se arranca otro
        }
        ReleaseJob();
        HideSplash(hideSplash);
        var type = Type.GetTypeFromProgID("Word.Application") ?? throw new InvalidOperationException("Word no está instalado.");
        var before = Process.GetProcessesByName("WINWORD").Select(p => p.Id).ToHashSet();
        dynamic word = Activator.CreateInstance(type)!;
        // solo se usa un Word nuevo: si entregaran uno en uso, no se lo toca
        if ((bool)word.Visible || (int)word.Documents.Count > 0)
            throw new InvalidOperationException("Windows entregó un Word que ya estaba en uso.");
        _word = word;
        var started = Process.GetProcessesByName("WINWORD").Where(p => !before.Contains(p.Id)).ToList();
        if (started.Count == 1)
        {
            _process = started[0];
            _job = KillOnCloseJob(_process);
        }
    }

    /// <summary>
    /// Acomoda la ventana de Word para que en el panel se vea la zona del documento: lo que sobre alrededor (título,
    /// cinta, barra de estado) queda recortado, sin cambiar ninguna preferencia de Word.
    /// </summary>
    private void Fit()
    {
        if (_window == IntPtr.Zero || !IsWindow(_window)) return;
        int width = Surface.ClientSize.Width, height = Surface.ClientSize.Height;
        for (int pass = 0; pass < 2; pass++)
        {
            var body = Find(_window, "_WwB");
            if (body == IntPtr.Zero)
            {
                MoveWindow(_window, 0, 0, width, height, true);
                continue;
            }
            GetWindowRect(_window, out var all);
            GetWindowRect(body, out var document);
            int left = document.Left - all.Left, top = document.Top - all.Top, right = all.Right - document.Right, bottom = all.Bottom - document.Bottom;
            MoveWindow(_window, -left, -top, width + left + right, height + top + bottom, true);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_lent == null) Rearrange();
    }

    private void Rearrange()
    {
        Unmark();
        Fit();
        Refit();
    }

    /// <summary>Vuelve a ajustar la hoja al ancho, salvo que el usuario haya elegido otro zoom.</summary>
    private void Refit()
    {
        if (!HasDocument || _fittedZoom == 0) return;
        try
        {
            dynamic zoom = _document!.ActiveWindow.View.Zoom;
            if ((int)zoom.Percentage != _fittedZoom) return;
            zoom.PageFit = BestFit;
            _fittedZoom = (int)zoom.Percentage;
        }
        catch (COMException) { /* Word ocupado: queda el zoom que tenía */ }
    }

    // ── ventana de lectura ─────────────────────────────────────────────────

    /// <summary>
    /// Muestra el mismo documento en un panel de otra ventana, ajustado a su ancho y en la página que se estaba
    /// viendo. No se abre otro Word: se muda su ventana, y vuelve con <see cref="Return"/>.
    /// </summary>
    public void Lend(Control surface)
    {
        if (!HasDocument || _lent != null) return;
        int page = CurrentPage();
        DropMark();
        _homeZoom = ZoomPercent;
        _homeFitted = _homeZoom == _fittedZoom;
        _lent = surface;
        surface.Resize += OnSurfaceResize;
        surface.HandleDestroyed += OnSurfaceDestroyed;
        SetParent(_window, surface.Handle);
        Invalidate();
        Fit();
        FitWidth();
        ShowPage(page);
    }

    /// <summary>Trae el documento de vuelta a la vista previa, en la página donde quedó la lectura.</summary>
    public void Return()
    {
        if (_lent == null) return;
        int page = CurrentPage();
        DropMark();
        Detach();
        if (!HasDocument) return;
        SetParent(_window, Handle);
        Fit();
        if (_homeFitted) FitWidth();
        else SetZoom(_homeZoom);
        ShowPage(page);
        Invalidate();
    }

    private void Detach()
    {
        if (_lent == null) return;
        _lent.Resize -= OnSurfaceResize;
        _lent.HandleDestroyed -= OnSurfaceDestroyed;
        _lent = null;
    }

    private void OnSurfaceResize(object? sender, EventArgs e) => Rearrange();

    // si la otra ventana desapareciera sin avisar, la de Word no se tiene que destruir con ella
    private void OnSurfaceDestroyed(object? sender, EventArgs e) => Return();

    /// <summary>Miniatura de una página, tal como la dibuja Word; null si en este momento no se puede.</summary>
    public Image? PageImage(int page, int width)
    {
        if (!HasDocument || _marking) return null;
        _marking = true; // mientras Word dibuja no se le pide otra cosa
        try
        {
            byte[]? picture = null;
            Quietly(() => picture = (byte[])_document!.ActiveWindow.Panes.Item(1).Pages.Item(page).EnhMetaFileBits);
            if (picture == null) return null;
            using var drawing = new Metafile(new MemoryStream(picture));
            // se dibuja grande y se reduce: directo en chico, la letra sale despareja
            using var large = ReaderView.Shrink(drawing, width * 4);
            return ReaderView.Shrink(large, width);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or ExternalException)
        {
            return null;
        }
        finally { _marking = false; }
    }

    /// <summary>Zoom actual en porcentaje (0 si no se puede saber).</summary>
    public int ZoomPercent
    {
        get
        {
            if (!HasDocument) return 0;
            try { return (int)_document!.ActiveWindow.View.Zoom.Percentage; }
            catch (COMException) { return 0; }
        }
    }

    /// <summary>Ajusta la hoja al ancho disponible.</summary>
    public void FitWidth()
    {
        if (!HasDocument) return;
        try
        {
            Unmark();
            dynamic zoom = _document!.ActiveWindow.View.Zoom;
            zoom.PageFit = BestFit;
            _fittedZoom = (int)zoom.Percentage;
            Fit();
        }
        catch (COMException) { /* Word ocupado: queda el zoom que tenía */ }
    }

    /// <summary>Fija el zoom, entre 40 % y 300 %.</summary>
    public void SetZoom(int percent)
    {
        if (!HasDocument || percent <= 0) return;
        try
        {
            Unmark();
            _document!.ActiveWindow.View.Zoom.Percentage = Math.Clamp(percent, 40, 300);
            Fit(); // al aparecer o irse una barra de desplazamiento cambia el recorte
        }
        catch (COMException) { /* Word ocupado */ }
    }

    /// <summary>
    /// Mientras se arrastra un divisor se oculta la ventana de Word: es de otro programa y, si el mouse pasa por
    /// encima, el arrastre se traba.
    /// </summary>
    public void Suspend()
    {
        Unmark();
        if (HasDocument) ShowWindow(_window, 0);
    }

    public void Resume()
    {
        if (!HasDocument) return;
        ShowWindow(_window, 5);
        Fit();
        Refit();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        if (_lent != null || !_opening) return; // prestado a la ventana de lectura (en su lugar se ve una foto)
        TextRenderer.DrawText(e.Graphics, OpeningText, Theme.UiFont, ClientRectangle, Theme.TextDim,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    // ── lectura en voz alta ────────────────────────────────────────────────

    /// <summary>
    /// Lo seleccionado en el documento o, si no hay selección, todo (en la ventana de lectura, desde la página que se
    /// está viendo); y prepara el marcado desde ahí. What describe qué es.
    /// </summary>
    public (string Text, string What) TextToRead()
    {
        if (!HasDocument) return ("", "");
        dynamic selected = _document!.ActiveWindow.Selection;
        string text = (string?)selected.Text ?? "", what = "la selección";
        if ((int)selected.End - (int)selected.Start > 1) _cursor = (int)selected.Start;
        else
        {
            int page = _lent == null ? 1 : CurrentPage();
            _cursor = page > 1 ? (int)_document.GoTo(GoToPage, GoToAbsolute, page).Start : 0;
            text = (string?)_document.Range(_cursor, _document.Content.End).Text ?? "";
            what = page > 1 ? $"desde la página {page}" : "el documento";
        }
        _end = (int)_document.Content.End;
        _span = "";
        // marcas internas de Word: fin de celda (\a), saltos de línea (\v) y de página (\f)
        text = text.Replace("\r\a", "\n").Replace('\a', ' ').Replace('\r', '\n').Replace('\v', '\n').Replace('\f', '\n');
        // Word entrega cada imagen como una "/" suelta: no se lee
        text = Regex.Replace(text, @"(?<!\S)/(?!\S)", " ");
        return (text, what);
    }

    /// <summary>
    /// Marca la próxima aparición de esa palabra con un recuadro translúcido que dibuja la app encima de Word: no toca
    /// el documento ni su protección. (El resaltado de búsqueda de Word abre un cuadro en cada palabra, y pintarla
    /// de verdad obliga a desproteger y hace parpadear el renglón.)
    /// </summary>
    public void Mark(string word)
    {
        // sin los signos de las puntas: una "/" (así viene una imagen) se buscaría más adelante y el marcado saltaría
        int first = 0, last = word.Length - 1;
        while (first <= last && !char.IsLetterOrDigit(word[first])) first++;
        while (last >= first && !char.IsLetterOrDigit(word[last])) last--;
        word = word[first..(last + 1)];
        // las llamadas a Word dejan pasar mensajes de Windows: no se encima una marca con otra
        if (_marking || !HasDocument || word.Length is 0 or > 200) return;
        _marking = true;
        try
        {
            dynamic? range = Locate(word);
            if (range is null) return;
            _cursor = range.End;
            if (!Surface.Visible) { Unmark(); return; }

            dynamic window = _document!.ActiveWindow;
            // desplazar solo si quedó fuera de la vista, para que la página no se mueva con cada palabra
            Rectangle at = ScreenRect(window, range);
            var view = Surface.RectangleToScreen(Surface.ClientRectangle);
            if (at.IsEmpty || at.Top < view.Top + Theme.S(10) || at.Bottom > view.Bottom - Theme.S(60))
            {
                window.ScrollIntoView(range);
                at = ScreenRect(window, range);
            }
            if (at.IsEmpty || !view.Contains(at)) { Unmark(); return; }

            _overlay ??= new MarkOverlay();
            _overlay.ShowAt(Rectangle.Inflate(at, Theme.S(2), 0), Surface.FindForm());
        }
        catch (COMException)
        {
            // Word no dio la posición: la lectura sigue igual
        }
        finally { _marking = false; }
    }

    /// <summary>
    /// La próxima aparición de esa palabra. Se calcula sobre el texto de un tramo del documento en vez de usar el
    /// buscador de Word, que en cada búsqueda pone un instante el puntero de espera. El buscador queda para cuando no
    /// se puede calcular (campos, o la palabra está más lejos).
    /// </summary>
    private dynamic? Locate(string word)
    {
        int at = IndexInSpan(word);
        if (at < 0)
        {
            LoadSpan();
            at = IndexInSpan(word);
        }
        if (at >= 0)
        {
            dynamic direct = _document!.Range(at, at + word.Length);
            if ((string?)direct.Text == word) return direct;
        }

        dynamic range = _document!.Range(_cursor, _end);
        dynamic find = range.Find;
        bool found = false;
        Quietly(() =>
        {
            find.ClearFormatting();
            found = (bool)find.Execute(word.Replace("^", "^^"), true, false, false, false, false, true, StopAtEnd);
        });
        _span = "";
        return found ? range : null;
    }

    private int IndexInSpan(string word)
    {
        int from = _cursor - _spanStart;
        if (from < 0 || from >= _span.Length) return -1;
        int index = _span.IndexOf(word, from, StringComparison.Ordinal);
        return index < 0 ? -1 : _spanStart + index;
    }

    // el tramo solo sirve si cada carácter de su texto es una posición del documento
    private void LoadSpan()
    {
        _span = "";
        _spanStart = _cursor;
        foreach (int size in new[] { 1500, 300, 60 })
        {
            int stop = Math.Min(_cursor + size, _end);
            if (stop <= _cursor) return;
            string text = ((string?)_document!.Range(_cursor, stop).Text ?? "").Replace("\r\a", "\a"); // el fin de celda ocupa una
            if (text.Length != stop - _cursor) continue; // hay algo oculto en el medio: se prueba con menos
            _span = text;
            return;
        }
    }

    /// <summary>Dónde se ve ese texto en la pantalla (vacío si no se está viendo).</summary>
    private static Rectangle ScreenRect(dynamic window, dynamic range)
    {
        int left = 0, top = 0, width = 0, height = 0;
        try { window.GetPoint(ref left, ref top, ref width, ref height, range); }
        catch (COMException) { return Rectangle.Empty; }
        return width > 0 && height > 0 ? new Rectangle(left, top, width, height) : Rectangle.Empty;
    }

    public void Unmark()
    {
        _overlay?.Hide();
    }

    // la marca pertenece a la ventana donde se la usó; al cambiar de ventana se hace otra
    private void DropMark()
    {
        _overlay?.Dispose();
        _overlay = null;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible && _lent == null) Unmark(); // al cambiar de pestaña la marca no debe quedar flotando
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _overlay?.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Recuadro translúcido que no recibe clics ni toma el foco.</summary>
    private sealed class MarkOverlay : Form
    {
        private const int ClickThrough = 0x20, ToolWindow = 0x80, NoActivate = 0x8000000;

        public MarkOverlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            MinimumSize = new Size(1, 1);
            BackColor = Color.FromArgb(0, 220, 255);
            Opacity = 0.38;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= ClickThrough | ToolWindow | NoActivate;
                return p;
            }
        }

        public void ShowAt(Rectangle bounds, Form? owner)
        {
            if (owner != null && Owner != owner) Owner = owner; // sigue a la ventana de la app
            Bounds = bounds;
            if (!Visible) Show();
            Bounds = bounds;
        }
    }

    // ── cierre ─────────────────────────────────────────────────────────────

    /// <summary>Cierra el documento a la vista; Word queda listo para el siguiente.</summary>
    public void CloseDocument()
    {
        _shownAt = -1;
        _total = 0;
        DropMark();
        Detach();
        try
        {
            if (_window != IntPtr.Zero && IsWindow(_window))
            {
                ShowWindow(_window, 0); // solo la propia: puede haber ventanas de otros documentos
                SetParent(_window, IntPtr.Zero);
                SetWindowLong(_window, GwlStyle, _style);
                _placement.Show = 0; // devuelve el tamaño sin mostrarla
                SetWindowPlacement(_window, ref _placement);
            }
            if (_document != null)
            {
                Quietly(() => _document.Close(false));
                Marshal.FinalReleaseComObject(_document);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException)
        {
            _word = null; // Word se cerró o dejó de responder: la próxima vez se arranca otro
        }
        _window = IntPtr.Zero;
        _document = null;
    }

    /// <summary>Cierra el documento y también el Word propio, salvo que tenga otros documentos abiertos.</summary>
    public void Shutdown()
    {
        CloseDocument();
        if (_word == null) return;
        try
        {
            if ((int)_word.Documents.Count == 0)
            {
                _word.DisplayAlerts = NoAlerts; // al salir Word podría preguntar por lo que quedó en el portapapeles
                _word.Quit(false);
            }
            else
            {
                _word.Visible = true; // queda para quien abrió esos documentos
                ReleaseJob(keepRunning: true);
            }
            Marshal.FinalReleaseComObject(_word);
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException) { /* ya no estaba */ }
        _word = null;
        GC.Collect(); // suelta las referencias intermedias, que si no mantienen vivo a Word
        GC.WaitForPendingFinalizers();
    }

    /// <summary>
    /// Cierra el Word propio y espera a que desaparezca. Hace falta antes de usar el visor continuo de Windows, que si
    /// encuentra este Word se engancha a él y falla.
    /// </summary>
    public async Task ShutdownAsync()
    {
        var process = _process;
        Shutdown();
        if (process != null && _job != IntPtr.Zero)
        {
            await Task.Run(() => process.WaitForExit(2000)); // ya se le pidió salir y no tiene documentos
            ReleaseJob(); // si no se fue solo, cerrar el job lo termina
            await Task.Run(() => process.WaitForExit(3000));
        }
    }

    /// <summary>Crea un job que termina ese proceso cuando se cierra (o cuando la app deja de existir).</summary>
    internal static IntPtr KillOnCloseJob(Process process)
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return IntPtr.Zero;
        var limits = new JobLimits { Flags = KillOnJobClose };
        try
        {
            if (SetInformationJobObject(job, ExtendedLimits, ref limits, Marshal.SizeOf<JobLimits>()) && AssignProcessToJobObject(job, process.Handle)) return job;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { /* sin job: se cierra solo al salir */ }
        CloseHandle(job);
        return IntPtr.Zero;
    }

    /// <summary>Suelta un job de <see cref="KillOnCloseJob"/> (si su proceso sigue vivo, lo termina).</summary>
    internal static void CloseJob(IntPtr job)
    {
        if (job != IntPtr.Zero) CloseHandle(job);
    }

    private void ReleaseJob(bool keepRunning = false)
    {
        if (_job == IntPtr.Zero) return;
        if (keepRunning)
        {
            var limits = new JobLimits();
            SetInformationJobObject(_job, ExtendedLimits, ref limits, Marshal.SizeOf<JobLimits>());
        }
        CloseHandle(_job);
        _job = IntPtr.Zero;
        _process = null;
    }
    protected override void OnHandleDestroyed(EventArgs e)
    {
        CloseDocument(); // antes de que se destruya el panel que la contiene
        base.OnHandleDestroyed(e);
    }

    /// <summary>Oculta el cartel de inicio del Word nuevo (solo el de los procesos que no existían antes).</summary>
    private static void HideSplash(CancellationToken stop)
    {
        var before = Process.GetProcessesByName("WINWORD").Select(p => p.Id).ToHashSet();
        new Thread(() =>
        {
            var clock = Stopwatch.StartNew();
            while (!stop.IsCancellationRequested && clock.Elapsed.TotalSeconds < 30)
            {
                var mine = Process.GetProcessesByName("WINWORD").Where(p => !before.Contains(p.Id)).Select(p => (uint)p.Id).ToHashSet();
                if (mine.Count > 0)
                    EnumWindows((h, _) =>
                    {
                        GetWindowThreadProcessId(h, out var process);
                        if (mine.Contains(process) && ClassOf(h).Contains("Splash", StringComparison.OrdinalIgnoreCase)) ShowWindow(h, 0);
                        return true;
                    }, IntPtr.Zero);
                Thread.Sleep(10);
            }
        }) { IsBackground = true }.Start();
    }

    // ── Windows ────────────────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Placement { public int Length, Flags, Show; public Point Min, Max; public NativeRect Normal; }

    private delegate bool EnumProc(IntPtr h, IntPtr l);

    private const int ExtendedLimits = 9;
    private const uint KillOnJobClose = 0x2000;

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION; solo se usan las banderas
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public UIntPtr MinimumSet, MaximumSet;
        public uint ActiveProcesses;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr security, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref JobLimits limits, int length);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr h, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int command);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out NativeRect r);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr h, ref Placement p);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr h, ref Placement p);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder name, int max);

    private static string ClassOf(IntPtr h)
    {
        var name = new StringBuilder(64);
        GetClassName(h, name, 64);
        return name.ToString();
    }

    private static IntPtr Find(IntPtr root, string className)
    {
        var found = IntPtr.Zero;
        EnumChildWindows(root, (h, _) =>
        {
            if (ClassOf(h) != className) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
