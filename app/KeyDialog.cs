using System;
using System.Drawing;
using System.Windows.Forms;

namespace SoD2MapViewer;

internal sealed class KeyDialog : Form
{
    public string? KeyHex;
    public KeyDialog(string info)
    {
        Text = L10n.T("dialog.keyTitle", "Verschlüsseltes Pak — AES-Key erforderlich");
        Size = new Size(620, 280);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        var lbl = new Label { Left = 12, Top = 12, Width = 580, Height = 150, Text = info };
        var box = new TextBox { Left = 12, Top = 170, Width = 580, Font = new Font("Consolas", 11f) };
        var ok = new Button { Text = L10n.T("dialog.ok", "OK"), Left = 404, Top = 210, Width = 80, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = L10n.T("dialog.skip", "Überspringen"), Left = 494, Top = 210, Width = 80, DialogResult = DialogResult.Cancel };
        ok.Click += (s, e) => KeyHex = box.Text.Trim();
        Controls.AddRange(new Control[] { lbl, box, ok, cancel });
        UiTheme.Apply(this);
        UiTheme.ApplyTree(this);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
