using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Conexiones y claves en un solo lugar: Redmine, GitLab y la forma de hacer los resúmenes, cada uno con su
/// "Probar". Las claves escritas acá se guardan cifradas (ver <see cref="Secrets"/>) y nunca se vuelven a mostrar: si
/// ya hay una, el campo muestra unos puntos de adorno y dejarlo así no cambia nada.
/// </summary>
internal sealed class SettingsDialog : Form
{
    private static readonly (string Id, string Name, string About)[] Modes =
    {
        ("", "Automático", "Usa Claude con tu plan si está el comando claude; si no, la clave de API; si no, el básico."),
        (Summarizer.ModeCli, "Claude con mi plan (comando claude)", "Requiere el comando claude instalado y una suscripción paga (Pro, Max, Team o Enterprise). El texto del documento se envía a Claude."),
        (Summarizer.ModeApi, "Claude con clave de API (pago por uso)", "Requiere una clave de la consola de Anthropic. Se paga por lo que se usa; con Haiku un resumen suele costar menos de un centavo de dólar. El texto del documento se envía a Claude."),
        (Summarizer.ModeWeb, "claude.ai gratis (copiar y pegar)", "Sirve con una cuenta gratuita: la app copia el documento y abre claude.ai, y vos pegás la respuesta. El texto queda en tu cuenta de claude.ai."),
        (Summarizer.ModeBasic, "Básico sin IA (en esta PC)", "Gratis y sin enviar nada: elige frases del propio documento. Mucho más limitado que Claude."),
    };

    private const string Dots = "●●●●●●●●●●●●●●●●●●●●";

    /// <summary>Una clave: su campo, de dónde sale hoy y lo que se haya hecho con ella en el formulario.</summary>
    private sealed class Key
    {
        public required string Secret { get; init; }
        /// <summary>El archivo de header que la trae si no hay una guardada ("" si no hay).</summary>
        public required Func<string> File { get; init; }
        public FieldBox Field { get; } = new(secret: true);
        public Label State { get; } = Note();
        public bool Removing; // se quita la guardada al apretar Guardar
        private bool _cleared; // se limpió el campo para escribir otra

        private bool Stored => Secrets.Has(Secret) && !Removing;

        public string Typed => Field.Input.Text.Trim();

        public void Wire()
        {
            Field.Cleared += (_, _) =>
            {
                // con algo escrito, la ✕ solo borra eso; si no, limpia la que estaba cargada
                if (Field.Input.TextLength == 0)
                {
                    if (Secrets.Has(Secret)) Removing = true;
                    _cleared = true;
                }
                Field.Input.Clear();
                Field.Input.Focus();
                Refresh();
            };
            Field.Input.TextChanged += (_, _) =>
            {
                if (Field.Input.TextLength > 0) Removing = false;
                Refresh();
            };
            Refresh();
        }

        public void Refresh()
        {
            var file = File();
            bool loaded = Stored || file.Length > 0;
            bool dots = loaded && !_cleared;
            Field.Input.PlaceholderText = dots ? Dots : "";
            Field.CanClear = Field.Input.TextLength > 0 || dots;
            State.ForeColor = Field.Input.TextLength == 0 && dots ? Theme.Up : Theme.TextDim;
            State.Text = Field.Input.TextLength > 0 ? "Se va a guardar cifrada al apretar Guardar."
                : Removing ? "Se va a quitar la guardada." + (file.Length > 0 ? $" Después se usará {file}." : "")
                : _cleared ? "Escribí la nueva." + (file.Length > 0 ? $" Si guardás sin escribir, se sigue usando {file}." : "")
                : Stored ? "✔ Cargada: guardada en la app, cifrada."
                : file.Length > 0 ? $"✔ Cargada desde {file}"
                : "Sin cargar.";
        }
    }

