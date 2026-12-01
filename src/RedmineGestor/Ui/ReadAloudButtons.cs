using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Botones de la vista previa: leer en voz alta (se convierte en detener mientras lee) y elegir la voz SAPI5.
/// </summary>
internal sealed class ReadAloudButtons : FlowLayoutPanel
{
    private const string Play = "\uE768", StopGlyph = "\uE71A", Gear = "\uE713";

    private readonly PreviewPane _preview;
    private readonly AppConfig _cfg;
    private readonly Speaker _speaker = new();
    private readonly System.Windows.Forms.Timer _watch = new() { Interval = 60 }; // sigue la palabra
    private readonly Font _icons = new("Segoe MDL2 Assets", 10F);
    private readonly Button _play;
    private readonly Button _voices;
    private readonly ToolTip _tip = new();
    private CancellationTokenSource? _cts;

    public event EventHandler<string>? Status;

    /// <summary>Qué texto dado se está leyendo con Speak ("" si ninguno).</summary>
    public string Speaking { get; private set; } = "";

    // dónde marcar la palabra que suena, y qué hacer al terminar
    private Action<int, int>? _highlight;
    private Action? _finished;
    private (int Start, int Length) _word;

    private void Follow(Action<int, int>? highlight, Action? finished)
    {
        _highlight = highlight;
        _finished = finished;
        _word = default;
    }

    public ReadAloudButtons(PreviewPane preview, AppConfig cfg)
    {
        _preview = preview;
        _cfg = cfg;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = false;
        BackColor = Theme.Panel;
        Margin = Padding.Empty;
        _play = IconButton(Play);
        _voices = IconButton(Gear);
        Controls.Add(_play);
        Controls.Add(_voices);
        SetPlaying(false);
        _tip.SetToolTip(_voices, "Elegir la voz");
        _play.Click += async (_, _) => await ToggleAsync();
        _voices.Click += (_, _) => ShowVoices(_voices);
        _watch.Tick += (_, _) =>
        {
            if (!_speaker.Finished)
            {
                if (_highlight != null && _speaker.CurrentWord is { } word && word != _word)
                {
                    _word = word;
                    _highlight(word.Start, word.Length);
                }
                return;
            }
            _watch.Stop();
            SetPlaying(false);
            Status?.Invoke(this, "Lectura terminada");
        };
    }

    private Button IconButton(string glyph)
    {
        var b = DarkControls.Button(glyph);
        b.Font = _icons;
        b.AutoSize = false;
        b.Size = new Size(Theme.S(30), Theme.S(26));
        b.Padding = Padding.Empty;
        b.Margin = new Padding(Theme.S(4), 0, 0, 0);
        return b;
    }

    /// <summary>Agrega, a la izquierda de play, un botón de la vista previa con un ícono de Segoe MDL2.</summary>
    public Button AddButton(string glyph, string tip)
    {
        var b = IconButton(glyph);
        _tip.SetToolTip(b, tip);
        Controls.Add(b);
        Controls.SetChildIndex(b, 0);
        return b;
    }

    /// <summary>Lee un texto dado (por ejemplo el resumen), cortando lo que se estuviera leyendo.</summary>
    public void Speak(string text, string what, Action<int, int>? highlight = null, Action? finished = null)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(text)) { finished?.Invoke(); return; }
        try
        {
            var voice = _speaker.Resolve(_cfg.Voice);
            _speaker.Speak(text, voice);
            SetPlaying(true);
            Follow(highlight, finished);
            Speaking = what;
            _watch.Start();
            Status?.Invoke(this, $"Leyendo {what} con {voice}");
        }
        catch (Exception ex)
        {
            Status?.Invoke(this, "No se pudo leer en voz alta: " + ex.Message);
        }
    }

    private bool Busy => _cts != null || _watch.Enabled;

    /// <summary>true mientras prepara o lee en voz alta.</summary>
    public bool IsReading => Busy;

    private void SetPlaying(bool playing)
    {
        _play.Text = playing ? StopGlyph : Play;
        _tip.SetToolTip(_play, playing ? "Detener la lectura" : "Leer en voz alta (la selección o todo el contenido)");
        if (playing) return;
        Speaking = "";
        var done = _finished;
        Follow(null, null);
        done?.Invoke();
    }

    /// <summary>Lee lo que muestra la vista previa o, si ya está leyendo, se detiene.</summary>
    public async Task ToggleAsync()
    {
        if (Busy)
        {
            Stop();
            Status?.Invoke(this, "Lectura detenida");
            return;
        }
        var cts = new CancellationTokenSource();
        _cts = cts;
        SetPlaying(true);
        try
        {
            Status?.Invoke(this, "Preparando la lectura…");
            var progress = new Progress<string>(s => { if (_cts == cts) Status?.Invoke(this, s); });
            var (text, what) = await _preview.GetReadableTextAsync(progress, cts.Token);
            if (cts.IsCancellationRequested) return;
            if (string.IsNullOrWhiteSpace(text))
            {
                Status?.Invoke(this, "No hay texto para leer en esta vista previa");
                SetPlaying(false);
                return;
            }
            var voice = _speaker.Resolve(_cfg.Voice);
            // el texto se sigue en una franja debajo del documento: dentro del visor no se puede marcar
            var reading = _preview.BeginReading(text);
            Follow(reading.Highlight, reading.Finish);
            _speaker.Speak(reading.Text, voice);
            _watch.Start();
            Status?.Invoke(this, $"Leyendo {what} con {voice}");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            SetPlaying(false);
            Status?.Invoke(this, "No se pudo leer en voz alta: " + ex.Message);
        }
        finally
        {
            if (_cts == cts) _cts = null;
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        _watch.Stop();
        try { _speaker.Stop(); }
        catch (Exception ex) { Status?.Invoke(this, ex.Message); }
        SetPlaying(false);
    }

    /// <summary>Menú de voces debajo de ese botón.</summary>
    public void ShowVoices(Control anchor)
    {
        try
        {
            var current = _speaker.Resolve(_cfg.Voice);
            var menu = new ContextMenuStrip { Renderer = Theme.Renderer, ForeColor = Theme.Text };
            foreach (var name in _speaker.VoiceNames())
            {
                var item = new ToolStripMenuItem(name) { Checked = name == current, ForeColor = Theme.Text };
                item.Click += (_, _) =>
                {
                    if (Busy) Stop();
                    _cfg.Voice = name;
                    _cfg.Save();
                    Status?.Invoke(this, "Voz: " + name);
                };
                menu.Items.Add(item);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new ToolStripLabel("No hay voces SAPI5 instaladas") { ForeColor = Theme.TextDim });
            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            menu.Show(anchor, new Point(anchor.Width, anchor.Height), ToolStripDropDownDirection.BelowLeft);
        }
        catch (Exception ex)
        {
            Status?.Invoke(this, "No se pudieron leer las voces: " + ex.Message);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts?.Cancel();
            _watch.Dispose();
            _speaker.Dispose();
            _icons.Dispose();
            _tip.Dispose();
        }
        base.Dispose(disposing);
    }
}
