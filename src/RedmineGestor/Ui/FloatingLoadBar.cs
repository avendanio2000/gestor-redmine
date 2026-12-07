using System.Runtime.InteropServices;

namespace RedmineGestor.Ui;

/// <summary>
/// La barrita de carga para las esperas que traban la ventana (abrir Word): va en una ventanita suelta con su propio
/// hilo, así se sigue moviendo mientras la app está esperando. Se quita con Dispose.
/// </summary>
internal sealed class FloatingLoadBar : IDisposable
{
    private Form? _window;

    public FloatingLoadBar(Rectangle onScreen, Color surface)
    {
        var ready = new ManualResetEventSlim();
        Form? created = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var window = new Window(onScreen);
                window.Controls.Add(new LoadBar { Dock = DockStyle.Fill, Surface = surface, Thickness = LoadBar.WaitThickness });
                _ = window.Handle;
                created = window;
                ready.Set();
                Application.Run(window);
            }
            catch (Exception)
            {
                ready.Set(); // es un adorno: si falla, queda solo el mensaje
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait(1000);
        _window = created;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _window, null) is not { } window) return;
        try { window.BeginInvoke(window.Close); }
        catch (InvalidOperationException) { /* ya se cerró */ }
    }

    /// <summary>Sin borde, sin foco y arriba de todo; se esconde si se pasa a otro programa.</summary>
    private sealed class Window : Form
    {
        private const int TopMostStyle = 0x8, ToolWindow = 0x80, NoActivate = 0x8000000;

        private readonly System.Windows.Forms.Timer _front = new() { Interval = 150 };
        private readonly Rectangle _place;

        public Window(Rectangle place)
        {
            _place = place;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            MinimumSize = new Size(1, 1);
            Bounds = place;
            _front.Tick += (_, _) =>
            {
                var front = GetForegroundWindow();
                if (front == IntPtr.Zero) return;
                _ = GetWindowThreadProcessId(front, out uint process);
                Visible = process == Environment.ProcessId;
            };
            _front.Start();
        }

        protected override bool ShowWithoutActivation => true;

        // al crearla Windows le impone un alto mínimo, y en otro monitor la reescala: se le repite su medida
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = _place;
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            Bounds = _place;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= TopMostStyle | ToolWindow | NoActivate;
                return p;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _front.Dispose();
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    }
}