    private readonly AppConfig _cfg;
    private readonly FieldBox _redmineUrl = new(), _gitlabUrl = new();
    private readonly ComboBox _mode = DarkControls.Combo(FormCard.FieldWidth);
    private readonly Label _about = Note();
    private readonly Key _redmine, _gitlab, _claude;
    private readonly Label _claudeName = new() { Text = "Clave de API", AutoSize = true };
    private readonly FlowLayoutPanel _cards = new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Padding = new Padding(Theme.S(14), Theme.S(10), Theme.S(14), Theme.S(2)),
    };
    private readonly Panel _scroll = new() { Dock = DockStyle.Fill, AutoScroll = true };
    private readonly Panel _header, _footer;
    private Control[] _claudeRows = Array.Empty<Control>();
    private FlowLayoutPanel? _claudeTest;
    private Label? _claudeResult;
    private readonly CancellationTokenSource _closing = new();
    private bool _ready;

    /// <summary>true si cambió algo que la app lee al arrancar.</summary>
    public bool ConnectionsChanged { get; private set; }

    public SettingsDialog(AppConfig cfg, bool firstRun = false)
    {
        _cfg = cfg;
        _redmine = new Key { Secret = Secrets.Redmine, File = () => FromFile(cfg.RedmineHeaderFile) };
        _gitlab = new Key { Secret = Secrets.GitLab, File = () => FromFile(cfg.GitLabHeaderFile) };
        _claude = new Key { Secret = Secrets.Claude, File = () => "" };

        Text = "Conexiones y claves";
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Font = Theme.UiFont;
        ShowIcon = false;
        MinimizeBox = MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = firstRun ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
        ShowInTaskbar = firstRun;

        _header = Header(firstRun);
        BuildRedmine();
        BuildGitLab();
        BuildSummaries();
        _footer = Footer(firstRun);

        _scroll.Controls.Add(_cards);
        Controls.Add(_scroll);
        Controls.Add(_footer);
        Controls.Add(_header);
        ClientSize = new Size(Theme.S(FormCard.LabelWidth + FormCard.FieldWidth + 60), Theme.S(600));

        _redmine.Wire();
        _gitlab.Wire();
        _claude.Wire();
        ShowMode();
        _cards.SizeChanged += (_, _) => FitHeight();
        Shown += (_, _) =>
        {
            _ready = true;
            FitHeight();
            if (firstRun) (_redmineUrl.Input.TextLength == 0 ? _redmineUrl : _redmine.Field).Input.Focus();
            else ActiveControl = null;
        };
    }

    // el archivo de header, si está y tiene una clave
    private static string FromFile(string path) => HeaderFile.TryRead(path, out _, out _) ? path : ""; // como está escrita: más corta

    // ── armado ─────────────────────────────────────────────────────────────

    private Panel Header(bool firstRun)
    {
        var color = HeaderColors.Parse(_cfg.HeaderColor) ?? Color.FromArgb(55, 125, 34);
        var ink = HeaderColors.TextOn(color);
        var header = new Panel { Dock = DockStyle.Top, Height = Theme.S(56), BackColor = color };
        var title = new Label { Text = "Conexiones y claves", AutoSize = true, Font = Theme.Value, ForeColor = ink, Location = new Point(Theme.S(16), Theme.S(7)) };
        var about = new Label
        {
            Text = firstRun ? "Para empezar cargá tu Redmine. GitLab y los resúmenes son opcionales." : "La app solo lee: nunca escribe en Redmine ni en GitLab.",
            AutoSize = true, Font = Theme.Small, ForeColor = Theme.Mix(ink, 215, color), Location = new Point(Theme.S(17), Theme.S(33)),
        };
        header.Controls.Add(title);
        header.Controls.Add(about);
        return header;
    }

    private Panel Footer(bool firstRun)
    {
        var save = DarkControls.Button("Guardar", primary: true);
        var cancel = DarkControls.Button(firstRun ? "Más tarde" : "Cancelar");
        foreach (var button in new[] { save, cancel })
        {
            button.Padding = new Padding(Theme.S(12), Theme.S(3), Theme.S(12), Theme.S(3));
            button.Margin = new Padding(Theme.S(8), 0, 0, 0);
        }
        save.Click += (_, _) => Apply();
        cancel.Click += (_, _) => Close();
        AcceptButton = save;
        CancelButton = cancel;

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, Theme.S(10), Theme.S(14), 0),
        };
        buttons.Controls.AddRange(new Control[] { cancel, save });
        var lockIcon = new Label { Text = "", AutoSize = true, Font = new Font("Segoe MDL2 Assets", 11F), ForeColor = Theme.Up, Location = new Point(Theme.S(16), Theme.S(16)) };
        var privacy = new Label
        {
            Text = "Las claves se guardan cifradas para tu usuario\nde Windows, fuera de la carpeta del proyecto.", AutoSize = true,
            Font = Theme.Small, ForeColor = Theme.TextDim, Location = new Point(Theme.S(40), Theme.S(8)),
        };
        // el margen de arriba deja ver la línea también donde están los botones
        var footer = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(48), BackColor = Theme.Panel, Padding = new Padding(0, 1, 0, 0) };
        footer.Controls.Add(lockIcon);
        footer.Controls.Add(privacy);
        footer.Controls.Add(buttons);
        footer.Paint += (_, e) => { using var line = new Pen(Theme.Border); e.Graphics.DrawLine(line, 0, 0, footer.Width, 0); };
        return footer;
    }

    private static Label Note(string text = "") => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(Theme.S(FormCard.FieldWidth), 0), ForeColor = Theme.TextDim, Font = Theme.Small,
        Margin = new Padding(Theme.S(2), 0, 0, Theme.S(2)),
    };

    private void BuildRedmine()
    {
        var card = new FormCard("Redmine", "OBLIGATORIO", Theme.Accent);
        _redmineUrl.Input.Text = _cfg.RedmineUrl;
        _redmineUrl.Input.PlaceholderText = "https://redmine.tu-organizacion.com";
        card.Row("Dirección", _redmineUrl);
        card.Row("Clave de API", _redmine.Field);
        card.Under(_redmine.State);
        Tester(card, "¿Dónde está mi clave?", () => Page(_redmineUrl, "/my/account"), async ct =>
        {
            var (header, key) = Effective(_redmine, "X-Redmine-API-Key", Secrets.TryRedmine);
            return await ConnectionTests.RedmineAsync(_redmineUrl.Input.Text, header, key, ct);
        });
        _cards.Controls.Add(card);
    }

    private void BuildGitLab()
    {
        var card = new FormCard("GitLab", "OPCIONAL", Theme.Violet);
        _gitlabUrl.Input.Text = _cfg.GitLabUrl;
        _gitlabUrl.Input.PlaceholderText = "https://gitlab.tu-organizacion.com";
        card.Row("Dirección", _gitlabUrl);
        card.Row("Token (read_api)", _gitlab.Field);
        card.Under(_gitlab.State);
        Tester(card, "Crear un token", () => Page(_gitlabUrl, "/-/profile/personal_access_tokens"), async ct =>
        {
            var (header, token) = Effective(_gitlab, "PRIVATE-TOKEN", Secrets.TryGitLab);
            return await ConnectionTests.GitLabAsync(_gitlabUrl.Input.Text, header, token, ct);
        });
        _cards.Controls.Add(card);
    }

    private void BuildSummaries()
    {
        var card = new FormCard("Resúmenes de documentos", "OPCIONAL", Theme.Amber);
        _mode.Items.AddRange(Modes.Select(m => (object)m.Name).ToArray());
        _mode.SelectedIndex = Math.Max(0, Array.FindIndex(Modes, m => m.Id == _cfg.SummaryMode));
        _mode.SelectedIndexChanged += (_, _) => ShowMode();
        _mode.Font = Theme.UiFont;
        _mode.Margin = new Padding(0, Theme.S(2), 0, Theme.S(3));
        card.Row("Forma", _mode);
        card.Under(_about);
        _claudeName.ForeColor = Theme.TextDim;
        _claudeName.Margin = new Padding(0, Theme.S(6), 0, 0);
        int row = card.Body.RowCount++;
        card.Body.Controls.Add(_claudeName, 0, row);
        card.Body.Controls.Add(_claude.Field, 1, row);
        card.Under(_claude.State);
        _claudeRows = new Control[] { _claudeName, _claude.Field, _claude.State };
        (_claudeTest, _claudeResult) = Tester(card, "Crear una clave", () => "https://platform.claude.com/settings/keys", async ct =>
        {
            var summarizer = new Summarizer(_cfg);
            var mode = Modes[_mode.SelectedIndex].Id;
            if (mode == Summarizer.ModeCli || (mode.Length == 0 && summarizer.CliAvailable)) return await summarizer.TestCliAsync(ct);
            var key = _claude.Typed.Length > 0 ? _claude.Typed : _claude.Removing ? "" : Secrets.Get(Secrets.Claude);
            if (key.Length == 0)
            {
                if (mode == Summarizer.ModeApi) throw new InvalidOperationException("Escribí la clave de API.");
                return "No hay comando claude ni clave: se usará el resumen básico.";
            }
            await ClaudeApi.TestAsync(key, ct);
            return "La clave de API funciona.";
        });
        _cards.Controls.Add(card);
    }

    private static string Page(FieldBox url, string path)
    {
        var address = ConnectionTests.Normalize(url.Input.Text);
        return address.Length == 0 ? "" : address + path;
    }

    // la fila con "Probar", dónde conseguir la clave y, debajo, el resultado (solo cuando hay algo que decir)
    private (FlowLayoutPanel Row, Label Result) Tester(FormCard card, string help, Func<string> helpUrl, Func<CancellationToken, Task<string>> test)
    {
        var button = DarkControls.Button("Probar conexión");
        button.Padding = new Padding(Theme.S(8), Theme.S(2), Theme.S(8), Theme.S(2));
        var link = new LinkLabel
        {
            Text = help, AutoSize = true, Font = Theme.Small, LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent,
            LinkBehavior = LinkBehavior.HoverUnderline, Margin = new Padding(Theme.S(8), Theme.S(5), 0, 0),
        };
        var result = Note();
        result.Visible = false;
        link.LinkClicked += (_, _) =>
        {
            var url = helpUrl();
            if (url.Length > 0) DarkControls.Shell(url);
            else Show(result, Theme.Down, "✖ Escribí primero la dirección.");
        };
        button.Click += async (_, _) =>
        {
            button.Enabled = false;
            Show(result, Theme.TextDim, "Probando…");
            try
            {
                var message = await test(_closing.Token);
                if (!IsDisposed) Show(result, Theme.Up, "✔ " + message);
            }
            catch (Exception ex)
            {
                if (!IsDisposed) Show(result, Theme.Down, "✖ " + ex.Message);
            }
            finally { if (!IsDisposed) button.Enabled = true; }
        };
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, Theme.S(1), 0, Theme.S(2)) };
        row.Controls.AddRange(new Control[] { button, link });
        card.Under(row);
        card.Under(result);
        return (row, result);
    }

    private static void Show(Label label, Color color, string text)
    {
        label.ForeColor = color;
        label.Text = text;
        label.Visible = true;
    }

    private delegate bool HeaderSource(AppConfig config, out string name, out string value);

    // la clave escrita en el campo; si no se escribió, la que ya se estaba usando
    private (string Header, string Value) Effective(Key key, string header, HeaderSource stored)
    {
        if (key.Typed.Length > 0) return (header, key.Typed);
        if (!key.Removing && stored(_cfg, out var name, out var value)) return (name, value);
        throw new InvalidOperationException("Escribí la clave para probar.");
    }

    // cada forma de resumir muestra solo lo que usa
    private void ShowMode()
    {
        var mode = Modes[Math.Max(0, _mode.SelectedIndex)];
        _about.Text = mode.About;
        bool key = mode.Id is "" or Summarizer.ModeApi;
        foreach (var control in _claudeRows) control.Visible = key;
        bool testable = key || mode.Id == Summarizer.ModeCli;
        if (_claudeTest != null)
        {
            _claudeTest.Visible = testable;
            _claudeTest.Controls[1].Visible = key; // "Crear una clave"
        }
        if (_claudeResult != null) _claudeResult.Visible = false;
    }

    /// <summary>La ventana toma el alto justo de su contenido (con barra si no entra en la pantalla).</summary>
    private void FitHeight()
    {
        if (!_ready || IsDisposed) return;
        var area = Screen.FromControl(this).WorkingArea;
        int frame = Height - ClientSize.Height;
        var content = _cards.PreferredSize;
        int wanted = _header.Height + content.Height + _footer.Height;
        int height = Math.Min(wanted, area.Height - frame - Theme.S(6));
        // el ancho justo del contenido, más la barra solo si no entra a lo alto
        var size = new Size(content.Width + (height < wanted ? SystemInformation.VerticalScrollBarWidth : 0), height);
        if (size == ClientSize) return;
        ClientSize = size;
        if (Bottom > area.Bottom) Top = Math.Max(area.Top, area.Bottom - Height);
    }

    private void Apply()
    {
        var redmine = ConnectionTests.Normalize(_redmineUrl.Input.Text);
        var gitlab = ConnectionTests.Normalize(_gitlabUrl.Input.Text);
        if (redmine.Length == 0)
        {
            MessageBox.Show(this, "Falta la dirección de Redmine.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            _redmineUrl.Input.Focus();
            return;
        }
        try
        {
            var mode = Modes[Math.Max(0, _mode.SelectedIndex)].Id;
            ConnectionsChanged = redmine != ConnectionTests.Normalize(_cfg.RedmineUrl) || gitlab != ConnectionTests.Normalize(_cfg.GitLabUrl)
                || mode != _cfg.SummaryMode;
            foreach (var key in new[] { _redmine, _gitlab, _claude })
            {
                if (key.Typed.Length == 0 && !key.Removing) continue;
                Secrets.Set(key.Secret, key.Typed);
                ConnectionsChanged = true;
            }
            _cfg.RedmineUrl = redmine;
            _cfg.GitLabUrl = gitlab;
            _cfg.SummaryMode = mode;
            _cfg.Save();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "No se pudo guardar.\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        DialogResult = DialogResult.OK;
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _closing.Cancel();
        base.OnFormClosed(e);
    }
}
