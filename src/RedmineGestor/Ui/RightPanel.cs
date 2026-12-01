namespace RedmineGestor.Ui;

/// <summary>Panel derecho con pestañas: panel de trabajo, vista previa del adjunto y archivos fuentes.</summary>
public sealed class RightPanel : UserControl
{
    private readonly List<(Button Tab, Control Content)> _tabs = new();
    private readonly List<(int Tab, Control Actions)> _actions = new();

    public RightPanel(params (string Title, Control Content)[] tabs)
    {
        BackColor = Theme.Back;
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Panel,
            Padding = new Padding(8, 5, 2, 5), WrapContents = false,
        };
        foreach (var (title, content) in tabs)
        {
            var button = DarkControls.Button(title);
            int index = _tabs.Count;
            button.Click += (_, _) => ShowTab(index);
            bar.Controls.Add(button);
            content.Dock = DockStyle.Fill;
            content.Visible = index == 0;
            _tabs.Add((button, content));
            Controls.Add(content);
        }
        Controls.Add(bar);
    }

    /// <summary>Pestaña visible.</summary>
    public int Current { get; private set; }

    /// <summary>Botones propios de una pestaña, arriba a la derecha; se ven solo cuando esa pestaña está activa.</summary>
    public void AddTabActions(int tab, Control actions)
    {
        _actions.Add((tab, actions));
        Controls.Add(actions);
        actions.BringToFront();
        actions.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        void Place() => actions.Location = new Point(Width - actions.Width - Theme.S(6), Theme.S(6));
        Resize += (_, _) => Place();
        actions.SizeChanged += (_, _) => Place();
        Place();
        actions.Visible = tab == Current;
    }

    public void ShowTab(int index)
    {
        Current = index;
        foreach (var (tab, actions) in _actions) actions.Visible = tab == index;
        for (int i = 0; i < _tabs.Count; i++)
        {
            bool on = i == index;
            var (button, content) = _tabs[i];
            content.Visible = on;
            button.BackColor = on ? Theme.Accent : Theme.Control;
            button.ForeColor = on ? Color.White : Theme.Text;
            button.FlatAppearance.BorderColor = on ? Theme.Accent : Theme.Border;
            button.FlatAppearance.MouseOverBackColor = on ? Theme.AccentHover : Theme.Hover;
        }
    }
}
