using System.Drawing.Drawing2D;
using System.Globalization;
using RedmineGestor.Models;
using RedmineGestor.Services;

namespace RedmineGestor.Ui;

/// <summary>
/// Ventana para modificar los campos principales de un ticket (estado, prioridad, asignado, fechas, horas estimadas y
/// % realizado). Es la única parte de la app que escribe en Redmine: lee el ticket tal como está ahora, marca en
/// naranja lo que se va cambiando, muestra los cambios y pide confirmación antes de enviarlos; si el ticket cambió en
/// Redmine mientras tanto, no pisa nada.
/// </summary>
internal sealed class EditIssueDialog : Form
{
    private sealed record Change(string Key, string Label, string Old, string New, object Api, Func<Issue, bool> Applied);

    private readonly IssueRepository _repo;
    private readonly AppConfig _cfg;
    private readonly Issue _issue;
    private readonly CancellationTokenSource _cts = new();
    private readonly Panel _header = new() { Dock = DockStyle.Top, Height = Theme.S(92), BackColor = Theme.Panel };
    private readonly FlowLayoutPanel _body = new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Panel,
    };
    private readonly ComboBox _status = Combo();
    private readonly ComboBox _priority = Combo();
    private readonly ComboBox _assignee = Combo();
    private readonly DateTimePicker _start = Picker();
    private readonly DateTimePicker _due = Picker();
    private readonly TextBox _hours = new()
    {
        BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Control, ForeColor = Theme.TextMain, Font = Theme.UiFont,
        Width = Theme.S(120), PlaceholderText = "sin estimar",
    };
    private readonly PercentSlider _percent = new();
    private readonly Dictionary<string, Label> _hints = new();
    private readonly LoadBar _loadBar = new() { Dock = DockStyle.Top, Height = Theme.S(12), Surface = Theme.Panel };
    private readonly Label _info = DarkControls.Label("", Theme.Small, Theme.TextDim);
    private readonly Button _save = DarkControls.Button("Guardar…", primary: true);
    private readonly Button _cancel = DarkControls.Button("Cancelar");
    private readonly List<Control> _inputs = new();

    // imputar horas (la otra escritura de esta ventana): los mismos campos que el formulario "Tiempo dedicado" de Redmine
    private readonly DateTimePicker _logDate = new() { Format = DateTimePickerFormat.Short, Width = Theme.S(150), Font = Theme.UiFont, MaxDate = DateTime.Today };
    private readonly NumericUpDown _logHours = new()
    {
        DecimalPlaces = 2, Increment = 0.25m, Minimum = 0, Maximum = 24, Value = 0, BorderStyle = BorderStyle.FixedSingle,
        BackColor = Theme.Control, ForeColor = Theme.TextMain, Font = Theme.UiFont, Width = Theme.S(90), TextAlign = HorizontalAlignment.Right,
    };
    private readonly ComboBox _activity = TextCombo();
    private readonly FieldBox _logTitle = new();
    private readonly FieldBox _logDetail = new(multiline: true);
    private readonly ComboBox _logType = TextCombo();
    private readonly Button _logButton = DarkControls.Button("Imputar horas…");
    private readonly Label _logInfo = DarkControls.Label("", Theme.Small, Theme.TextDim);
    private readonly List<Control> _logInputs = new();
    private List<(int Id, string Name, List<string> Values)> _entryFields = new();
    private int? _detailFieldId, _typeFieldId;

    /// <summary>Se imputaron horas desde esta ventana (la ventana principal vuelve a leer el ticket).</summary>
    public bool LoggedHours { get; private set; }


    private Issue? _loaded;                      // el ticket como estaba en Redmine al abrir (para detectar cambios ajenos)
    private List<NamedRef> _people = new();
    private bool _filling;

    /// <summary>El ticket ya modificado, leído de nuevo de Redmine (solo si se guardó).</summary>
    public Issue? Updated { get; private set; }

    private static ComboBox Combo()
    {
        var c = DarkControls.Combo(250);
        c.DrawMode = DrawMode.OwnerDrawFixed;
        c.ItemHeight = Theme.S(22);
        c.Margin = Padding.Empty;
        return c;
    }

    /// <summary>Lista desplegable con el texto de cada opción dibujado en los colores de la app (lo que empieza con "---" es el aviso, en gris).</summary>
    private static ComboBox TextCombo()
    {
        var combo = Combo();
        combo.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            ItemBack(e);
            var text = combo.Items[e.Index]?.ToString() ?? "";
            TextRenderer.DrawText(e.Graphics, text, Theme.UiFont, new Rectangle(e.Bounds.X + Theme.S(8), e.Bounds.Y, e.Bounds.Width - Theme.S(12), e.Bounds.Height),
                text.StartsWith("---") ? Theme.TextDim : Theme.TextMain,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        };
        return combo;
    }

    private static DateTimePicker Picker() => new()
    {
        Format = DateTimePickerFormat.Short, ShowCheckBox = true, Width = Theme.S(150), Font = Theme.UiFont,
    };

    public EditIssueDialog(IssueRepository repo, AppConfig cfg, Issue issue)
    {
        _repo = repo;
        _cfg = cfg;
        _issue = issue;
        Text = $"Editar #{issue.Id} — {issue.Subject}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        BackColor = Theme.Panel;
        ForeColor = Theme.Text;
        Font = Theme.UiFont;
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Theme.S(612), Math.Min(Theme.S(720), work.Height - Theme.S(60)));
        Padding = new Padding(Theme.S(14));

        _header.SetDoubleBuffer(true);
        _header.Paint += PaintHeader;

        var flow = new FormCard("Estado y responsable", "FLUJO", Theme.AccentSoft);
        flow.Row("Estado", Field("status_id", _status, 250));
        flow.Row("Prioridad", Field("priority_id", _priority, 250));
        flow.Row("Asignado a", Field("assigned_to_id", _assignee, 250));
        var plan = new FormCard("Fechas, esfuerzo y avance", "PLAN", Theme.Teal);
        plan.Row("Inicio", Field("start_date", _start, 150));
        plan.Row("Vence", Field("due_date", _due, 150));
        plan.Row("Horas estimadas", Field("estimated_hours", _hours, 120));
        plan.Row("% realizado", Field("done_ratio", _percent, 250));
        _body.Controls.Add(flow);
        _body.Controls.Add(plan);
        _body.Controls.Add(BuildLogCard());

        DrawStatus(_status);
        DrawPriority(_priority);
        DrawPerson(_assignee);
        foreach (var combo in new[] { _status, _priority, _assignee }) combo.SelectedIndexChanged += (_, _) => Touched();
        foreach (var picker in new[] { _start, _due }) picker.ValueChanged += (_, _) => Touched();
        _hours.TextChanged += (_, _) => Touched();
        _percent.ValueChanged += (_, _) => Touched();

        _info.Dock = DockStyle.Fill;
        _info.AutoSize = false;
        _info.Padding = new Padding(0, Theme.S(6), Theme.S(10), 0);
        _save.Click += async (_, _) => await SaveAsync();
        _cancel.DialogResult = DialogResult.Cancel;
        CancelButton = _cancel;
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false, Padding = new Padding(0, Theme.S(8), 0, 0),
        };
        buttons.Controls.AddRange(new Control[] { _cancel, _save });
        var footer = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(64), BackColor = Theme.Panel };
        footer.Controls.Add(_info);
        footer.Controls.Add(buttons);

        Controls.Add(_body);
        Controls.Add(_loadBar); // debajo de la tarjeta del título: se ve mientras se lee o se guarda
        Controls.Add(footer);
        Controls.Add(_header);
        Enable(false);
        FormClosed += (_, _) => _cts.Cancel();
    }

    /// <summary>Un campo: el control a la izquierda y, a su derecha, lo que había antes si se lo cambió.</summary>
    private Panel Field(string key, Control input, int width)
    {
        const int height = 30;
        var panel = new Panel { Size = new Size(Theme.S(FormCard.FieldWidth), Theme.S(height)), Margin = new Padding(0, Theme.S(1), 0, Theme.S(1)) };
        input.Width = Theme.S(width);
        if (input is PercentSlider slider) slider.Height = Theme.S(24);
        input.Location = new Point(0, Math.Max(0, (panel.Height - input.Height) / 2));
        var hint = new Label
        {
            AutoEllipsis = true, Font = Theme.Tiny, ForeColor = Theme.Strong(Theme.Amber), TextAlign = ContentAlignment.MiddleLeft,
            Location = new Point(Theme.S(width + 10), 0), Size = new Size(panel.Width - Theme.S(width + 10), panel.Height),
            Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right,
        };
        _hints[key] = hint;
        _inputs.Add(input);
        panel.Controls.Add(input);
        panel.Controls.Add(hint);
        return panel;
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await LoadAsync();
    }

    private void Enable(bool on)
    {
        foreach (var c in _inputs) c.Enabled = on;
        _save.Enabled = on;
    }

    private void Say(string text, bool problem = false)
    {
        _info.Text = text;
        _info.ForeColor = problem ? Theme.Down : Theme.TextDim;
    }

    // ── dibujo ─────────────────────────────────────────────────────────────

    private void PaintHeader(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var sc = Theme.StatusColor(_issue.StatusName);
        var card = new Rectangle(0, 0, _header.Width - 1, _header.Height - Theme.S(10));
        // el mismo color de fondo que se eligió para la tarjeta del ticket
        Color? custom = HeaderColors.Parse(_cfg.HeaderColor);
        var ink = custom is { } chosen ? HeaderColors.TextOn(chosen) : Theme.TextMain;
        var dim = custom is { } under ? Theme.Mix(ink, 215, under) : Theme.TextDim;
        if (custom is { } fill) Theme.FillRound(g, card, 8, fill, Theme.Mix(ink, 70, fill), 1.4f);
        else Theme.FillRound(g, card, 8, Theme.Mix(sc, 28, Theme.Panel), Theme.Mix(sc, 210, Theme.Back), 1.4f);

        float x = card.X + Theme.S(12), y = card.Y + Theme.S(9);
        if (_issue.TrackerName.Length > 0) x += Theme.DrawBadge(g, _issue.TrackerName.ToUpperInvariant(), Theme.Caption, Theme.TrackerColor(_issue.TrackerName), x, y).Width + 6;
        x += Theme.DrawBadge(g, "EDITANDO", Theme.Caption, Theme.Amber, x, y).Width + 6;
        Theme.DrawTicketRef(g, $"#{_issue.Id}", $" · {_issue.ProjectName}", new Rectangle((int)x + 4, (int)y, card.Right - (int)x - Theme.S(14), Theme.S(19)), ink, dim);
        TextRenderer.DrawText(g, _issue.Subject, Theme.Title, new Rectangle(card.X + Theme.S(9), card.Y + Theme.S(34), card.Width - Theme.S(18), Theme.S(28)), ink,
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
    }

    private static void ItemBack(DrawItemEventArgs e)
    {
        bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
        bool hot = !edit && (e.State & DrawItemState.Selected) != 0;
        using var b = new SolidBrush(hot ? Theme.Hover : Theme.Control);
        e.Graphics.FillRectangle(b, e.Bounds);
    }

    private static void DrawStatus(ComboBox combo)
        => combo.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || combo.Items[e.Index] is not NamedRef item) return;
            ItemBack(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var color = Theme.StatusColor(item.Name);
            var w = TextRenderer.MeasureText(e.Graphics, item.Name, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width + Theme.S(16);
            var pill = new Rectangle(e.Bounds.X + Theme.S(4), e.Bounds.Y + Theme.S(2), Math.Min(w, e.Bounds.Width - Theme.S(8)), e.Bounds.Height - Theme.S(4));
            Theme.FillRound(e.Graphics, pill, Theme.S(5), Theme.Mix(color, 38, Theme.Panel), Theme.Mix(color, 130, Theme.Panel));
            TextRenderer.DrawText(e.Graphics, item.Name, Theme.Small, pill, Theme.Strong(color),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        };

    private static void DrawPriority(ComboBox combo)
        => combo.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || combo.Items[e.Index] is not NamedRef item) return;
            ItemBack(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int dot = Theme.S(10);
            using (var b = new SolidBrush(Theme.PriorityColor(item.Name)))
                e.Graphics.FillEllipse(b, e.Bounds.X + Theme.S(8), e.Bounds.Y + (e.Bounds.Height - dot) / 2, dot, dot);
            TextRenderer.DrawText(e.Graphics, item.Name, Theme.UiFont, new Rectangle(e.Bounds.X + Theme.S(24), e.Bounds.Y, e.Bounds.Width - Theme.S(28), e.Bounds.Height), Theme.TextMain,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        };

    private static void DrawPerson(ComboBox combo)
        => combo.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || combo.Items[e.Index] is not NamedRef item) return;
            ItemBack(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int x = e.Bounds.X + Theme.S(6);
            if (item.Id != 0)
            {
                var avatar = new Rectangle(x, e.Bounds.Y + Theme.S(2), e.Bounds.Height - Theme.S(4), e.Bounds.Height - Theme.S(4));
                using (var b = new SolidBrush(Theme.Mix(Theme.GroupColor(item.Name), 160, Theme.Back))) e.Graphics.FillEllipse(b, avatar);
                TextRenderer.DrawText(e.Graphics, Theme.Initials(item.Name), Theme.Tiny, avatar, Theme.TextMain,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                x += avatar.Width + Theme.S(6);
            }
            TextRenderer.DrawText(e.Graphics, item.Name, Theme.UiFont, new Rectangle(x, e.Bounds.Y, e.Bounds.Right - x - Theme.S(4), e.Bounds.Height),
                item.Id == 0 ? Theme.TextDim : Theme.TextMain,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        };

    /// <summary>Barra de avance que se arrastra o se toca (de a 10 %): el mismo estilo que la barra de la tarjeta del ticket.</summary>
    private sealed class PercentSlider : Control
    {
        private int _value;

        public event EventHandler? ValueChanged;

        public PercentSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            BackColor = Theme.Panel;
        }

        public int Value
        {
            get => _value;
            set
            {
                value = Math.Clamp(value, 0, 100);
                if (value == _value) return;
                _value = value;
                Invalidate();
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        // el texto del % queda a la derecha; la barra ocupa el resto
        private Rectangle Track => new(Theme.S(4), (Height - Theme.S(10)) / 2, Width - Theme.S(58), Theme.S(10));

        private void Pick(int x)
        {
            var t = Track;
            Value = (int)Math.Round(Math.Clamp((x - t.X) / (double)Math.Max(1, t.Width), 0, 1) * 10) * 10;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button == MouseButtons.Left) Pick(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (e.Button == MouseButtons.Left) Pick(e.X);
        }

        protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left) Value = (int)Math.Ceiling(_value / 10.0) * 10 - 10;
            else if (e.KeyCode == Keys.Right) Value = (int)Math.Floor(_value / 10.0) * 10 + 10;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            var t = Track;
            var color = Enabled ? Theme.Accent : Theme.Gray;
            Theme.FillRound(g, t, t.Height / 2f, Theme.Control, Focused ? Theme.Accent : Theme.Border, Focused ? 1.4f : 1f);
            if (_value > 0)
            {
                var done = new RectangleF(t.X, t.Y, Math.Max(t.Height, t.Width * _value / 100f), t.Height);
                Theme.FillRound(g, done, t.Height / 2f, color);
            }
            // una marca cada 10 %
            using (var tick = new Pen(Theme.Mix(Theme.TextDim, 120, Theme.Control), 1f))
                for (int i = 1; i < 10; i++)
                {
                    float x = t.X + t.Width * i / 10f;
                    g.DrawLine(tick, x, t.Bottom + Theme.S(2), x, t.Bottom + Theme.S(4));
                }
            TextRenderer.DrawText(g, _value + " %", Theme.Bold, new Rectangle(t.Right + Theme.S(8), 0, Theme.S(48), Height), Enabled ? Theme.TextMain : Theme.Gray,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    // ── lectura ────────────────────────────────────────────────────────────

    private async Task LoadAsync()
    {
        Enable(false);
        Say("Leyendo el ticket desde Redmine…");
        Busy(true);
        try
        {
            var fresh = await _repo.GetForEditAsync(_issue.Id, _cts.Token);
            _people = fresh.Project is { } project ? await _repo.GetAssigneesAsync(project.Id, _cts.Token) : new();
            Fill(fresh);
            await LoadLogAsync(fresh);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Say("No se pudo leer el ticket: " + ex.Message, problem: true);
        }
        finally
        {
            if (!IsDisposed) Busy(false);
        }
    }

    // ── imputar horas ──────────────────────────────────────────────────────

    /// <summary>Una fila de la tarjeta con varios controles repartidos a lo ancho, cada uno centrado en el alto.</summary>
    private static Panel Slot(params (Control Control, int X)[] items)
    {
        var panel = new Panel { Size = new Size(Theme.S(FormCard.FieldWidth), Theme.S(30)), Margin = new Padding(0, Theme.S(1), 0, Theme.S(1)) };
        foreach (var (control, x) in items)
        {
            control.Margin = Padding.Empty;
            int height = control is Label label ? label.PreferredHeight : control.Height;
            control.Location = new Point(Theme.S(x), Math.Max(0, (panel.Height - height) / 2));
            panel.Controls.Add(control);
        }
        return panel;
    }

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, ForeColor = Theme.TextDim, Font = Theme.UiFont };

    private FormCard BuildLogCard()
    {
        var card = new FormCard("Imputar horas", "HORAS", Theme.Violet);
        _logTitle.Input.MaxLength = 255;
        _logDetail.Height = Theme.S(58); // tres renglones: que no obligue a desplazar la ventana
        _logDate.Width = Theme.S(140);
        _activity.Width = Theme.S(206);
        _logType.Width = Theme.S(100);

        card.Row("Fecha", Slot((_logDate, 0), (Caption("Horas"), 156), (_logHours, 206)));
        card.Row("Actividad", Slot((_activity, 0), (Caption("Log Type"), 214), (_logType, 282)));
        card.Row("Título", _logTitle);
        card.Row("Información detallada", _logDetail);

        _logInfo.AutoSize = false;
        _logInfo.Size = new Size(Theme.S(250), Theme.S(34));
        _logInfo.Margin = new Padding(0, Theme.S(4), 0, 0);
        _logButton.Margin = new Padding(0, Theme.S(2), Theme.S(10), Theme.S(2));
        _logButton.Click += async (_, _) => await LogHoursAsync();
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, Theme.S(4), 0, Theme.S(2)) };
        row.Controls.Add(_logButton);
        row.Controls.Add(_logInfo);
        card.Under(row);

        _logInputs.AddRange(new Control[] { _logDate, _logHours, _activity, _logTitle, _logDetail, _logType, _logButton });
        foreach (var c in _logInputs) c.Enabled = false;
        return card;
    }

    private void EnableLog(bool on)
    {
        foreach (var c in _logInputs) c.Enabled = on;
        if (on)
        {
            _logType.Enabled = _typeFieldId != null;
            _logDetail.Enabled = _detailFieldId != null;
        }
    }

    private void SayLog(string text, bool problem = false, bool good = false)
    {
        _logInfo.Text = text;
        _logInfo.ForeColor = problem ? Theme.Down : good ? Theme.Up : Theme.TextDim;
    }

    /// <summary>Lee las actividades y los campos propios de las imputaciones de esta Redmine. Si falla, solo queda sin imputar.</summary>
    private async Task LoadLogAsync(Issue fresh)
    {
        try
        {
            var activities = await _repo.GetActivitiesAsync(_cts.Token);
            _entryFields = fresh.Project is { } project
                ? await _repo.GetTimeEntryFieldsAsync(project.Id, _cts.Token)
                : new List<(int Id, string Name, List<string> Values)>();

            _activity.Items.Clear();
            _activity.Items.Add(new NamedRef { Id = 0, Name = "--- elegí una actividad ---" });
            foreach (var a in activities) _activity.Items.Add(a);
            _activity.SelectedIndex = 0;

            var type = _entryFields.FirstOrDefault(f => f.Name.Replace(" ", "").Contains("logtype", StringComparison.OrdinalIgnoreCase));
            var detail = _entryFields.FirstOrDefault(f => f.Name.Contains("detallada", StringComparison.OrdinalIgnoreCase));
            _typeFieldId = type.Name == null ? null : type.Id;
            _detailFieldId = detail.Name == null ? null : detail.Id;
            var values = type.Name == null ? new List<string>() : type.Values.ToList();
            if (!values.Contains("Time")) values.Insert(0, "Time");
            _logType.Items.Clear();
            foreach (var v in values) _logType.Items.Add(v);
            _logType.SelectedItem = "Time";

            EnableLog(true);
            var missing = new List<string>();
            if (_typeFieldId == null) missing.Add("Log Type");
            if (_detailFieldId == null) missing.Add("Información detallada");
            SayLog(missing.Count == 0 ? "" : $"No pude identificar {string.Join(" ni ", missing)} (se toman de tus imputaciones anteriores): ese dato no se envía.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SayLog("No se pudieron leer las actividades: " + ex.Message, problem: true);
        }
    }

    private async Task LogHoursAsync()
    {
        if (_activity.SelectedItem is not NamedRef { Id: > 0 } activity) { SayLog("Elegí la actividad.", problem: true); return; }
        double hours = Math.Round((double)_logHours.Value, 2);
        if (hours <= 0)
        {
            SayLog("Poné las horas: más de 0 y hasta 24 (de a 0,25).", problem: true);
            return;
        }
        var date = _logDate.Value.Date;
        var title = _logTitle.Input.Text.Trim();
        var detailText = _logDetail.Input.Text.Trim();
        var type = _logType.SelectedItem as string ?? "";

        var summary = new List<string>
        {
            $"  •  Horas:  {hours.ToString("0.##", CultureInfo.CurrentCulture)} h",
            $"  •  Fecha:  {date:dd/MM/yyyy}",
            $"  •  Actividad:  {activity.Name}",
        };
        if (title.Length > 0) summary.Add($"  •  Título:  {title}");
        if (detailText.Length > 0 && _detailFieldId != null) summary.Add($"  •  Información detallada:  {(detailText.Length > 90 ? detailText[..90] + "…" : detailText).ReplaceLineEndings(" ")}");
        if (_typeFieldId != null) summary.Add($"  •  Log Type:  {type}");
        var ask = MessageBox.Show(this,
            $"Se van a imputar horas al #{_issue.Id} en Redmine:\n\n{string.Join("\n", summary)}\n\nQueda registrado con tu usuario y esta aplicación no lo puede deshacer (se corrige desde Redmine). ¿Confirmás?",
            "Confirmar imputación de horas", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (ask != DialogResult.Yes) return;

        var custom = new List<(int Id, string Value)>();
        if (_typeFieldId is int typeId && type.Length > 0) custom.Add((typeId, type));
        if (_detailFieldId is int detailId && detailText.Length > 0) custom.Add((detailId, detailText));

        Enable(false);
        EnableLog(false);
        SayLog("Imputando en Redmine…");
        Busy(true);
        try
        {
            await _repo.CreateTimeEntryAsync(_issue.Id, hours, date, activity.Id, title, custom, _cts.Token);
            LoggedHours = true;
            _logHours.Value = 0;
            _logTitle.Input.Text = "";
            _logDetail.Input.Text = "";
            // imputar horas puede mover la fecha de actualización del ticket: no es un cambio ajeno al guardar los campos
            try { _loaded!.UpdatedOn = (await _repo.GetForEditAsync(_issue.Id, _cts.Token)).UpdatedOn; }
            catch (Exception) { /* queda la anterior: en el peor caso, al guardar se pide revisar */ }
            SayLog($"Imputadas {hours.ToString("0.##", CultureInfo.CurrentCulture)} h el {date:dd/MM/yyyy}.", good: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SayLog("No se imputó: " + ex.Message, problem: true);
        }
        finally
        {
            if (!IsDisposed)
            {
                Busy(false);
                Enable(_loaded != null);
                EnableLog(true);
            }
        }
    }

    /// <summary>Barra de carga animada mientras se lee el ticket o se guarda.</summary>
    private void Busy(bool on)
    {
        if (on) _loadBar.SetIndeterminate();
        _loadBar.Visible = on;
    }

    private void Fill(Issue fresh)
    {
        _filling = true;
        _loaded = fresh;

        var statuses = fresh.AllowedStatuses is { Count: > 0 } allowed
            ? allowed.ToList()
            : _repo.Statuses.Values.Select(s => new NamedRef { Id = s.Id, Name = s.Name }).ToList();
        if (fresh.Status != null && statuses.All(s => s.Id != fresh.Status.Id)) statuses.Insert(0, fresh.Status);
        FillCombo(_status, statuses, fresh.Status?.Id ?? 0);

        var priorities = _repo.Priorities.Select(p => new NamedRef { Id = p.Key, Name = p.Value }).ToList();
        if (fresh.Priority != null && priorities.All(p => p.Id != fresh.Priority.Id)) priorities.Add(fresh.Priority);
        FillCombo(_priority, priorities, fresh.Priority?.Id ?? 0);

        var people = new List<NamedRef> { new() { Id = 0, Name = "(sin asignar)" } };
        people.AddRange(_people);
        if (fresh.AssignedTo != null && people.All(p => p.Id != fresh.AssignedTo.Id)) people.Add(fresh.AssignedTo);
        FillCombo(_assignee, people, fresh.AssignedTo?.Id ?? 0);

        Set(_start, fresh.StartDate);
        Set(_due, fresh.DueDate);
        _hours.Text = fresh.EstimatedHours?.ToString("0.##", CultureInfo.CurrentCulture) ?? "";
        _percent.Value = fresh.DoneRatio;
        _filling = false;

        Enable(true);
        Touched();
        Say(fresh.AllowedStatuses is { Count: > 0 }
            ? "Solo se envía lo que cambies (lo marcado en naranja). Si Redmine no admite un cambio, te lo va a avisar."
            : "Esta versión de Redmine no informa los estados permitidos: si el flujo de trabajo no admite el pasaje, Redmine lo va a rechazar. Solo se envía lo que cambies.");
    }

    private static void FillCombo(ComboBox combo, List<NamedRef> items, int selected)
    {
        combo.Items.Clear();
        foreach (var item in items) combo.Items.Add(item);
        combo.SelectedItem = items.FirstOrDefault(i => i.Id == selected) ?? (items.Count > 0 ? items[0] : null);
    }

    private static void Set(DateTimePicker picker, DateTime? date)
    {
        picker.Value = (date ?? DateTime.Today).Date;
        picker.Checked = date != null;
    }

    /// <summary>Cada campo cambiado muestra lo que tenía antes, y el botón cuenta cuántos cambios hay.</summary>
    private void Touched()
    {
        if (_filling || _loaded is null) return;
        var (changes, _) = Collect();
        foreach (var (key, hint) in _hints)
        {
            var change = changes.FirstOrDefault(c => c.Key == key);
            hint.Text = change == null ? "" : $"antes: {change.Old}";
        }
        _save.Text = changes.Count == 0 ? "Guardar…" : $"Guardar ({changes.Count})…";
    }

    // ── cambios ────────────────────────────────────────────────────────────

    private (List<Change> Changes, string? Error) Collect()
    {
        var was = _loaded!;
        var changes = new List<Change>();

        if (_status.SelectedItem is NamedRef s && s.Id != (was.Status?.Id ?? 0))
            changes.Add(new("status_id", "Estado", was.StatusName, s.Name, s.Id, i => i.Status?.Id == s.Id));
        if (_priority.SelectedItem is NamedRef p && p.Id != (was.Priority?.Id ?? 0))
            changes.Add(new("priority_id", "Prioridad", was.Priority?.Name ?? "-", p.Name, p.Id, i => i.Priority?.Id == p.Id));
        if (_assignee.SelectedItem is NamedRef a && a.Id != (was.AssignedTo?.Id ?? 0))
            changes.Add(new("assigned_to_id", "Asignado a", was.AssignedTo?.Name ?? "sin asignar", a.Id == 0 ? "sin asignar" : a.Name,
                a.Id == 0 ? "" : a.Id, i => (i.AssignedTo?.Id ?? 0) == a.Id));

        DateTime? start = _start.Checked ? _start.Value.Date : null, due = _due.Checked ? _due.Value.Date : null;
        string? error = null;
        if (start is { } && due is { } && due < start) error = "La fecha de vencimiento no puede ser anterior a la de inicio.";
        if (start != was.StartDate?.Date)
            changes.Add(new("start_date", "Inicio", Date(was.StartDate), Date(start), start is { } sd ? sd.ToString("yyyy-MM-dd") : "", i => i.StartDate?.Date == start));
        if (due != was.DueDate?.Date)
            changes.Add(new("due_date", "Vence", Date(was.DueDate), Date(due), due is { } dd ? dd.ToString("yyyy-MM-dd") : "", i => i.DueDate?.Date == due));

        double? hours = null;
        var text = _hours.Text.Trim().Replace(',', '.');
        if (text.Length > 0)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var h) || h < 0 || h > 100000)
                error ??= "Las horas estimadas tienen que ser un número positivo (por ejemplo 4 o 4,5), o quedar vacías.";
            else hours = Math.Round(h, 2);
        }
        if (error == null && !Same(hours, was.EstimatedHours))
            changes.Add(new("estimated_hours", "Horas estimadas", Hours(was.EstimatedHours), Hours(hours), hours is { } hv ? hv : "", i => Same(hours, i.EstimatedHours)));

        int done = _percent.Value;
        if (done != was.DoneRatio)
            changes.Add(new("done_ratio", "% realizado", was.DoneRatio + " %", done + " %", done, i => i.DoneRatio == done));

        return (changes, error);
    }

    private static bool Same(double? x, double? y) => x is null || y is null ? x is null && y is null : Math.Abs(x.Value - y.Value) < 0.005;
    private static string Date(DateTime? d) => d?.ToString("dd/MM/yyyy") ?? "-";
    private static string Hours(double? h) => h is null ? "-" : h.Value.ToString("0.##", CultureInfo.CurrentCulture) + " h";

    // ── guardado ───────────────────────────────────────────────────────────

    private async Task SaveAsync()
    {
        if (_loaded is null) return;
        var (changes, error) = Collect();
        if (error != null) { Say(error, problem: true); return; }
        if (changes.Count == 0) { Say("No hay cambios para guardar."); return; }

        var list = string.Join("\n", changes.Select(c => $"  •  {c.Label}:  {c.Old}  →  {c.New}"));
        var ask = MessageBox.Show(this,
            $"Se va a modificar el #{_issue.Id} en Redmine:\n\n{list}\n\nQueda registrado en el histórico del ticket con tu usuario. ¿Confirmás los cambios?",
            "Confirmar cambios en Redmine", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (ask != DialogResult.Yes) return;

        Enable(false);
        Say("Guardando en Redmine…");
        Busy(true);
        try
        {
            // si alguien lo tocó desde que se abrió esta ventana, no se pisa: se vuelven a leer los datos
            var now = await _repo.GetForEditAsync(_issue.Id, _cts.Token);
            if (now.UpdatedOn != _loaded.UpdatedOn)
            {
                Fill(now);
                Say("El ticket cambió en Redmine desde que abriste esta ventana. Se cargaron los datos actuales: revisá y volvé a guardar.", problem: true);
                return;
            }
            await _repo.UpdateIssueAsync(_issue.Id, changes.ToDictionary(c => c.Key, c => (object?)c.Api), _cts.Token);

            var after = await _repo.GetForEditAsync(_issue.Id, _cts.Token);
            var ignored = changes.Where(c => !c.Applied(after)).Select(c => c.Label).ToList();
            Updated = after;
            if (ignored.Count > 0)
                MessageBox.Show(this,
                    $"Redmine guardó el ticket, pero no aplicó: {string.Join(", ", ignored)}.\n\nSuele pasar cuando ese dato lo calcula Redmine (por ejemplo, en tickets con subtareas o según el estado). Se muestra lo que quedó.",
                    "Gestor Redmine", MessageBoxButtons.OK, MessageBoxIcon.Information);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Enable(true);
            Say("No se guardó: " + ex.Message, problem: true);
        }
        finally
        {
            if (!IsDisposed) Busy(false);
        }
    }
}

internal static class ControlExtensions
{
    /// <summary>Doble buffer de un control común (la propiedad es protegida).</summary>
    public static void SetDoubleBuffer(this Control control, bool on)
        => typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(control, on);
}
