using System.Windows.Forms;

namespace SoD2MapViewer;

public sealed partial class MainForm
{
    /// <summary>
    /// Thin WinForms adapter around <see cref="ShortcutResolver"/>: map the key event
    /// and scope flags to the primitive input, then execute the resolved action.
    /// </summary>
    private void HandleShortcutKey(KeyEventArgs e)
    {
        var action = ShortcutResolver.Resolve(new ShortcutInput(
            MapShortcutKey(e.KeyCode),
            Ctrl: e.Control,
            Alt: e.Alt,
            Shift: e.Shift,
            IsTextInput: IsTextInputControl(ActiveControl),
            View3DActive: _chkView3D.Checked,
            ViewportFocused: ActiveControl == _viewport || _viewport.ContainsFocus,
            HasActiveTransform: _controller.HasActiveTransform));

        ExecuteShortcut(action);
        if (action.IsHandled) e.Handled = true;
    }

    private static ShortcutKey MapShortcutKey(Keys key) => key switch
    {
        Keys.A => ShortcutKey.A,
        Keys.D => ShortcutKey.D,
        Keys.F => ShortcutKey.F,
        Keys.M => ShortcutKey.M,
        Keys.P => ShortcutKey.P,
        Keys.R => ShortcutKey.R,
        Keys.S => ShortcutKey.S,
        Keys.V => ShortcutKey.V,
        Keys.W => ShortcutKey.W,
        Keys.Y => ShortcutKey.Y,
        Keys.Z => ShortcutKey.Z,
        Keys.Delete => ShortcutKey.Delete,
        Keys.Escape => ShortcutKey.Escape,
        Keys.Add or Keys.Oemplus => ShortcutKey.Plus,
        Keys.Subtract or Keys.OemMinus => ShortcutKey.Minus,
        _ => ShortcutKey.None,
    };

    /// <summary>
    /// Text editors own their keys: TextBoxBase covers TextBox/MaskedTextBox/RichTextBox,
    /// UpDownBase the spin controls, and any editable ComboBox (DropDown or Simple) is a
    /// text input - only a DropDownList combo keeps the global shortcuts.
    /// </summary>
    private static bool IsTextInputControl(Control? control) =>
        control is TextBoxBase
        || control is UpDownBase
        || (control is ComboBox combo && combo.DropDownStyle != ComboBoxStyle.DropDownList);

    private void ExecuteShortcut(ShortcutAction action)
    {
        switch (action.Kind)
        {
            case ShortcutActionKind.Fit:
                _canvas.Fit();
                if (_chkView3D.Checked) _viewport.FitAll();
                break;
            case ShortcutActionKind.Undo:
                UndoLastMove();
                break;
            case ShortcutActionKind.Redo:
                RedoLastMove();
                break;
            case ShortcutActionKind.CameraMove when action.Camera is { } camera:
                _viewport.MoveCamera(camera);
                break;
            case ShortcutActionKind.Nudge when action.Nudge is { } nudge:
                _viewport.NudgeSelection(nudge);
                MarkCurrentMapModified();
                break;
            case ShortcutActionKind.ModeMove:
                SetMode(MapEditMode.Move);
                break;
            case ShortcutActionKind.ModeRotate:
                SetMode(MapEditMode.Rotate);
                break;
            case ShortcutActionKind.ModeScale:
                SetMode(MapEditMode.Scale);
                break;
            case ShortcutActionKind.ShowCharacter:
                ShowCharacterPosition();
                break;
            case ShortcutActionKind.MeshViewer:
                OpenMeshViewerDialog();
                break;
            case ShortcutActionKind.DeleteSelection:
                _canvas.DeleteSelection();
                break;
            case ShortcutActionKind.CancelTransform:
                _viewport.CancelTransform();
                break;
            case ShortcutActionKind.ClearSelection:
                _controller.ClearSelection();
                break;
            case ShortcutActionKind.ZoomIn:
                _viewport.ZoomBy(120f);
                break;
            case ShortcutActionKind.ZoomOut:
                _viewport.ZoomBy(-120f);
                break;
        }
    }
}
