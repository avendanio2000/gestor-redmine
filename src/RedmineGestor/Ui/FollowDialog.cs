using System.Text.RegularExpressions;

namespace RedmineGestor.Ui;

/// <summary>
/// Diálogo para seguir tickets que no están asignados a mí: se escriben uno o más números y se pueden quitar
/// los que ya se siguen. Solo cambia la configuración local.
/// </summary>
public sealed partial class FollowDialog : Form
{
    private readonly TextBox _input = new()
    {
        Dock = DockStyle.Top, BackColor = Theme.Control, ForeColor = Theme.TextMain, BorderStyle = BorderStyle.FixedSingle,
        Font = Theme.Value, PlaceholderText = "1234, 5678 …",
    };
    private readonly CheckedListBox _current = new()
    {
        Dock = DockStyle.Fill, BackColor = Theme.Back, ForeColor = Theme.Text, BorderStyle = BorderStyle.None,
        Font = Theme.UiFont, CheckOnClick = true,
    };

    public List<int> ToFollow { get; } = new();
    public List<int> ToUnfollow { get; } = new();

    [GeneratedRegex(@"\d{2,}")]
    private static partial Regex Numbers();

    public FollowDialog(string suggestion, IEnumerable<int> followed, string title = "Seguir tickets",
        string hintText = "Números de ticket a seguir (separados por coma o espacio). Se muestran con sus hijos abiertos. No se escribe nada en Redmine.",
        string listText = "YA SEGUIDOS · destildá para dejar de seguir")
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Theme.Panel;
        ForeColor = Theme.Text;
        Font = Theme.UiFont;
        ClientSize = new Size(Theme.S(440), Theme.S(380));
        Padding = new Padding(Theme.S(14));

        _input.Text = suggestion;
        var hint = DarkControls.Label(hintText, Theme.Small, Theme.TextDim);
        hint.Dock = DockStyle.Top;
        hint.MaximumSize = new Size(Theme.S(410), 0);
        hint.Padding = new Padding(0, 0, 0, Theme.S(6));

        var listTitle = DarkControls.Label(listText, Theme.Caption, Theme.TextDim);
        listTitle.Dock = DockStyle.Top;
        listTitle.Padding = new Padding(0, Theme.S(12), 0, Theme.S(4));
        foreach (var id in followed) _current.Items.Add("#" + id, true);
        if (_current.Items.Count == 0) _current.Items.Add("(ninguno todavía)", false);

        var ok = DarkControls.Button("Aceptar", primary: true);
        var cancel = DarkControls.Button("Cancelar");
        ok.Click += (_, _) => Accept();
        cancel.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(0, Theme.S(10), 0, 0) };
        buttons.Controls.AddRange(new Control[] { cancel, ok });
        AcceptButton = ok;
        CancelButton = cancel;

        Controls.Add(_current);
        Controls.Add(listTitle);
        Controls.Add(_input);
        Controls.Add(hint);
        Controls.Add(buttons);
    }

    private void Accept()
    {
        foreach (Match m in Numbers().Matches(_input.Text))
            if (int.TryParse(m.Value, out var id) && !ToFollow.Contains(id)) ToFollow.Add(id);
        for (int i = 0; i < _current.Items.Count; i++)
            if (!_current.GetItemChecked(i) && _current.Items[i] is string s && int.TryParse(s.TrimStart('#'), out var id))
                ToUnfollow.Add(id);
        DialogResult = DialogResult.OK;
        Close();
    }
}
