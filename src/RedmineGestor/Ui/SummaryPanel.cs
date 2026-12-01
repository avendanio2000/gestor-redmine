using System.Drawing.Drawing2D;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Panel de resumen debajo de la vista previa. Muestra el resumen guardado del adjunto en el largo elegido; solo se
/// genera (y consume cupo) cuando el usuario lo pide. Cambiar de adjunto o de largo nunca genera por su cuenta.
/// </summary>
internal sealed class SummaryPanel : UserControl
{
    private static readonly (string Id, string Name)[] Models = { ("haiku", "Haiku"), ("sonnet", "Sonnet"), ("opus", "Opus") };
    private static readonly (string Id, string Name)[] Lengths = { ("compacto", "Compacto"), ("medio", "Medio"), ("full", "Full") };

    /// <summary>Tarjeta color crema con bordes redondeados, para distinguir el resumen del documento.</summary>
    private sealed class Card : Panel
    {
        public Card()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Back;
            Padding = new Padding(Theme.S(10), Theme.S(8), Theme.S(4), Theme.S(6));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.FillRound(e.Graphics, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 6, Theme.Cream, Theme.CreamBorder);
        }
    }

    private readonly PreviewPane _preview;
    private readonly AppConfig _cfg;
    private readonly Summarizer _summarizer;
    private readonly SectionHeader _header = new("Resumen");
    private readonly ComboBox _length = DarkControls.Combo(74);
    private readonly ComboBox _model = DarkControls.Combo(62);
    private readonly Button _refresh, _copy, _speak, _close;
    private readonly RichTextBox _text = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false, BorderStyle = BorderStyle.None,
        BackColor = Theme.Cream, ForeColor = Theme.TextMain, Font = Theme.UiFont,
    };
    private readonly Label _footer = new()
    {
        Dock = DockStyle.Bottom, AutoEllipsis = true, ForeColor = Theme.TextDim, BackColor = Theme.Cream, Font = Theme.Tiny,
        Padding = new Padding(0, 3, 0, 0),
    };
    private readonly FlowLayoutPanel _actions = new() { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 4, 0, 0), BackColor = Theme.Cream };
    private readonly Button _action = DarkControls.Button("Generar resumen", primary: true);
    private readonly Button _paste = DarkControls.Button("Pegar el resumen"); // solo con claude.ai a mano
    private string _sent = ""; // lo último copiado para claude.ai: no es un resumen
    private readonly Font _icons = new("Segoe MDL2 Assets", 9F);
    private readonly ToolTip _tip = new();

    // generaciones en curso y errores, por adjunto y largo: se puede cambiar de documento mientras uno se resume
    private readonly Dictionary<(int Attachment, string Length), CancellationTokenSource> _running = new();
    private readonly Dictionary<(int Attachment, string Length), string> _errors = new();

    /// <summary>El usuario cerró el panel con la cruz.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Hay un resumen nuevo guardado.</summary>
    public event EventHandler? Generated;

    /// <summary>Pedido de leer en voz alta este texto, con cómo marcar cada palabra y qué hacer al terminar.</summary>
    public event EventHandler<(string Text, Action<int, int> Highlight, Action Finish)>? SpeakRequested;

    /// <summary>Cortar la lectura del resumen (se pidió detener o cambió lo que se muestra).</summary>
    public event EventHandler? StopRequested;

    private bool _reading;

    public event EventHandler<string>? Status;

    public SummaryPanel(PreviewPane preview, AppConfig cfg)
    {
        _preview = preview;
        _cfg = cfg;
        _summarizer = new Summarizer(cfg);
        BackColor = Theme.Back;

        Setup(_length, Lengths, cfg.SummaryLength, id => _cfg.SummaryLength = id);
        Setup(_model, Models, cfg.SummaryModel, id => _cfg.SummaryModel = id);
        _length.SelectedIndexChanged += (_, _) => { StopRequested?.Invoke(this, EventArgs.Empty); Render(); };
        _tip.SetToolTip(_length, "Largo del resumen; cada uno se guarda aparte");
        _tip.SetToolTip(_model, "Modelo: Haiku es el liviano; Sonnet y Opus consumen más cupo");

        _refresh = IconButton("", "Volver a generar (consume cupo)");
        _copy = IconButton("", "Copiar el resumen");
        _speak = IconButton("", "Leer el resumen en voz alta");
        _close = IconButton("", "Cerrar el panel");
        _header.Buttons.Controls.AddRange(new Control[] { _length, _model, _refresh, _copy, _speak, _close });

        _refresh.Click += async (_, _) => await GenerateAsync();
        _copy.Click += (_, _) => { if (_text.TextLength > 0) { Clipboard.SetText(_text.Text); Status?.Invoke(this, "Resumen copiado"); } };
        _speak.Click += (_, _) => ToggleReading();
        _close.Click += (_, _) => { StopRequested?.Invoke(this, EventArgs.Empty); CloseRequested?.Invoke(this, EventArgs.Empty); };
        _action.Click += async (_, _) =>
        {
            if (_running.TryGetValue(Current, out var cts)) cts.Cancel();
            else await GenerateAsync();
        };
        _paste.Click += (_, _) => PasteFromWeb();
        _actions.Controls.Add(_action);
        _actions.Controls.Add(_paste);
        _model.Visible = _summarizer.Mode is Summarizer.ModeCli or Summarizer.ModeApi;
        _footer.Height = 2 * Theme.Tiny.Height + 6;

        var card = new Card { Dock = DockStyle.Fill };
        card.Controls.Add(_text);
        card.Controls.Add(_footer);
        card.Controls.Add(_actions);
        var margin = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back, Padding = new Padding(8, 6, 8, 6) };
        margin.Controls.Add(card);
        Controls.Add(margin);
        Controls.Add(_header);
        _preview.AttachmentChanged += (_, _) => Render();
        VisibleChanged += (_, _) => Render();
        Render();
    }

    private void Setup(ComboBox box, (string Id, string Name)[] options, string chosen, Action<string> save)
    {
        box.Items.AddRange(options.Select(o => (object)o.Name).ToArray());
        box.SelectedIndex = Math.Max(0, Array.FindIndex(options, o => o.Id == chosen));
        box.Margin = new Padding(0, 0, Theme.S(4), 0);
        box.SelectedIndexChanged += (_, _) => { save(options[box.SelectedIndex].Id); _cfg.Save(); };
    }

    private Button IconButton(string glyph, string tip)
    {
        var b = DarkControls.Button(glyph);
        b.Font = _icons;
        b.AutoSize = false;
        b.Size = new Size(Theme.S(24), Theme.S(22));
        b.Padding = Padding.Empty;
        b.Margin = new Padding(0, 0, Theme.S(3), 0);
        _tip.SetToolTip(b, tip);
        return b;
    }

    /// <summary>Lee el resumen (o lo seleccionado) marcando por dónde va; si ya lo está leyendo, lo detiene.</summary>
    private void ToggleReading()
    {
        if (_reading)
        {
            StopRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        bool selection = _text.SelectionLength > 0;
        var spoken = selection ? _text.SelectedText : _text.Text;
        var marks = new TextHighlighter(_text, selection ? _text.SelectionStart : 0);
        void Show(bool reading)
        {
            _reading = reading;
            _speak.Text = reading ? "\uE71A" : "\uE768";
            _tip.SetToolTip(_speak, reading ? "Detener la lectura" : "Leer el resumen en voz alta");
        }
        Show(true);
        SpeakRequested?.Invoke(this, (spoken, marks.Mark, () => { marks.Clear(); Show(false); }));
    }

    /// <summary>false si generar necesita que el usuario haga algo afuera: el botón de resumen solo abre el panel.</summary>
    public bool StartsByItself => _summarizer.Mode != Summarizer.ModeWeb;

    private bool Manual => _summarizer.Mode == Summarizer.ModeWeb;

    // claude.ai sin API: se copia el pedido, se abre la página y el usuario pega la respuesta acá
    private async Task CopyForWebAsync()
    {
        var (id, length) = Current;
        if (id == 0) return;
        try
        {
            var (text, _) = await _preview.GetReadableTextAsync(new Progress<string>(s => Status?.Invoke(this, s)), CancellationToken.None, wholeDocument: true);
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("No hay texto para resumir: esperá a que cargue la vista previa.");
            _sent = Summarizer.WebRequest(text, _preview.AttachmentName, length);
            Clipboard.SetText(_sent);
            DarkControls.Shell("https://claude.ai/new");
            Status?.Invoke(this, "Pedido copiado: pegalo en claude.ai (Ctrl+V), copiá la respuesta y tocá «Pegar el resumen».");
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Resumen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void PasteFromWeb()
    {
        var (id, length) = Current;
        if (id == 0) return;
        var text = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
        if (text.Length == 0 || (_sent.Length > 0 && text.Replace("\r", "") == _sent.Replace("\r", "").Trim()))
        {
            Status?.Invoke(this, "Primero copiá la respuesta de claude.ai.");
            return;
        }
        _summarizer.Save(id, length, new Summary { Text = text, Model = "claude.ai, pegado a mano", Date = DateTime.Now });
        Generated?.Invoke(this, EventArgs.Empty);
        Render();
    }

    private string Length => Lengths[Math.Max(0, _length.SelectedIndex)].Id;

    private (int Attachment, string Length) Current => (_preview.AttachmentId, Length);

    /// <summary>true si el adjunto mostrado ya tiene guardado algún resumen, del largo que sea.</summary>
    public bool HasSummary => _preview.AttachmentId is > 0 and var id && Lengths.Any(l => _summarizer.Has(id, l.Id));

    /// <summary>Muestra lo que haya para el adjunto y el largo actuales, sin generar nada.</summary>
    private void Render()
    {
        var (id, length) = Current;
        var name = Lengths.First(l => l.Id == length).Name.ToLowerInvariant();
        var saved = id > 0 ? _summarizer.Load(id, length) : null;
        bool running = id > 0 && _running.ContainsKey((id, length));
        _errors.TryGetValue((id, length), out var error);

        var others = id > 0 ? Lengths.Where(l => l.Id != length && _summarizer.Has(id, l.Id)).Select(l => l.Name).ToList() : new();
        string message = id == 0 ? "Elegí un adjunto en la grilla de abajo."
            : running ? $"Generando el resumen {name} con Claude… puede tardar un minuto."
            : error ?? (saved != null ? "" : $"Todavía no hay resumen {name} de este documento."
                + (others.Count > 0 ? $"\n\nGuardado: {string.Join(" y ", others)}. Elegilo arriba para verlo sin consumir cupo." : "")
                + (Manual ? "\n\nCon claude.ai: «Copiar y abrir» copia el documento con el pedido y abre la página. Pegalo allá (Ctrl+V), copiá la respuesta y volvé a «Pegar el resumen». El texto del documento queda en tu cuenta de claude.ai." : "")
                + (_summarizer.Mode == Summarizer.ModeBasic ? "\n\nResumen básico sin IA: elige frases del documento, en esta PC." : ""));
        bool showSaved = saved != null && !running;
        _text.Text = !showSaved ? message : (error != null ? error + "\n\n" : "") + saved!.Text;
        _text.ForeColor = showSaved ? Theme.TextMain : error != null ? Theme.Down : Theme.TextDim;
        _text.Select(0, 0);

        _footer.Visible = showSaved;
        if (showSaved)
        {
            _footer.Text = $"{saved!.Date:dd/MM HH:mm} · {saved.Model}" + (saved.Truncated ? " · solo el comienzo del documento" : "")
                           + (saved.InputTokens + saved.OutputTokens > 0
                               ? $"\nConsumió {saved.InputTokens:N0} tokens de entrada y {saved.OutputTokens:N0} de salida"
                               : "\nSin consumo de tokens");
            _tip.SetToolTip(_footer, _footer.Text + "\nGuardado: no se vuelve a generar salvo que lo pidas. Puede tener errores.");
        }
        _actions.Visible = id > 0 && (running || saved == null);
        _action.Text = running ? "Cancelar" : Manual ? "Copiar y abrir claude.ai" : error != null ? "Reintentar" : $"Generar resumen {name}";
        _paste.Visible = Manual && !running;
        _refresh.Enabled = id > 0 && !running && saved != null;
        _copy.Enabled = _speak.Enabled = showSaved;
    }

    /// <summary>Genera (o vuelve a generar) el resumen del adjunto mostrado en el largo elegido.</summary>
    public async Task GenerateAsync()
    {
        var key = Current;
        var (id, length) = key;
        if (id == 0 || _running.ContainsKey(key)) return;
        if (Manual)
        {
            await CopyForWebAsync();
            return;
        }
        var name = _preview.AttachmentName;
        var model = Models[_model.SelectedIndex].Id;
        var cts = new CancellationTokenSource();
        _running[key] = cts;
        _errors.Remove(key);
        Render();
        try
        {
            var progress = new Progress<string>(s => Status?.Invoke(this, s));
            var (text, _) = await _preview.GetReadableTextAsync(progress, cts.Token, wholeDocument: true);
            cts.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException("No hay texto para resumir: esperá a que cargue la vista previa y volvé a intentar.");
            Status?.Invoke(this, $"Resumiendo {name} con Claude…");
            var summary = await _summarizer.GenerateAsync(text, name, model, length, cts.Token);
            _summarizer.Save(id, length, summary);
            Status?.Invoke(this, $"Resumen de {name} listo");
            Generated?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            Status?.Invoke(this, "Resumen cancelado");
        }
        catch (Exception ex)
        {
            _errors[key] = ex.Message;
            Status?.Invoke(this, "No se pudo generar el resumen");
        }
        finally
        {
            _running.Remove(key);
            cts.Dispose();
            if (!IsDisposed) Render();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var cts in _running.Values.ToList()) cts.Cancel();
            _icons.Dispose();
            _tip.Dispose();
        }
        base.Dispose(disposing);
    }
}
